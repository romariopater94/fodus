using Jondo.Unity.Launcher;
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Jondo.Unity.Server.Managers;

/// <summary>
/// Changing a character's breed from the launcher's shop. The SLMV of the whole account pays
/// for it, in the same transaction that writes the character, so a failure costs nothing.
/// The helpers here are shared with <see cref="LauncherShop"/>.
/// </summary>
public static class BreedChange
{
    public const string NotYours = "no-es-tuyo";
    public const string AccountOnline = "conectado";
    public const string BadBreed = "raza";
    public const string SameBreed = "misma-raza";
    public const string NotEnoughCoins = "sin-monedas";
    public const string Failed = "fallo";

    /// <summary>One lock for every purchase in the shop, breed changes included.</summary>
    internal static readonly object Gate = new();

    public static int Price => ServerSettings.Current.BreedChangePrice;

    /// <summary>Every breed the client can actually wear: both sexes need a creation head.</summary>
    public static IReadOnlyList<int> Playable()
        => Enumerable.Range(1, 40)
            .Where(b => HeadTable.DefaultHeadId(b, 0) > 0 && HeadTable.DefaultHeadId(b, 1) > 0)
            .ToList();

    /// <summary>The SLMV held by every character of the account.</summary>
    public static long AccountCoins(long cuenta)
    {
        using var connection = new SqliteConnection(DatabaseManager.WorldConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT COALESCE(SUM(i.Quantity), 0)
              FROM CharacterItems i JOIN Characters c ON c.Id = i.CharacterId
             WHERE c.AccountId = $a AND i.Gid = $g;";
        command.Parameters.AddWithValue("$a", cuenta);
        command.Parameters.AddWithValue("$g", JondoCoin.TemplateId);
        return command.ExecuteScalar() is long n ? n : 0;
    }

    /// <summary>Whether someone of this account is in the game right now.</summary>
    public static bool AccountInGame(long cuenta)
    {
        if (Network.SessionRegistry.HasConnected(cuenta)) return true;
        foreach (var c in DatabaseManager.GetCharactersByAccountId(cuenta))
            if (Network.SessionRegistry.IsOnline(c.Id)) return true;
        return false;
    }

    internal static SqliteConnection Open()
    {
        var connection = new SqliteConnection(DatabaseManager.WorldConnectionString);
        connection.Open();
        return connection;
    }

    internal static bool TableExists(SqliteConnection connection, SqliteTransaction? tx, string table)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$t LIMIT 1;";
        command.Parameters.AddWithValue("$t", table);
        return command.ExecuteScalar() != null;
    }

    /// <summary>
    /// Take <paramref name="precio"/> SLMV from the account: the character's own stacks first,
    /// then the smallest of the others. Nothing is touched when the account is short.
    /// </summary>
    internal static bool Spend(SqliteConnection connection, SqliteTransaction tx, long cuenta,
                               long personaje, long precio)
    {
        if (precio <= 0) return true;
        if (AccountCoins(connection, cuenta) < precio) return false;

        var stacks = new List<(long Uid, long Owner, int Quantity)>();
        using (var read = connection.CreateCommand())
        {
            read.Transaction = tx;
            read.CommandText = @"
                SELECT i.Uid, i.CharacterId, i.Quantity
                  FROM CharacterItems i JOIN Characters c ON c.Id = i.CharacterId
                 WHERE c.AccountId = $a AND i.Gid = $g
                 ORDER BY CASE WHEN i.CharacterId = $p THEN 0 ELSE 1 END, i.Quantity ASC;";
            read.Parameters.AddWithValue("$a", cuenta);
            read.Parameters.AddWithValue("$g", JondoCoin.TemplateId);
            read.Parameters.AddWithValue("$p", personaje);
            using var reader = read.ExecuteReader();
            while (reader.Read())
                stacks.Add((reader.GetInt64(0), reader.GetInt64(1), reader.GetInt32(2)));
        }

        long left = precio;
        foreach (var (uid, _, quantity) in stacks)
        {
            if (left <= 0) break;
            int take = (int)Math.Min(quantity, left);
            using var write = connection.CreateCommand();
            write.Transaction = tx;
            if (take >= quantity)
            {
                write.CommandText = "DELETE FROM CharacterItems WHERE Uid=$u;";
                write.Parameters.AddWithValue("$u", uid);
            }
            else
            {
                write.CommandText = "UPDATE CharacterItems SET Quantity=Quantity-$q WHERE Uid=$u;";
                write.Parameters.AddWithValue("$u", uid);
                write.Parameters.AddWithValue("$q", take);
            }
            write.ExecuteNonQuery();
            left -= take;
        }
        return left == 0;
    }

    private static long AccountCoins(SqliteConnection connection, long cuenta)
    {
        using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT COALESCE(SUM(i.Quantity), 0)
              FROM CharacterItems i JOIN Characters c ON c.Id = i.CharacterId
             WHERE c.AccountId = $a AND i.Gid = $g;";
        command.Parameters.AddWithValue("$a", cuenta);
        command.Parameters.AddWithValue("$g", JondoCoin.TemplateId);
        return command.ExecuteScalar() is long n ? n : 0;
    }

    /// <summary>"" when the change was made, otherwise a reason code for the launcher.</summary>
    public static string Change(long cuenta, long personaje, int raza)
    {
        lock (Gate)
        {
            if (!Playable().Contains(raza)) return BadBreed;
            if (AccountInGame(cuenta)) return AccountOnline;

            using var connection = Open();
            using var tx = connection.BeginTransaction();
            var character = DatabaseManager.GetCharacterById(connection, personaje);
            if (character == null || character.AccountId != cuenta) return NotYours;
            if (character.Breed == raza) return SameBreed;
            if (!Spend(connection, tx, cuenta, personaje, Price)) return NotEnoughCoins;

            using (var update = connection.CreateCommand())
            {
                update.Transaction = tx;
                update.CommandText = @"
                    UPDATE Characters SET Breed=$b, HeadId=$h,
                        Vitality=0, Wisdom=0, Strength=0, Intelligence=0, Chance=0, Agility=0,
                        RemainingPoints=$p, Color1=NULL, Color2=NULL, Color3=NULL,
                        Color4=NULL, Color5=NULL, Color6=NULL
                     WHERE Id=$c;";
                update.Parameters.AddWithValue("$b", raza);
                update.Parameters.AddWithValue("$h", HeadTable.DefaultHeadId(raza, character.Sex));
                update.Parameters.AddWithValue("$p",
                    CharacteristicRules.TotalCapitalForLevel(character.Level));
                update.Parameters.AddWithValue("$c", personaje);
                update.ExecuteNonQuery();
            }

            foreach (string table in new[]
                     { "CharacterSpellBar", "CharacterSpellBarLevel", "CharacterSpellChoices", "CharacterPresets" })
            {
                if (!TableExists(connection, tx, table)) continue;
                using var clear = connection.CreateCommand();
                clear.Transaction = tx;
                clear.CommandText = $"DELETE FROM {table} WHERE CharacterId=$c;";
                clear.Parameters.AddWithValue("$c", personaje);
                clear.ExecuteNonQuery();
            }

            tx.Commit();
        }

        Wardrobe.SaveBody(personaje, Wardrobe.None);
        return "";
    }
}
