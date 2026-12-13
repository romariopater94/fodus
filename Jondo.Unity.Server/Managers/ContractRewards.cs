using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Jondo.Unity.Server.Managers;

/// <summary>
/// Pays a contract's stages straight into the database, with no client session: the admin's
/// «fill the contracts» command has to work on characters who are offline, and the reward
/// handlers themselves need a live session to send their windows to.
/// </summary>
public static class ContractRewards
{
    /// <summary>Grants every stage of both contracts to that character. Returns a short summary.</summary>
    public static string GrantAll(long characterId)
    {
        long xp = 0, kamas = 0, coins = 0;
        var items = new List<(int Gid, int Quantity)>();

        foreach (var stage in DungeonContracts.Stages)
        {
            var reward = stage.Reward;
            if (reward == null) xp += DungeonContracts.XpPerDungeon * DungeonContracts.Required;
            else
            {
                xp += reward.Xp;
                kamas += reward.Kamas;
                coins += reward.JondoCoins;
                if (reward.Dofus > 0) items.Add((reward.Dofus, 1));
            }
        }
        foreach (var stage in IceDofusContracts.Stages)
        {
            var reward = stage.Reward;
            xp += reward.Xp;
            kamas += reward.Kamas;
            coins += reward.JondoCoins;
            foreach (var item in reward.Items) items.Add((item.Gid, item.Quantity));
        }

        using var connection = new SqliteConnection(DatabaseManager.WorldConnectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction();

        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT Experience, Kamas, Level, RemainingPoints FROM Characters WHERE Id=$id;";
            read.Parameters.AddWithValue("$id", characterId);
            var row = read.ExecuteReader();
            if (!row.Read())
            {
                transaction.Rollback();
                return "personaje no encontrado";
            }
            long oldXp = row.GetInt64(0), oldKamas = row.GetInt64(1);
            int oldLevel = row.GetInt32(2), points = row.GetInt32(3);
            row.Close();

            long newXp = oldXp + xp;
            int newLevel = ExperienceTable.LevelForXp(newXp);
            int gained = Math.Max(0, Math.Min(newLevel, CharacteristicRules.MaxLevelWithStats)
                                   - Math.Min(oldLevel, CharacteristicRules.MaxLevelWithStats));
            using var write = connection.CreateCommand();
            write.Transaction = transaction;
            write.CommandText = "UPDATE Characters SET Experience=$xp, Kamas=$k, Level=$l, RemainingPoints=$p WHERE Id=$id;";
            write.Parameters.AddWithValue("$xp", newXp);
            write.Parameters.AddWithValue("$k", oldKamas + kamas);
            write.Parameters.AddWithValue("$l", newLevel);
            write.Parameters.AddWithValue("$p", points + gained * 5);
            write.Parameters.AddWithValue("$id", characterId);
            write.ExecuteNonQuery();
        }

        if (coins > 0) GiveItem(connection, transaction, characterId, JondoCoin.TemplateId, (int)coins);
        foreach (var (gid, quantity) in items) GiveItem(connection, transaction, characterId, gid, quantity);
        transaction.Commit();

        return $"{xp:N0} xp, {kamas:N0} kamas, {coins:N0} SLMV y {items.Count} objeto(s)";
    }

    private static void GiveItem(SqliteConnection connection, SqliteTransaction transaction,
                                 long characterId, int gid, int quantity)
    {
        if (gid <= 0 || quantity <= 0) return;
        using var next = connection.CreateCommand();
        next.Transaction = transaction;
        next.CommandText = "SELECT COALESCE(MAX(Uid), 0) + 1 FROM CharacterItems;";
        long uid = Convert.ToInt64(next.ExecuteScalar());

        using var write = connection.CreateCommand();
        write.Transaction = transaction;
        write.CommandText = "INSERT INTO CharacterItems (CharacterId,Uid,Gid,Quantity,Position,Effects) " +
                            "VALUES ($c,$u,$g,$q,63,$e);";
        write.Parameters.AddWithValue("$c", characterId);
        write.Parameters.AddWithValue("$u", uid);
        write.Parameters.AddWithValue("$g", gid);
        write.Parameters.AddWithValue("$q", quantity);
        write.Parameters.AddWithValue("$e", EffectsOf(connection, transaction, gid));
        write.ExecuteNonQuery();
    }

    private static string EffectsOf(SqliteConnection connection, SqliteTransaction transaction, int gid)
    {
        using var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = "SELECT Data FROM ItemTemplates WHERE Id=$id;";
        read.Parameters.AddWithValue("$id", gid);
        if (read.ExecuteScalar() is not string json) return "[]";
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("possibleEffects", out var effects)
            || !effects.TryGetProperty("Array", out var array)) return "[]";

        var rows = new List<string>();
        foreach (var effect in array.EnumerateArray())
        {
            if (!effect.TryGetProperty("rid", out var rid)) continue;
            using var item = connection.CreateCommand();
            item.Transaction = transaction;
            item.CommandText = "SELECT EffectId,DiceNum,DiceSide,Value FROM ItemEffects WHERE Rid=$r;";
            item.Parameters.AddWithValue("$r", rid.GetString());
            using var values = item.ExecuteReader();
            if (!values.Read()) continue;
            rows.Add($"[{values.GetInt32(0)},{values.GetInt32(1)},{values.GetInt32(2)},{values.GetInt32(3)}]");
        }
        return "[" + string.Join(",", rows) + "]";
    }
}
