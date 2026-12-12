using System;
using System.Collections.Generic;
using System.Text;

namespace Jondo.Unity.Server.Managers
{
    /// <summary>
    /// The haven bag lottery: the machine next to the chest, with drawing 51031, which only
    /// exists inside the haven bag and on one more map in the whole world.
    ///
    /// Here it has no limit on rolls, and what it drops is not junk: it takes a real piece of equipment
    /// from the game's catalogue and brings it out with exaggerated effects. A ring with +3 AP and +3 MP, a
    /// cape with 500 of an element, that sort of thing. The effects are the real ones —111 is AP,
    /// 128 MP, 118 strength and so on— with values no item of the game carries.
    ///
    /// The item that comes out is OURS: it is given a uid from the high range so it does not clash with anything in
    /// the database, and it is written to the inventory like any other.
    /// </summary>
    public static class Lottery
    {
        /// <summary>The machine's drawing.</summary>
        public const int Gfx = 51031;

        /// <summary>
        /// The type it is declared with, and the skill it offers. Both come from the real captures
        /// of using the machine, not from guessing:
        ///
        ///   client   iwo { f1: skill uid, f2: 516925 }
        ///   server   iwn { f1: 1, f2: 516925, f4: 184, f5: who }
        ///
        /// The skill is 184. And the type is -1: crossing all the jss of the captures, the
        /// elements offering 184 always come out with the type at -1, 198 times among them all.
        /// Giving it 85, the client called it "Cofre" and offered "Abrir", which is what is next
        /// to it, not it.
        /// </summary>
        public const int Type = -1;

        public const int Skill = 184;

        /// <summary>The shared die: several fights and sessions draw from it at once, and a plain
        /// Random used from two threads breaks for good and draws zeros.</summary>
        private static readonly Random _rand = Random.Shared;

        /// <summary>Between two draws of the same character: six hours.</summary>
        public static readonly TimeSpan Cooldown = TimeSpan.FromHours(6);

        /// <summary>Seconds this character still has to wait; zero when he may draw.</summary>
        public static long CooldownLeft(long characterId)
        {
            try
            {
                using var connection = Open();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT LastDraw FROM CharacterLottery WHERE CharacterId = $c;";
                command.Parameters.AddWithValue("$c", characterId);
                if (command.ExecuteScalar() is long ultima && ultima > 0)
                {
                    long quedan = ultima + (long)Cooldown.TotalSeconds - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    return quedan > 0 ? quedan : 0;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Lottery] Could not read the draws of {characterId}: {ex.Message}");
            }
            return 0;
        }

        /// <summary>Notes that this character has just drawn, for the next six hours.</summary>
        private static void MarkDrawn(long characterId)
        {
            try
            {
                using var connection = Open();
                using var command = connection.CreateCommand();
                command.CommandText = @"
                    CREATE TABLE IF NOT EXISTS CharacterLottery (
                        CharacterId INTEGER PRIMARY KEY,
                        LastDraw INTEGER NOT NULL
                    );";
                command.ExecuteNonQuery();
                command.CommandText =
                    "INSERT INTO CharacterLottery (CharacterId, LastDraw) VALUES ($c, $t) " +
                    "ON CONFLICT(CharacterId) DO UPDATE SET LastDraw = $t;";
                command.Parameters.AddWithValue("$c", characterId);
                command.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                command.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Lottery] Could not note the draw of {characterId}: {ex.Message}");
            }
        }

        private static Microsoft.Data.Sqlite.SqliteConnection Open()
        {
            var connection = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
            connection.Open();
            return connection;
        }

        /// <summary>A prize: which effect and between which values, all above what exists.</summary>
        private readonly record struct Prize(int Effect, int Min, int Max);

        /// <summary>
        /// The big effects, with their real identifiers. The first two are the ones that make
        /// an item unthinkable: AP and MP do not go above +1 in the real game.
        /// </summary>
        private static readonly Prize[] Exotic =
        {
            new Prize(111, 3, 3),      // PA
            new Prize(128, 3, 3),      // PM
            new Prize(158, 200, 400),  // poder
            new Prize(138, 300, 600),  // potencia
            new Prize(115, 50, 100),   // % critical
            new Prize(182, 5, 8),      // summons
        };

        /// <summary>The five characteristics, which come out over the top.</summary>
        private static readonly Prize[] Elemental =
        {
            new Prize(118, 400, 700),   // fuerza
            new Prize(123, 400, 700),   // suerte
            new Prize(126, 400, 700),   // inteligencia
            new Prize(119, 400, 700),   // agilidad
            new Prize(124, 200, 400),   // wisdom
            new Prize(125, 1000, 2500), // vitalidad
        };

        /// <summary>The equipment slots the piece is taken from: rings, cape, hat, belt, boots, amulet.</summary>
        private static readonly int[] WearableTypes = { 1, 9, 10, 11, 16, 17 };

        /// <summary>
        /// Who signs what comes out. An exomaged item carries the smithmage's name, and the effect
        /// that draws it is 988: "Fabricado por: #4", where the #4 is this string.
        /// </summary>
        public const string Forgemage = "#LOTTERY#";

        /// <summary>The effect that carries that name.</summary>
        private const int SignatureEffect = 988;

