using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Jondo.Unity.Server.Managers;

/// <summary>
/// A second chance at loot: one set piece (20 %) and one Dofus (1 %) for each winner of a fight,
/// drawn from the bestiary of the subarea where the fight happened. A single roll per monster and
/// per winner, so nobody gets two of either from the same kill.
/// </summary>
public static class ZoneLoot
{
    public const double SetChancePercent = 20.0;
    public const double DofusChancePercent = 1.0;
    private const int DofusType = 23;

    private static readonly object Gate = new();
    private static readonly Dictionary<int, int[]> SetPieces = [];
    private static readonly Dictionary<int, int[]> DofusPieces = [];

    /// <summary>A set piece from the monsters of that subarea, or zero if the bestiary has none.</summary>
    public static int PickSetPiece(int subAreaId, Random random)
    {
        var pieces = Pieces(subAreaId, dofus: false);
        return pieces.Length == 0 ? 0 : pieces[random.Next(pieces.Length)];
    }

    /// <summary>A Dofus from the monsters of that subarea, or zero if the bestiary has none.</summary>
    public static int PickDofus(int subAreaId, Random random)
    {
        var pieces = Pieces(subAreaId, dofus: true);
        return pieces.Length == 0 ? 0 : pieces[random.Next(pieces.Length)];
    }

    private static int[] Pieces(int subAreaId, bool dofus)
    {
        lock (Gate)
        {
            var cache = dofus ? DofusPieces : SetPieces;
            if (cache.TryGetValue(subAreaId, out var known)) return known;
            var (min, max) = BestiaryBand(subAreaId);
            var found = new List<int>();
            if (dofus)
            {
                foreach (int item in DatabaseManager.ItemTemplatesOfType(DofusType))
                    if (LevelOf(item) is int level && level >= min && level <= max) found.Add(item);
            }
            else
            {
                foreach (int setId in ItemSets.Ids)
                {
                    if (!ItemSets.TryGetItems(setId, out var items)) continue;
                    foreach (int item in items)
                        if (LevelOf(item) is int level && level >= min && level <= max && !found.Contains(item))
                            found.Add(item);
                }
            }
            var answer = found.ToArray();
            cache[subAreaId] = answer;
            return answer;
        }
    }

    /// <summary>
    /// The level band of the monsters the game puts in this subarea. The bestiary is the
    /// Subareas.Monsters roster; when a subarea has no roster, any level is allowed.
    /// </summary>
    private static (int Min, int Max) BestiaryBand(int subAreaId)
    {
        if (subAreaId <= 0) return (1, int.MaxValue);
        try
        {
            using var connection = new SqliteConnection(DatabaseManager.WorldConnectionString);
            connection.Open();
            var command = connection.CreateCommand();
            command.CommandText = "SELECT Monsters FROM Subareas WHERE Id = $s LIMIT 1;";
            command.Parameters.AddWithValue("$s", subAreaId);
            if (command.ExecuteScalar() is not string json) return (1, int.MaxValue);
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("Array", out var monsters)) return (1, int.MaxValue);
            int min = int.MaxValue, max = 0;
            foreach (var monster in monsters.EnumerateArray())
            {
                if (!monster.TryGetInt32(out int id)) continue;
                var stats = DatabaseManager.GetMonsterGradeStats(id, 4);
                if (stats == null || stats.Level <= 0) continue;
                min = Math.Min(min, stats.Level);
                max = Math.Max(max, stats.Level);
            }
            if (max == 0) return (1, int.MaxValue);
            return (Math.Max(1, min - 10), max + 10);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ZoneLoot] Could not read the bestiary of subarea {subAreaId}: {ex.Message}");
            return (1, int.MaxValue);
        }
    }

    private static int? LevelOf(int item)
    {
        try
        {
            using var connection = new SqliteConnection(DatabaseManager.WorldConnectionString);
            connection.Open();
            var command = connection.CreateCommand();
            command.CommandText = "SELECT Data FROM ItemTemplates WHERE Id = $id LIMIT 1;";
            command.Parameters.AddWithValue("$id", item);
            if (command.ExecuteScalar() is not string json) return null;
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("level", out var level) && level.TryGetInt32(out int value)
                ? value
                : null;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ZoneLoot] Could not read the level of item {item}: {ex.Message}");
            return null;
        }
    }
}
