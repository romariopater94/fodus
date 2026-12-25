using System.Linq;
using Jondo.Unity.Server.Managers;
using Jondo.Unity.World.Fights;
using Xunit;

namespace Jondo.Unity.Tests.Combat
{
    /// <summary>
    /// Merkator's Torpedeo Reo (4010) carries "-50% PdV" (1048). It must take half of what the
    /// target still has, not half of his maximum: against 1121/4520 it takes 560 and leaves 561,
    /// instead of 2260 and a one-turn death right after a 1892 + 645 combo.
    /// </summary>
    public class MerkatorTorpedeoTests
    {
        private const int TorpedeoReo = 4010;

        [Fact]
        public void The_half_life_loss_is_on_what_is_left()
        {
            var row = SpellEffects.De(TorpedeoReo, 1).FirstOrDefault(e => e.EffectId == 1048);
            if (row == null) return;   // no spell data in this environment

            var fight = new FightInstance(1, 1);
            var player = new Fighter { Id = 10, TeamId = 0, CellId = 300, MaxHP = 4520, CurrentHP = 1121,
                                       Level = 380, MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6 };
            var boss = new Fighter { Id = -1, TeamId = 1, CellId = 397, MaxHP = 18520, CurrentHP = 18520,
                                     Level = 200, IsMonster = true, MaxAP = 20, CurrentAP = 20 };
            fight.AddPlayer(player); fight.AddMonster(boss);

            var outcomes = EffectEngine.Resolver(fight, boss, TorpedeoReo, 1, player,
                                                 EffectEngine.AlLanzar, fight.RoundNumber,
                                                 celdaApuntada: player.CellId,
                                                 efectosSorteados: new[] { row });
            Assert.Equal(560, outcomes.Sum(o => o.VidaQueSeVa));
        }
    }
}
