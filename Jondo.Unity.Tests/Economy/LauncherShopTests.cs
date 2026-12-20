using Jondo.Unity.Server.Managers;
using Xunit;

namespace Jondo.Unity.Tests.Economy
{
    /// <summary>
    /// The reason codes the launcher already knows, and the cheap guards that run before
    /// any database work. The money paths themselves are checked against a copy of world.db
    /// by the deployment script, because they need a real account with several characters.
    /// </summary>
    public class LauncherShopTests
    {
        [Fact]
        public void The_reason_codes_are_the_launcher_ones()
        {
            Assert.Equal("no-es-tuyo", BreedChange.NotYours);
            Assert.Equal("conectado", BreedChange.AccountOnline);
            Assert.Equal("raza", BreedChange.BadBreed);
            Assert.Equal("misma-raza", BreedChange.SameBreed);
            Assert.Equal("sin-monedas", BreedChange.NotEnoughCoins);
            Assert.Equal("fallo", BreedChange.Failed);
            Assert.Equal("articulo", LauncherShop.BadArticle);
            Assert.Equal("nombre", LauncherShop.BadName);
            Assert.Equal("nombre-ocupado", LauncherShop.NameTaken);
            Assert.Equal("colores", LauncherShop.BadColors);
            Assert.Equal("pendiente", LauncherShop.Pending);
        }

        [Fact]
        public void An_unknown_breed_is_refused_before_touching_the_database()
            => Assert.Equal(BreedChange.BadBreed, BreedChange.Change(0, 0, 999));

        [Fact]
        public void Bad_colours_are_refused_before_touching_the_database()
        {
            Assert.Equal(LauncherShop.BadColors, LauncherShop.Recolor(0, 0, new long[5]));
            Assert.Equal(LauncherShop.BadColors, LauncherShop.Recolor(0, 0, new long[] { 1, 2, 3, 4, 5, 0x1000000 }));
            Assert.Equal(LauncherShop.BadColors, LauncherShop.Recolor(0, 0, null!));
        }

        [Fact]
        public void The_playable_breeds_are_the_ones_with_heads()
        {
            var breeds = BreedChange.Playable();
            Assert.Contains(1, breeds);
            Assert.Contains(8, breeds);
            Assert.Contains(20, breeds);
            Assert.DoesNotContain(0, breeds);
            Assert.DoesNotContain(999, breeds);
        }
    }
}
