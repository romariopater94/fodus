using System.Collections.Generic;

namespace Jondo.Unity.Server.Managers;

/// <summary>
/// The Dofus the dragon champion sells for SLMV. They are the client's own Dofus templates
/// (type 23 and the alchemical one, 126), so their names, icons and effects already exist in
/// any 3.6 client. The price depends on the level the template asks for:
/// under 100 -> 1,000; 100 to 149 -> 3,000; 150 and up -> 9,000.
/// </summary>
public static class DofusSlvm
{
    private static readonly HashSet<int> Ids = new()
    {
        694, 737, 739, 972, 6980, 7043, 7112, 7114, 7115, 7754, 8072, 8698, 16061,
        18043, 18306, 19398, 19629, 20286, 20833, 20987, 21186, 26066, 29134, 29135,
        29136, 34577,
    };

    public const long Under100 = 1000;
    public const long From100 = 3000;
    public const long From150 = 9000;

    public static bool IsDofus(int gid) => Ids.Contains(gid);

    public static long PriceOf(int gid)
    {
        int level = DatabaseManager.ItemLevelRequirement(gid);
        return level >= 150 ? From150 : level >= 100 ? From100 : Under100;
    }
}
