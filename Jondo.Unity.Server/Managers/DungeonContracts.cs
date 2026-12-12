using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using Jondo.Protocol;
using Jondo.Unity.Protocol;
using Jondo.Unity.Server.Network;
using Microsoft.Data.Sqlite;

namespace Jondo.Unity.Server.Managers
{
    /// <summary>
    /// The adventurer's dungeon contract: eighteen stages of five dungeons, one after another.
    /// NPC 4464 hands it out and the progress is kept for the character on the server.
    /// </summary>
    /// <remarks>
    /// A stage is authored in <c>content/fights/dungeon_stages.json</c>. Every dungeon cleared
    /// pays a flat four million experience; the last one of a stage pays its own reward, and
    /// stages 4, 7, 14, 15 and 18 pay the special ones written in the file.
    /// </remarks>
    public static class DungeonContracts
    {
        public const int GiverNpc = 4464;
        public const long GiverMessage = 31480;
        public const long StartReply = 9900001;

        /// <summary>Her own visible answer, the one the client paints on the first line.</summary>
        public const long VisibleReply = 38029;

        public const string AuthoredFile = "fights/dungeon_stages.json";

        /// <summary>How many dungeons a stage asks for.</summary>
        public const int Required = 5;

        /// <summary>Experience for each dungeon cleared, whatever the stage.</summary>
        public const long XpPerDungeon = 4_000_000;

        private static readonly object _lock = new object();
        private static bool _tableReady;
        private static List<Stage>? _stages;

        /// <summary>One authored dungeon of a stage.</summary>
        public sealed class Entry
        {
            public string Name { get; init; } = "";
            public int Level { get; init; }
            public int Dungeon { get; init; }
        }

        /// <summary>One authored stage and, when it is special, its reward.</summary>
        public sealed class Stage
        {
            public int Number { get; init; }
            public List<Entry> Dungeons { get; init; } = new();
            public StageReward? Reward { get; init; }
        }

        public sealed class StageReward
        {
            public long Xp { get; init; }
            public long Kamas { get; init; }
            public int JondoCoins { get; init; }
            public int Dofus { get; init; }
        }

        /// <summary>One character's progress on the current stage.</summary>
        public sealed class Contract
        {
            public int Stage { get; set; } = 1;
            public List<int> Dungeons { get; set; } = new();
            public HashSet<int> Done { get; set; } = new();
            public long StartedAt { get; set; }
            public long CompletedAt { get; set; }

            /// <summary>Progress counts ENTRIES, not distinct ids: «Castillo de Arena» and
            /// «Mob La Esponja» are the same dungeon asked for twice in stage one.</summary>
            public int DoneEntries => Dungeons.Count(d => Done.Contains(d));

            public bool Active => Dungeons.Count > 0 && DoneEntries < Required;
        }

        private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        private static void EnsureTable() => EnsureTableIn(DatabaseManager.WorldConnectionString);

        internal static void EnsureTableIn(string connectionString)
        {
            if (_tableReady) return;
            lock (_lock)
            {
                if (_tableReady) return;
                try
                {
                    using var conn = new SqliteConnection(connectionString);
                    conn.Open();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"
                        CREATE TABLE IF NOT EXISTS CharacterDungeonContracts (
                            CharacterId INTEGER PRIMARY KEY,
                            Stage INTEGER NOT NULL DEFAULT 1,
                            DungeonIds TEXT NOT NULL,
                            Done TEXT NOT NULL DEFAULT '',
                            StartedAt INTEGER NOT NULL DEFAULT 0,
                            CompletedAt INTEGER NOT NULL DEFAULT 0
                        );";
                    cmd.ExecuteNonQuery();

                    // A database from the old five-random-dungeons version has no stage column.
                    bool hasStage = false;
                    using (var cols = conn.CreateCommand())
                    {
                        cols.CommandText = "PRAGMA table_info(CharacterDungeonContracts);";
                        using var rd = cols.ExecuteReader();
                        while (rd.Read()) if (rd.GetString(1) == "Stage") hasStage = true;
                    }
                    if (!hasStage)
                    {
                        using var add = conn.CreateCommand();
                        add.CommandText = "ALTER TABLE CharacterDungeonContracts ADD COLUMN Stage INTEGER NOT NULL DEFAULT 1;";
                        add.ExecuteNonQuery();
                    }

                    // The live table already existed without a key. Give it one when there are no
                    // duplicates (a broken index must not stop the rest of the migration). The
                    // save itself no longer depends on it.
                    try
                    {
                        cmd.CommandText = @"
                            CREATE UNIQUE INDEX IF NOT EXISTS Idx_CharacterDungeonContracts_CharacterId
                            ON CharacterDungeonContracts(CharacterId);";
                        cmd.ExecuteNonQuery();
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[Mazmorras] Could not key the contract table: {ex.Message}");
                    }
                    _tableReady = true;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Mazmorras] Could not create the contract table: {ex.Message}");
                }
            }
        }

