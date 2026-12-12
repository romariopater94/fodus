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
    /// The Ice Dofus contract: three stages written in <c>content/fights/ice_dofus_stages.json</c>.
    /// The experienced adventurer at the zaap of the Burgo de Frigost (map 54172969) hands it out.
    /// Unlike the eighteen-stage contract, a stage here may ask for four or five dungeons and pays
    /// its own experience for each one; every reward is delivered when the stage is finished.
    /// </summary>
    public static class IceDofusContracts
    {
        // Frigostina, not the adventurer of Astrub: a different template means the Astrub
        // contract's notice and blank replies can never be mixed into this one.
        public const int GiverNpc = 1277;
        public const int GiverMap = 54172969;
        public const long AcceptReply = 9900010;
        public const long StatusReply = 9900011;

        /// <summary>The two visible answers of the adventurer's own template. Her custom replies
        /// are drawn blank by the client, so these labelled ones have to work too — otherwise a
        /// player clicks the only button he can see and nothing happens.</summary>
        // Frigostina's client template only draws the two replies tied to her own opening (7693):
        // 7724 «Toma los frostizz frescos.» and 16371 «Toma los sacos.». Replies merely listed in
        // dialogReplies but not attached to that phrase are never painted, so these are the ones
        // that must do the work.
        public const long VisibleAcceptReply = 7724;
        public const long VisibleStatusReply = 16371;

        public const string AuthoredFile = "fights/ice_dofus_stages.json";

        private static readonly object _lock = new object();
        private static bool _tableReady;
        private static List<Stage>? _stages;

        public sealed class Entry
        {
            public string Name { get; init; } = "";
            public int Level { get; init; }
            public int Dungeon { get; init; }
        }

        public sealed class ItemReward
        {
            public int Gid { get; init; }
            public int Quantity { get; init; }
        }

        public sealed class StageReward
        {
            public long Xp { get; init; }
            public long Kamas { get; init; }
            public int JondoCoins { get; init; }
            public List<ItemReward> Items { get; init; } = new();
        }

        public sealed class Stage
        {
            public string Name { get; init; } = "";
            public List<Entry> Dungeons { get; init; } = new();
            public long XpPerDungeon { get; init; }
            public StageReward Reward { get; init; } = new();
        }

        public sealed class Contract
        {
            public int Stage { get; set; } = 1;
            public List<int> Dungeons { get; set; } = new();
            public HashSet<int> Done { get; set; } = new();
            public long StartedAt { get; set; }
            public long CompletedAt { get; set; }

            public bool Finished => CompletedAt > 0;
            public bool Active => !Finished && Dungeons.Count > 0 && Dungeons.Any(d => !Done.Contains(d));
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
                        CREATE TABLE IF NOT EXISTS CharacterIceDofusContracts (
                            CharacterId INTEGER PRIMARY KEY,
                            Stage INTEGER NOT NULL DEFAULT 1,
                            DungeonIds TEXT NOT NULL,
                            Done TEXT NOT NULL DEFAULT '',
                            StartedAt INTEGER NOT NULL DEFAULT 0,
                            CompletedAt INTEGER NOT NULL DEFAULT 0
                        );";
                    cmd.ExecuteNonQuery();

                    // Same old-table repair as the dungeon contract: an UPSERT on CharacterId
                    // cannot work until the column really is a key.
                    try
                    {
                        cmd.CommandText = @"
                            CREATE UNIQUE INDEX IF NOT EXISTS Idx_CharacterIceDofusContracts_CharacterId
                            ON CharacterIceDofusContracts(CharacterId);";
                        cmd.ExecuteNonQuery();
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[Hielo] Could not key the contract table: {ex.Message}");
                    }
                    _tableReady = true;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Hielo] Could not create the contract table: {ex.Message}");
                }
            }
        }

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
                        using var doc = JsonDocument.Parse(File.ReadAllText(path));
                        foreach (var row in doc.RootElement.GetProperty("stages").EnumerateArray())
                        {
                            var dungeons = new List<Entry>();
                            foreach (var one in row.GetProperty("dungeons").EnumerateArray())
                                dungeons.Add(new Entry
                                {
                                    Name = Text(one, "name"),
                                    Level = (int)Num(one, "level"),
                                    Dungeon = (int)Num(one, "dungeon"),
                                });

                            var reward = new StageReward();
                            if (row.TryGetProperty("reward", out var r))
                            {
                                reward = new StageReward
                                {
                                    Xp = Num(r, "xp"),
                                    Kamas = Num(r, "kamas"),
                                    JondoCoins = (int)Num(r, "jc"),
                                };
                                if (r.TryGetProperty("items", out var items))
                                    foreach (var one in items.EnumerateArray())
                                        reward.Items.Add(new ItemReward
                                        {
                                            Gid = (int)Num(one, "gid"),
                                            Quantity = (int)(Num(one, "quantity") == 0 ? 1 : Num(one, "quantity")),
                                        });
                            }

                            stages.Add(new Stage
                            {
                                Name = Text(row, "name"),
                                Dungeons = dungeons,
                                XpPerDungeon = Num(row, "xpPerDungeon"),
                                Reward = reward,
                            });
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[Hielo] Could not read the stages: {ex.Message}");
                    }
                    _stages = stages;
                    Console.WriteLine($"[Hielo] {stages.Count} stage(s), {stages.Sum(s => s.Dungeons.Count)} dungeons.");
                    return stages;
                }
            }
        }

        private static long Num(JsonElement element, string name)
            => element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n)
                ? n : 0;

        private static string Text(JsonElement element, string name)
            => element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        private static Stage? StageOf(int number)
            => number >= 1 && number <= Stages.Count ? Stages[number - 1] : null;

        public static Contract? Read(long characterId)
        {
            EnsureTable();
            if (characterId <= 0) return null;
            try
            {
                using var conn = new SqliteConnection(DatabaseManager.WorldConnectionString);
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT Stage, DungeonIds, Done, StartedAt, CompletedAt FROM CharacterIceDofusContracts WHERE CharacterId=$c;";
                cmd.Parameters.AddWithValue("$c", characterId);
                int stage;
                long started, completed;
                string ids, done;
                using (var rd = cmd.ExecuteReader())
                {
                    if (!rd.Read()) return null;
                    stage = rd.GetInt32(0);
                    ids = rd.GetString(1);
                    done = rd.GetString(2);
                    started = rd.GetInt64(3);
                    completed = rd.GetInt64(4);
                }

                var written = StageOf(stage);
                var dungeons = written?.Dungeons.Select(d => d.Dungeon).ToList() ?? Split(ids);
                var doneSet = new HashSet<int>(Split(done));
                doneSet.RemoveWhere(id => !dungeons.Contains(id));
                return new Contract
                {
                    Stage = stage,
                    Dungeons = dungeons,
                    Done = doneSet,
                    StartedAt = started,
                    CompletedAt = completed,
                };
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Hielo] Could not read the contract of {characterId}: {ex.Message}");
                return null;
            }
        }

        private static void Save(long characterId, Contract contract)
            => SaveTo(DatabaseManager.WorldConnectionString, characterId, contract);

        /// <summary>Works on the live table even when it has no key: update first, insert if no row changed.</summary>
        internal static void SaveTo(string connectionString, long characterId, Contract contract)
        {
            EnsureTableIn(connectionString);
            try
            {
                using var conn = new SqliteConnection(connectionString);
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    UPDATE CharacterIceDofusContracts
                       SET Stage=$e, DungeonIds=$d, Done=$o, StartedAt=$s, CompletedAt=$f
                     WHERE CharacterId=$c;";
                AddParameters(cmd, characterId, contract);
                if (cmd.ExecuteNonQuery() > 0) return;

                cmd.CommandText = @"
                    INSERT INTO CharacterIceDofusContracts (CharacterId, Stage, DungeonIds, Done, StartedAt, CompletedAt)
                    VALUES ($c, $e, $d, $o, $s, $f);";
                cmd.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Hielo] Could not save the contract of {characterId}: {ex.Message}");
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

        /// <summary>The adventurer's answer: take the contract, or ask how far it is.</summary>
        public static async Task StartAsync(NetworkStream stream, long characterId)
        {
            if (characterId <= 0) return;
            var contract = Read(characterId);
            if (contract == null)
            {
                var stage = StageOf(1);
                if (stage == null) { await TellAsync(stream, "[Hielo] No stages are written."); return; }
                contract = new Contract
                {
                    Stage = 1,
                    Dungeons = stage.Dungeons.Select(d => d.Dungeon).ToList(),
                    StartedAt = Now,
                };
                Save(characterId, contract);
                await TellAsync(stream, "[Hielo] Contract accepted. " + Describe(contract));
                return;
            }
            await StatusAsync(stream, contract);
        }

        public static async Task StatusAsync(NetworkStream stream, long characterId)
        {
            var contract = Read(characterId);
            if (contract == null)
            {
                await TellAsync(stream, "[Hielo] You have no contract. Talk to the adventurer at the zaap of the Burgo de Frigost.");
                return;
            }
            await StatusAsync(stream, contract);
        }

        private static async Task StatusAsync(NetworkStream stream, Contract contract)
        {
            if (contract.Finished)
            {
                await TellAsync(stream, "[Hielo] You have finished F1, F2 and F3. You already have the Ice Dofus.");
                return;
            }
            var stage = StageOf(contract.Stage);
            if (stage == null) return;
            int done = contract.Dungeons.Count(d => contract.Done.Contains(d));
            await TellAsync(stream, $"[Hielo] Stage {stage.Name} ({done}/{contract.Dungeons.Count}): {Describe(contract)}. " +
                                    $"+{stage.XpPerDungeon:N0} xp per dungeon. Reward on finishing: {RewardText(stage.Reward)}.");
        }

        /// <summary>The .hielo command: take the contract with «aceptar», otherwise report it.</summary>
        public static async Task CommandAsync(NetworkStream stream, long characterId, string rest)
        {
            string orden = (rest ?? "").Trim();
            if (orden.Equals("aceptar", StringComparison.OrdinalIgnoreCase) ||
                orden.Equals("accept", StringComparison.OrdinalIgnoreCase) ||
                orden.Equals("start", StringComparison.OrdinalIgnoreCase))
                await StartAsync(stream, characterId);
            else
                await StatusAsync(stream, characterId);
        }

        /// <summary>A dungeon's last room fell: tick it off and pay the stage when all are done.</summary>
        public static async Task OnDungeonClearedAsync(NetworkStream stream, long characterId, int dungeonId)
        {
            if (characterId <= 0 || dungeonId <= 0) return;
            var contract = Read(characterId);
            if (contract == null || !contract.Active || !contract.Dungeons.Contains(dungeonId)) return;
            if (!contract.Done.Add(dungeonId)) return;   // one entry per dungeon id

            var stage = StageOf(contract.Stage);
            if (stage == null) return;

            await CharacterRewards.GiveExperienceAsync(stream, stage.XpPerDungeon);
            CharacterRewards.Save();

            if (contract.Dungeons.Any(d => !contract.Done.Contains(d)))
            {
                Save(characterId, contract);
                await TellAsync(stream, $"[Hielo] Stage {stage.Name}: {contract.Done.Count}/{contract.Dungeons.Count}. " +
                                        $"+{stage.XpPerDungeon:N0} xp.");
                return;
            }

            contract.CompletedAt = 0;
            await GiveStageRewardAsync(stream, stage);
            if (contract.Stage < Stages.Count)
            {
                contract.Stage++;
                var next = StageOf(contract.Stage)!;
                contract.Dungeons = next.Dungeons.Select(d => d.Dungeon).ToList();
                contract.Done = new HashSet<int>();
                Save(characterId, contract);
                await TellAsync(stream, $"[Hielo] Stage {next.Name} opened: {Describe(contract)}");
            }
            else
            {
                contract.CompletedAt = Now;
                Save(characterId, contract);
                await TellAsync(stream, "[Hielo] Stage F3 finished! You already have the Ice Dofus.");
            }
        }

        private static async Task GiveStageRewardAsync(NetworkStream stream, Stage stage)
        {
            var reward = stage.Reward;
            if (reward.Xp > 0) await CharacterRewards.GiveExperienceAsync(stream, reward.Xp);
            if (reward.Kamas > 0) await CharacterRewards.GiveKamasAsync(stream, reward.Kamas);
            if (reward.JondoCoins > 0) await Equipment.GiveAsync(stream, JondoCoin.TemplateId, reward.JondoCoins);
            foreach (var item in reward.Items)
                if (item.Gid > 0 && item.Quantity > 0)
                    await Equipment.GiveAsync(stream, item.Gid, item.Quantity);
            CharacterRewards.Save();
            await TellAsync(stream, $"[Hielo] Reward for stage {stage.Name}: {RewardText(reward)}");
        }

        private static string RewardText(StageReward reward)
        {
            var parts = new List<string>();
            if (reward.Xp > 0) parts.Add($"{reward.Xp:N0} xp");
            if (reward.Kamas > 0) parts.Add($"{reward.Kamas:N0} kamas");
            if (reward.JondoCoins > 0) parts.Add($"{reward.JondoCoins:N0} JC");
            foreach (var item in reward.Items)
                parts.Add($"{item.Quantity:N0}× {NameOfItem(item.Gid)}");
            return string.Join(", ", parts);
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

        /// <summary>The names of the stage's dungeons, with a tick on the cleared ones.</summary>
        public static string Describe(Contract contract)
        {
            var stage = StageOf(contract.Stage);
            if (stage == null) return "—";
            return string.Join(" · ", stage.Dungeons.Select(d =>
                (contract.Done.Contains(d.Dungeon) ? "✓ " : "") + d.Name + " (level " + d.Level + ")"));
        }

        private static Task TellAsync(NetworkStream stream, string text)
            => NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(text)));
    }
}
