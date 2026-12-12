using System.Collections.Generic;
using System.Linq;
using Jondo.Unity.Server.Managers;
using Jondo.Unity.Server.Network;

namespace Jondo.Unity.Server.Handlers
{
    /// <summary>
    /// The list the dungeon window opens with: every dungeon's entrance, ordered by level.
    ///
    /// Both the <c>.dung</c> command and the dungeon window use it, and it offers exactly the
    /// catalogue the client's own dungeon list is drawn from.
    /// </summary>
    public static class DungeonTeleporter
    {
        public static List<ConnectionProtocol.ZaapDestination> Destinations()
        {
            var destinations = new List<ConnectionProtocol.ZaapDestination>();

            foreach (var dungeon in DungeonManager.All.Values.OrderBy(d => d.OptimalLevel).ThenBy(d => d.Name))
            {
                long entranceMap = dungeon.EntranceMapId != 0 ? dungeon.EntranceMapId : dungeon.FirstRoom;
                if (entranceMap == 0) continue;

                var mapInfo = MapManager.GetMapInfo(entranceMap);
                int subAreaId = mapInfo?.SubAreaId ?? 0;
                int level = dungeon.OptimalLevel != 0
                    ? dungeon.OptimalLevel
                    : (dungeon.MinLevel != 0 ? dungeon.MinLevel : 1);

                destinations.Add(new ConnectionProtocol.ZaapDestination(
                    entranceMap, subAreaId, level, 0, 0));
            }

            return destinations;
        }
    }
}