        /// <summary>The authored eighteen stages, read once.</summary>
        public static IReadOnlyList<Stage> Stages
        {
            get
            {
                lock (_lock)
                {
                    if (_stages != null) return _stages;
                    var stages = new List<Stage>();
                    try
                    {
                        string path = Jondo.Unity.Launcher.Paths.ContentFile(AuthoredFile);
                        if (File.Exists(path))
                        {
                            using var doc = JsonDocument.Parse(File.ReadAllText(path));
                            foreach (var row in doc.RootElement.GetProperty("stages").EnumerateArray())
                            {
                                var dungeons = new List<Entry>();
                                foreach (var one in row.GetProperty("dungeons").EnumerateArray())
                                {
                                    dungeons.Add(new Entry
                                    {
                                        Name = one.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                                        Level = one.TryGetProperty("level", out var l) && l.TryGetInt32(out int lv) ? lv : 0,
                                        Dungeon = one.TryGetProperty("dungeon", out var d) && d.TryGetInt32(out int id) ? id : 0,
                                    });
                                }
                                StageReward? reward = null;
                                if (row.TryGetProperty("reward", out var r) && r.ValueKind == JsonValueKind.Object)
                                {
                                    reward = new StageReward
                                    {
                                        Xp = Num(r, "xp"),
                                        Kamas = Num(r, "kamas"),
                                        JondoCoins = (int)Num(r, "jc"),
                                        Dofus = (int)Num(r, "dofus"),
                                    };
                                }
                                stages.Add(new Stage
                                {
                                    Number = row.TryGetProperty("stage", out var s) && s.TryGetInt32(out int st) ? st : stages.Count + 1,
                                    Dungeons = dungeons,
                                    Reward = reward,
                                });
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[Mazmorras] Could not read the stages of {AuthoredFile}: {ex.Message}");
                    }
                    _stages = stages;
                    Console.WriteLine($"[Mazmorras] {stages.Count} stage(s), {stages.Sum(s => s.Dungeons.Count)} dungeons.");
                    return stages;
                }
            }
        }

        private static long Num(JsonElement element, string name)
            => element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n)
                ? n : 0;

        /// <summary>The stage with this number, or null.</summary>
        public static Stage? StageOf(int number)
            => Stages.FirstOrDefault(s => s.Number == number);

        /// <summary>The character's contract, or null when he never took one.</summary>
        public static Contract? Read(long characterId)
        {
            EnsureTable();
            if (characterId <= 0) return null;
            try
            {
                using var conn = new SqliteConnection(DatabaseManager.WorldConnectionString);
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT Stage, DungeonIds, Done, StartedAt, CompletedAt FROM CharacterDungeonContracts WHERE CharacterId=$c;";
                cmd.Parameters.AddWithValue("$c", characterId);
                int stageNumber;
                long started, completed;
                string savedCsv, doneCsv;
                using (var rd = cmd.ExecuteReader())
                {
                    if (!rd.Read()) return null;
                    stageNumber = rd.GetInt32(0);
                    savedCsv = rd.GetString(1);
                    doneCsv = rd.GetString(2);
                    started = rd.GetInt64(3);
                    completed = rd.GetInt64(4);
                }

                var written = StageOf(stageNumber);
                var saved = Split(savedCsv);
                var dungeons = written == null ? saved : written.Dungeons.Select(d => d.Dungeon).ToList();
                var done = new HashSet<int>(Split(doneCsv));

                // A contract accepted before an authored list was corrected keeps the old ids;
                // bring it in line with the stage without throwing away what was already cleared.
                if (written != null && !saved.SequenceEqual(dungeons))
                {
                    done.RemoveWhere(id => !dungeons.Contains(id));
                    using var fix = conn.CreateCommand();
                    fix.CommandText = "UPDATE CharacterDungeonContracts SET DungeonIds=$d, Done=$o WHERE CharacterId=$c;";
                    fix.Parameters.AddWithValue("$d", Join(dungeons));
                    fix.Parameters.AddWithValue("$o", Join(done));
                    fix.Parameters.AddWithValue("$c", characterId);
                    fix.ExecuteNonQuery();
                }

                return new Contract
                {
                    Stage = stageNumber,
                    Dungeons = dungeons,
                    Done = done,
                    StartedAt = started,
                    CompletedAt = completed,
                };
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Mazmorras] Could not read the contract of {characterId}: {ex.Message}");
                return null;
            }
        }