        public static Interactives.Element Of(long mapId)
            => Merkasako.IsHavenBag(mapId) ? Interactives.ElementByGfx(mapId, Gfx) : default;

        /// <summary>
        /// One roll. Returns the item already written to the database and to the inventory, or null
        /// if it could not be done.
        ///
        /// The item comes out ORIGINAL: its own effects, each rolled once inside the ranges its
        /// template declares, and nothing else. No impossible PA, no five hundred of an element --
        /// the machine hands out a plain piece of equipment of the level its player has.
        /// </summary>
        public static HavenBagStore.StoredItem? Draw(long characterId)
        {
            int gid = PickWearable(characterId);
            if (gid == 0) return null;

            var template = Forgemagic.TemplateOf(gid);
            var effects = (template != null ? Forgemagic.Roll(template, _rand) : new List<Equipment.ItemEffect>())
                .Select(e => new[] { (int)e.Effect, (int)e.Value, (int)e.DiceNum, (int)e.DiceSide })
                .ToList();

            long uid = NextUid();
            string json = Serialise(effects);

            if (!DatabaseManager.InsertCharacterItem(uid, characterId, gid, 1, Equipment.Bag, json))
                return null;

            Equipment.Add(uid, gid, 1, Equipment.Bag, json);
            MarkDrawn(characterId);

            Console.WriteLine($"[Lottery] Item {gid} comes out (uid {uid}) with its own {effects.Count} effect(s).");

            return new HavenBagStore.StoredItem
            {
                Uid = uid,
                Gid = gid,
                Quantity = 1,
                Effects = json,
            };
        }

        private static int[] Roll(Prize prize)
        {
            int value = prize.Min >= prize.Max ? prize.Min : _rand.Next(prize.Min, prize.Max + 1);
            // [effect, value, die, side]: without dice, which is what a fixed bonus carries.
            return new[] { prize.Effect, value, 0, 0 };
        }

        /// <summary>
        /// The effects the way the database keeps them:
        ///
        ///   [[118,650,0,0], [127,40,35,45], ...]
        ///
        /// All four numbers, because a weapon damage line keeps its range in the last two, and no
        /// signature: the item that comes out is an original one and must not look exomaged.
        /// </summary>
        private static string Serialise(List<int[]> effects)
        {
            var sb = new StringBuilder("[");
            for (int i = 0; i < effects.Count; i++)
            {
                var e = effects[i];
                if (i > 0) sb.Append(',');
                sb.Append('[').Append(e[0]).Append(',').Append(e[1])
                  .Append(',').Append(e[2]).Append(',').Append(e[3]).Append(']');
            }
            return sb.Append(']').ToString();
        }

        /// <summary>
        /// The item the machine hangs its effects on: a piece of equipment of the level its player
        /// has — never a level-200 cape on a level-10 character — and one draw in a hundred a
        /// dofus instead, the only way one ever comes out of here.
        /// </summary>
        private static int PickWearable(long characterId)
        {
            int nivel = LevelOf(characterId);
            try
            {
                using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                    DatabaseManager.WorldConnectionString);
                connection.Open();

                // One in a hundred: a dofus.
                if (_rand.Next(100) == 0)
                {
                    var dofus = connection.CreateCommand();
                    dofus.CommandText =
                        "SELECT Id FROM ItemTemplates WHERE Type = 23 ORDER BY RANDOM() LIMIT 1;";
                    if (dofus.ExecuteScalar() is long cual && cual > 0) return (int)cual;
                }

                // Equipment of his own level, ten below at the most, and anything below if the
                // catalogue has nothing in that band.
                foreach (string banda in new[] { "BETWEEN $a AND $b", "<= $n" })
                {
                    var command = connection.CreateCommand();
                    command.CommandText =
                        "SELECT Id FROM ItemTemplates WHERE Type IN (" +
                        string.Join(",", WearableTypes) + ") AND " +
                        "CAST(json_extract(Data, '$.level') AS INTEGER) " + banda +
                        " ORDER BY RANDOM() LIMIT 1;";
                    command.Parameters.AddWithValue("$n", nivel);
                    command.Parameters.AddWithValue("$a", Math.Max(1, nivel - 10));
                    command.Parameters.AddWithValue("$b", nivel);
                    if (command.ExecuteScalar() is long gid && gid > 0) return (int)gid;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Lottery] Could not pick an item: {ex.Message}");
            }
            return 0;
        }

        /// <summary>The level of whoever is rolling, one when there is no such character.</summary>
        private static int LevelOf(long characterId)
        {
            try
            {
                using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                    DatabaseManager.WorldConnectionString);
                connection.Open();
                var command = connection.CreateCommand();
                command.CommandText = "SELECT Level FROM Characters WHERE Id = $c;";
                command.Parameters.AddWithValue("$c", characterId);
                if (command.ExecuteScalar() is long level && level > 0) return (int)level;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Lottery] Could not read the level of {characterId}: {ex.Message}");
            }
            return 1;
        }

        /// <summary>The prize's uid. DatabaseManager hands it out, one for the whole server.</summary>
        private static long NextUid() => DatabaseManager.NextItemUid();
    }
}
