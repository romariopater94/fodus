using Jondo.Unity.Launcher;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Jondo.Unity.Server.Diagnostics;
using Jondo.Unity.World.Client;

namespace Jondo.Unity.Server.Managers;

/// <summary>
/// The launcher's shop: items, sets and the four character changes. Everything is paid with
/// the account's SLMV (the coin the whole account holds), under <see cref="BreedChange.Gate"/>.
/// </summary>
public static class LauncherShop
{
    public const string BadArticle = "articulo";
    public const string BadName = "nombre";
    public const string NameTaken = "nombre-ocupado";
    public const string BadColors = "colores";
    public const string Pending = "pendiente";

    public static int NamePrice => ServerSettings.Current.NameChangePrice;
    public static int ColorsPrice => ServerSettings.Current.ColorChangePrice;
    public static int SexPrice => ServerSettings.Current.SexChangePrice;

    public sealed class Article
    {
        public string Id { get; set; } = "";
        public string Category { get; set; } = "";
        public string Name { get; set; } = "";
        public int Level { get; set; }
        public int Icon { get; set; }
        public long Price { get; set; }
        public int[] Items { get; set; } = Array.Empty<int>();
        public Part[]? Parts { get; set; }
    }

    public sealed class Part
    {
        public string Name { get; set; } = "";
        public int Icon { get; set; }
        public int Level { get; set; }
    }

    private sealed class ShopConfig
    {
        public List<(string Id, bool Active, HashSet<int> Types, long PerLevel, long Minimum)> Categories = new();
        public bool SetsActive = true;
        public long SetPerLevel = 6;
        public long SetMinimum = 300;
        public int SetMinLevel = 1;
        public Dictionary<string, long> Prices = new();
        public HashSet<string> Hidden = new();
    }

    private static readonly Dictionary<string, (DateTime Stamp, List<Article> Articles)> Cache = new();
    private static readonly object CacheGate = new();

    private static string ConfigPath => Path.Combine(Path.GetDirectoryName(Paths.ItemSetsJson)!, "tienda.json");

    private const string DefaultConfig = """
        {
          "categorias": [
            { "id": "dofus",      "activa": true, "tipos": [23, 151],  "precioPorNivel": 40, "precioMinimo": 500 },
            { "id": "mascotas",   "activa": true, "tipos": [18, 121],  "precioPorNivel": 15, "precioMinimo": 300 },
            { "id": "apariencia", "activa": true, "tipos": [199,246,247,248,249,250,251], "precioPorNivel": 0, "precioMinimo": 1500 }
          ],
          "sets": { "activa": true, "precioPorNivelDePieza": 6, "precioMinimo": 300, "nivelMinimo": 1 },
          "precios": {},
          "ocultos": []
        }
        """;