        private static void Save(long characterId, Contract contract)
            => SaveTo(DatabaseManager.WorldConnectionString, characterId, contract);

        /// <summary>
        /// Saves a contract even when the live table predates its PRIMARY KEY: an
        /// <c>INSERT … ON CONFLICT(CharacterId)</c> raises «ON CONFLICT clause does not match any
        /// PRIMARY KEY or UNIQUE constraint» there, and the catch used to swallow it -- the
        /// dungeon was paid but the tick was lost, so stage 14 could never be finished. An UPDATE
        /// first, then an INSERT when no row was changed, works with and without the constraint.
        /// </summary>
        internal static void SaveTo(string connectionString, long characterId, Contract contract)
        {
            EnsureTableIn(connectionString);
            try
            {
                using var conn = new SqliteConnection(connectionString);
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    UPDATE CharacterDungeonContracts
                       SET Stage=$e, DungeonIds=$d, Done=$o, StartedAt=$s, CompletedAt=$f
                     WHERE CharacterId=$c;";
                AddParameters(cmd, characterId, contract);
                if (cmd.ExecuteNonQuery() > 0) return;

                cmd.CommandText = @"
                    INSERT INTO CharacterDungeonContracts (CharacterId, Stage, DungeonIds, Done, StartedAt, CompletedAt)
                    VALUES ($c, $e, $d, $o, $s, $f);";
                cmd.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Mazmorras] Could not save the contract of {characterId}: {ex.Message}");
            }
        }

        private static void AddParameters(SqliteCommand cmd, long characterId, Contract contract)
        {
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$c", characterId);
            cmd.Parameters.AddWithValue("$e", contract.Stage);
            cmd.Parameters.AddWithValue("$d", Join(contract.Dungeons));
            cmd.Parameters.AddWithValue("$o", Join(contract.Done));
            cmd.Parameters.AddWithValue("$s", contract.StartedAt);
            cmd.Parameters.AddWithValue("$f", contract.CompletedAt);
        }

        private static List<int> Split(string? csv)
        {
            var ids = new List<int>();
            if (string.IsNullOrWhiteSpace(csv)) return ids;
            foreach (string piece in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (int.TryParse(piece, out int id) && id > 0) ids.Add(id);
            return ids;
        }

        private static string Join(IEnumerable<int> ids) => string.Join(",", ids);

        /// <summary>The adventurer's answer: hand out stage one, or say how far he is.</summary>
        public static async Task StartAsync(NetworkStream stream, long characterId)
        {
            if (characterId <= 0) return;

            var contract = Read(characterId);
            if (contract == null)
            {
                var stage = StageOf(1);
                if (stage == null) { await TellAsync(stream, "[Mazmorras] No stages are written."); return; }
                contract = new Contract
                {
                    Stage = 1,
                    Dungeons = stage.Dungeons.Select(d => d.Dungeon).ToList(),
                    StartedAt = Now,
                };
                Save(characterId, contract);
                await TellAsync(stream, "[Mazmorras] Contract accepted. " + Describe(contract));
                return;
            }

            await StatusAsync(stream, characterId);
        }

        /// <summary>A dungeon was cleared: tick it on the current stage and pay for it.</summary>
        public static async Task OnDungeonClearedAsync(NetworkStream stream, long characterId, int dungeonId)
        {
            if (characterId <= 0 || dungeonId <= 0) return;
            var contract = Read(characterId);
            if (contract == null) return;

            // A stage already complete but NOT settled yet settles HERE, before this clear is
            // judged. It became complete without a fight -- an administrative credit, or the
            // authored list being corrected -- and until it settles the contract is not Active,
            // so every dungeon cleared in the meantime was dropped instead of counted. Measured
            // 2026-12-06: Po and dollstand cleared the five of stage 9 (Fundición, Invernáculo,
            // Boca del Rasgabola, Minotot and Megalito) while their contract still showed stage 8,
            // and none of the five ticked.
            if (!contract.Active && contract.Dungeons.Count > 0 && contract.DoneEntries >= Required)
            {
                await FinishStageAsync(stream, characterId, contract);
                contract = Read(characterId);
                if (contract == null) return;
            }

            if (!contract.Active || !contract.Dungeons.Contains(dungeonId)) return;

            // One fight can satisfy several entries of the same stage: Castillo de Arena and
            // Mob La Esponja are the same dungeon. Each entry pays its own four million.
            int entries = contract.Dungeons.Count(d => d == dungeonId);
            bool wasDone = !contract.Done.Add(dungeonId);
            if (wasDone) return;

            await CharacterRewards.GiveExperienceAsync(stream, XpPerDungeon * entries);
            CharacterRewards.Save();

            string name = StageOf(contract.Stage)?.Dungeons
                .FirstOrDefault(d => d.Dungeon == dungeonId)?.Name
                ?? DungeonManager.Get(dungeonId)?.Name ?? dungeonId.ToString();

            if (contract.DoneEntries < Required)
            {
                Save(characterId, contract);
                await TellAsync(stream, $"[Mazmorras] Stage {contract.Stage} — {name}: " +
                                        $"{contract.DoneEntries}/{Required}. +{XpPerDungeon * entries:N0} xp.");
                return;
            }

            // Last entry of the stage: pay the stage's own reward and open the next one.
            await FinishStageAsync(stream, characterId, contract);
        }

        /// <summary>Pays a finished stage and opens the following one.</summary>
        private static async Task FinishStageAsync(NetworkStream stream, long characterId, Contract contract)
        {
            var stage = StageOf(contract.Stage);
            contract.CompletedAt = Now;
            await GiveStageRewardAsync(stream, stage);
            Save(characterId, contract);

            if (stage != null && stage.Number < Stages.Count)
            {
                var next = StageOf(stage.Number + 1)!;
                contract.Stage = next.Number;
                contract.Dungeons = next.Dungeons.Select(d => d.Dungeon).ToList();
                contract.Done = new HashSet<int>();
                Save(characterId, contract);
                await TellAsync(stream, $"[Mazmorras] Stage {contract.Stage} opened: " + Describe(contract));
            }
            else
            {
                await TellAsync(stream, "[Mazmorras] You have finished the 18 stages! Talk to the adventurer to see your progress.");
            }
        }

        private static async Task GiveStageRewardAsync(NetworkStream stream, Stage? stage)
        {
            var reward = stage?.Reward;
            if (reward == null)
            {
                // Every stage pays its five dungeons' worth on top of the last dungeon's own
                // four million, and the line has always said so — but for the thirteen stages
                // with no reward written in the file it was ONLY a line: nothing was given.
                // «Etapa 8 completada: +20,000,000 de exp» now hands over the twenty million.
                await CharacterRewards.GiveExperienceAsync(stream, XpPerDungeon * Required);
                CharacterRewards.Save();
                await TellAsync(stream, $"[Mazmorras] Stage {stage?.Number} completed: +{XpPerDungeon * Required:N0} xp.");
                return;
            }

            if (reward.Xp > 0) await CharacterRewards.GiveExperienceAsync(stream, reward.Xp);
            if (reward.Kamas > 0) await CharacterRewards.GiveKamasAsync(stream, reward.Kamas);
            if (reward.JondoCoins > 0)
                await Equipment.GiveAsync(stream, JondoCoin.TemplateId, reward.JondoCoins);
            if (reward.Dofus > 0)
                await Equipment.GiveAsync(stream, reward.Dofus, 1);
            CharacterRewards.Save();

            string dofus = reward.Dofus > 0 ? NameOfItem(reward.Dofus) : "";
            await TellAsync(stream, $"[Mazmorras] Reward for stage {stage!.Number}: " +
                                    (reward.Xp > 0 ? $"{reward.Xp:N0} xp, " : "") +
                                    (reward.Kamas > 0 ? $"{reward.Kamas:N0} kamas, " : "") +
                                    (reward.JondoCoins > 0 ? $"{reward.JondoCoins:N0} Jondo Coin, " : "") +
                                    (dofus.Length > 0 ? dofus : ""));
        }

        private static string NameOfItem(int gid)
        {
            try
            {
                using var conn = new SqliteConnection(DatabaseManager.WorldConnectionString);
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT Data FROM ItemTemplates WHERE Id=$id;";
                cmd.Parameters.AddWithValue("$id", gid);
                string json = cmd.ExecuteScalar() as string ?? "";
                if (json.Length == 0) return $"object {gid}";
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("nameId", out var n) || !n.TryGetInt32(out int nameId))
                    return $"object {gid}";
                using var txt = conn.CreateCommand();
                txt.CommandText = "SELECT Text FROM Translations WHERE Key=$k;";
                txt.Parameters.AddWithValue("$k", nameId.ToString());
                return txt.ExecuteScalar() as string ?? $"object {gid}";
            }
            catch
            {
                return $"object {gid}";
            }
        }

        /// <summary>Everything the adventurer knows about this character's contract.</summary>
        public static async Task StatusAsync(NetworkStream stream, long characterId)
        {
            var contract = Read(characterId);
            if (contract == null)
            {
                await TellAsync(stream, "[Mazmorras] You have no contract. Talk to the experienced adventurer by Astrub's zaap.");
                return;
            }

            // A stage's written list can be corrected between two logins: bring this character's
            // copy in line before judging progress, keeping what he already cleared.
            var written = StageOf(contract.Stage);
            if (written != null)
            {
                var ids = written.Dungeons.Select(d => d.Dungeon).ToList();
                if (!contract.Dungeons.SequenceEqual(ids))
                {
                    contract.Dungeons = ids;
                    Save(characterId, contract);
                }
            }

            // A stage can become complete without a new fight: the authored list was corrected
            // so that two names are the same dungeon, and one previously cleared fight now
            // satisfies both entries. Settle it here, on the next look at the contract.
            if (contract.Dungeons.Count > 0 && contract.DoneEntries >= Required)
            {
                await FinishStageAsync(stream, characterId, contract);
                contract = Read(characterId) ?? contract;
            }

            var stage = StageOf(contract.Stage);
            string extra = stage?.Reward == null ? "" : " Stage reward: " + RewardText(stage.Reward) + ".";
            await TellAsync(stream, $"[Mazmorras] Stage {contract.Stage}/{Stages.Count}: " + Describe(contract) +
                                    $". +{XpPerDungeon:N0} xp per dungeon.{extra}");
        }

        private static string RewardText(StageReward reward)
            => (reward.Xp > 0 ? $"{reward.Xp:N0} xp, " : "")
               + (reward.Kamas > 0 ? $"{reward.Kamas:N0} kamas, " : "")
               + (reward.JondoCoins > 0 ? $"{reward.JondoCoins:N0} JC, " : "")
               + (reward.Dofus > 0 ? NameOfItem(reward.Dofus) : "");

        /// <summary>The names of the current stage's dungeons, with a tick on the done ones.</summary>
        public static string Describe(Contract contract)
        {
            var stage = StageOf(contract.Stage);
            if (stage == null) return "—";
            var parts = new List<string>();
            foreach (var one in stage.Dungeons)
                parts.Add((contract.Done.Contains(one.Dungeon) ? "✓ " : "") + one.Name + " (level " + one.Level + ")");
            return string.Join(" · ", parts);
        }

        /// <summary>The welcome line when the bearer walks into a dungeon room.</summary>
        public static async Task WelcomeAsync(NetworkStream stream, int dungeonId, long roomMapId)
        {
            var dungeon = DungeonManager.Get(dungeonId);
            if (dungeon == null) return;

            int room = dungeon.Rooms.IndexOf(roomMapId) + 1;
            string don = dungeon.MinLevel > 0 ? dungeon.MinLevel.ToString() : dungeon.OptimalLevel.ToString();
            int bonus = ServerSettings.Current.ExperienceBonusPercent;
            string xp = bonus > 0 ? $" (+{bonus}% server xp)" : "";
            await TellAsync(stream, $"[Mazmorras] Welcome to {dungeon.Name} " +
                                    $"(room {room}/{dungeon.Rooms.Count}, level {don}).{xp}");
        }

        private static Task TellAsync(NetworkStream stream, string text)
            => NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(text)));
    }
}