    private static ShopConfig ReadConfig()
    {
        string path = ConfigPath;
        try
        {
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, DefaultConfig);
                Console.WriteLine($"[Shop] Created {Path.GetFileName(path)} with the default prices.");
            }
            using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
            var config = new ShopConfig();
            if (doc.RootElement.TryGetProperty("categorias", out var categories))
                foreach (var c in categories.EnumerateArray())
                {
                    string id = c.TryGetProperty("id", out var i) ? i.GetString() ?? "" : "";
                    if (id.Length == 0) continue;
                    bool active = !c.TryGetProperty("activa", out var a) || a.ValueKind != JsonValueKind.False;
                    var types = new HashSet<int>();
                    if (c.TryGetProperty("tipos", out var ts))
                        foreach (var t in ts.EnumerateArray()) if (t.TryGetInt32(out int n)) types.Add(n);
                    long per = c.TryGetProperty("precioPorNivel", out var p) ? p.GetInt64() : 0;
                    long min = c.TryGetProperty("precioMinimo", out var m) ? m.GetInt64() : 0;
                    config.Categories.Add((id, active, types, per, min));
                }
            if (doc.RootElement.TryGetProperty("sets", out var sets))
            {
                config.SetsActive = !sets.TryGetProperty("activa", out var a) || a.ValueKind != JsonValueKind.False;
                if (sets.TryGetProperty("precioPorNivelDePieza", out var p)) config.SetPerLevel = p.GetInt64();
                if (sets.TryGetProperty("precioMinimo", out var m)) config.SetMinimum = m.GetInt64();
                if (sets.TryGetProperty("nivelMinimo", out var l) && l.TryGetInt32(out int lv)) config.SetMinLevel = lv;
            }
            if (doc.RootElement.TryGetProperty("precios", out var prices))
                foreach (var p in prices.EnumerateObject()) config.Prices[p.Name] = p.Value.GetInt64();
            if (doc.RootElement.TryGetProperty("ocultos", out var hidden))
                foreach (var h in hidden.EnumerateArray()) if (h.ValueKind == JsonValueKind.String) config.Hidden.Add(h.GetString() ?? "");
            return config;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Shop] Could not read tienda.json: {ex.Message}");
            return new ShopConfig();
        }
    }

    private static GameLanguage LanguageOf(string language) => language switch
    {
        "en" => GameLanguage.English,
        "fr" => GameLanguage.French,
        "de" => GameLanguage.German,
        "pt" => GameLanguage.Portuguese,
        _ => GameLanguage.Spanish,
    };

    private static string IdiomaOf(string language)
        => language is "en" or "fr" or "de" or "pt" ? language : "es";

    /// <summary>The catalogue the launcher draws: read from the client's own text table.</summary>
    public static List<Article> Catalogue(string language)
    {
        string idioma = IdiomaOf(language ?? "");
        string path = ConfigPath;
        DateTime stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
        lock (CacheGate)
        {
            if (Cache.TryGetValue(idioma, out var saved) && saved.Stamp == stamp) return saved.Articles;
        }

        var config = ReadConfig();
        var text = ClientText.Open(Paths.ClientTextFile(idioma), LanguageOf(idioma),
            why => Console.WriteLine($"[Shop] {why}"));
        var templates = new Dictionary<int, (int Type, int Level, int Icon, long NameId)>();
        using (var connection = new SqliteConnection(DatabaseManager.WorldConnectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Id, Data FROM ItemTemplates;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                long gid = reader.GetInt64(0);
                if (reader.IsDBNull(1)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(reader.GetString(1));
                    var root = doc.RootElement;
                    int type = root.TryGetProperty("typeId", out var t) && t.TryGetInt32(out int tv) ? tv : 0;
                    int level = root.TryGetProperty("level", out var l) && l.TryGetInt32(out int lv) ? lv : 0;
                    int icon = root.TryGetProperty("iconId", out var i) && i.TryGetInt32(out int iv) ? iv : 0;
                    long nameId = root.TryGetProperty("nameId", out var n) && n.TryGetInt64(out long nv) ? nv : 0;
                    templates[(int)gid] = (type, level, icon, nameId);
                }
                catch { }
            }
        }

        string NameOf(long nameId)
        {
            if (nameId <= 0 || text == null) return "";
            string name = text[nameId] ?? "";
            if (name.Length == 0 || name[0] is '[' or '#' or '{' ||
                name.IndexOf("TEST", StringComparison.OrdinalIgnoreCase) >= 0) return "";
            return name;
        }

        long Round(long n) => (long)Math.Round(n / 50.0, MidpointRounding.AwayFromZero) * 50;
        long Fixed(string id, long fallback) => config.Prices.TryGetValue(id, out long p) ? p : fallback;

        var articles = new List<Article>();
        foreach (var (gid, (type, level, icon, nameId)) in templates)
        {
            string id = gid.ToString(CultureInfo.InvariantCulture);
            if (config.Hidden.Contains(id)) continue;
            foreach (var category in config.Categories)
            {
                if (!category.Active || !category.Types.Contains(type)) continue;
                string name = NameOf(nameId);
                if (name.Length == 0) break;
                articles.Add(new Article
                {
                    Id = id, Category = category.Id, Name = name, Level = level, Icon = icon,
                    Price = Fixed(id, Round(Math.Max(category.Minimum, level * category.PerLevel))),
                    Items = new[] { gid },
                });
                break;
            }
        }

        if (config.SetsActive)
        {
            foreach (int setId in ItemSets.Ids)
            {
                string id = "s:" + setId.ToString(CultureInfo.InvariantCulture);
                if (config.Hidden.Contains(id)) continue;
                if (!ItemSets.TryGetItems(setId, out var parts) || parts.Count < 2) continue;
                var valid = parts.Where(templates.ContainsKey).ToArray();
                if (valid.Length < 2) continue;
                int level = valid.Max(g => templates[g].Level);
                if (level < config.SetMinLevel) continue;
                long price = valid.Sum(g => (long)templates[g].Level) * config.SetPerLevel;
                var pieces = valid.Select(g => new Part
                {
                    Name = NameOf(templates[g].NameId), Icon = templates[g].Icon, Level = templates[g].Level,
                }).ToArray();
                var iconPart = valid.FirstOrDefault(g => templates[g].Type == 16);
                if (iconPart == 0) iconPart = valid.FirstOrDefault(g => templates[g].Type == 17);
                if (iconPart == 0) iconPart = valid[0];
                articles.Add(new Article
                {
                    Id = id, Category = "sets",
                    Name = NameOf(setId == 0 ? 0 : setId) is { Length: > 0 } setName ? setName
                           : string.Join(" + ", pieces.Select(p => p.Name).Where(n => n.Length > 0).Distinct()),
                    Level = level, Icon = templates[iconPart].Icon,
                    Price = Fixed(id, Round(Math.Max(config.SetMinimum, price))),
                    Items = valid, Parts = pieces,
                });
            }
        }

        lock (CacheGate) Cache[idioma] = (stamp, articles);
        return articles;
    }

    /// <summary>The common payment frame: one lock, no connected account, one transaction.</summary>
    private static string Pay(long cuenta, long personaje, long precio, string tipo,
                              Func<SqliteConnection, SqliteTransaction, long, string?> deliver)
    {
        lock (BreedChange.Gate)
        {
            if (BreedChange.AccountInGame(cuenta)) return BreedChange.AccountOnline;
            using var connection = BreedChange.Open();
            using var tx = connection.BeginTransaction();
            var character = DatabaseManager.GetCharacterById(connection, personaje);
            if (character == null || character.AccountId != cuenta) return BreedChange.NotYours;
            if (!BreedChange.Spend(connection, tx, cuenta, personaje, precio)) return BreedChange.NotEnoughCoins;
            string? reason = deliver(connection, tx, personaje);
            if (reason != null) return reason;
            tx.Commit();
        }
        ActivityJournal.Current.Write("shop." + tipo, cuenta, personaje);
        return "";
    }

    public static string Rename(long cuenta, long personaje, string nombre)
    {
        nombre = (nombre ?? "").Trim();
        if (!CharacterNames.IsValid(nombre)) return BadName;
        if (CharacterRemodel.PendingOf(personaje) != CharacterRemodel.Change.None) return Pending;
        return Pay(cuenta, personaje, NamePrice, "rename", (connection, tx, id) =>
        {
            using var taken = connection.CreateCommand();
            taken.Transaction = tx;
            taken.CommandText = "SELECT 1 FROM Characters WHERE Name=$n COLLATE NOCASE AND Id<>$c LIMIT 1;";
            taken.Parameters.AddWithValue("$n", nombre);
            taken.Parameters.AddWithValue("$c", id);
            if (taken.ExecuteScalar() != null) return NameTaken;
            using var update = connection.CreateCommand();
            update.Transaction = tx;
            update.CommandText = "UPDATE Characters SET Name=$n WHERE Id=$c;";
            update.Parameters.AddWithValue("$n", nombre);
            update.Parameters.AddWithValue("$c", id);
            update.ExecuteNonQuery();
            return null;
        });
    }

    public static string Recolor(long cuenta, long personaje, long[] colores)
    {
        if (colores == null || colores.Length != 6 ||
            colores.Any(c => c > 0xFFFFFF)) return BadColors;
        return Pay(cuenta, personaje, ColorsPrice, "colors", (connection, tx, id) =>
        {
            using var update = connection.CreateCommand();
            update.Transaction = tx;
            var parts = new string[6];
            for (int i = 0; i < 6; i++)
            {
                string key = "$c" + i.ToString(CultureInfo.InvariantCulture);
                update.Parameters.AddWithValue(key, colores[i] < 0 ? (object?)DBNull.Value : (int)colores[i]);
                parts[i] = $"Color{i + 1}={key}";
            }
            update.CommandText = "UPDATE Characters SET " + string.Join(", ", parts) + " WHERE Id=$id;";
            update.Parameters.AddWithValue("$id", id);
            update.ExecuteNonQuery();
            return null;
        });
    }

    public static string ChangeSex(long cuenta, long personaje)
    {
        if (CharacterRemodel.PendingOf(personaje) != CharacterRemodel.Change.None) return Pending;
        string reason = Pay(cuenta, personaje, SexPrice, "sex", (connection, tx, id) =>
        {
            var character = DatabaseManager.GetCharacterById(connection, id);
            if (character == null) return BreedChange.Failed;
            int sex = character.Sex == 1 ? 0 : 1;
            int head = HeadTable.Counterpart(character.HeadId, character.Breed, sex);
            if (head <= 0) head = HeadTable.DefaultHeadId(character.Breed, sex);
            using var update = connection.CreateCommand();
            update.Transaction = tx;
            update.CommandText = "UPDATE Characters SET Sex=$s, HeadId=$h WHERE Id=$c;";
            update.Parameters.AddWithValue("$s", sex);
            update.Parameters.AddWithValue("$h", head);
            update.Parameters.AddWithValue("$c", id);
            update.ExecuteNonQuery();
            return null;
        });
        if (reason.Length == 0) Wardrobe.SaveBody(personaje, Wardrobe.None);
        return reason;
    }

    /// <summary>Buy an article (a gid, or "s:&lt;setId&gt;") and deliver its pieces to the bag.</summary>
    public static string Buy(long cuenta, long personaje, string articleId, out Article? bought)
    {
        bought = null;
        var article = Catalogue("es").FirstOrDefault(a =>
            string.Equals(a.Id, articleId, StringComparison.OrdinalIgnoreCase));
        if (article == null) return BadArticle;

        var pieces = new List<(int Gid, string Effects)>();
        foreach (int gid in article.Items)
        {
            string effects = "[]";
            if (DatabaseManager.TryGetItemTemplateEffects(gid, out var fromTemplate)) effects = fromTemplate;
            if (Pets.IsPet(gid)) effects = Forgemagic.Serialize(Pets.Fresh(gid));
            pieces.Add((gid, effects));
        }

        string reason = Pay(cuenta, personaje, article.Price, "buy", (connection, tx, id) =>
        {
            foreach (var (gid, effects) in pieces)
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = tx;
                insert.CommandText = @"INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects)
                                       VALUES ($c, $u, $g, 1, 63, $e);";
                insert.Parameters.AddWithValue("$c", id);
                insert.Parameters.AddWithValue("$u", DatabaseManager.NextItemUid());
                insert.Parameters.AddWithValue("$g", gid);
                insert.Parameters.AddWithValue("$e", effects);
                insert.ExecuteNonQuery();
            }
            return null;
        });
        if (reason.Length == 0) bought = article;
        return reason;
    }
}
