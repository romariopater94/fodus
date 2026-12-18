using Jondo.Unity.World.Fights;

namespace Jondo.Unity.Server.Managers;

/// <summary>
/// The Dofus 3.8 Dracorunes: one guaranteed transformation per item, then the item is sealed to
/// any further smithmagic. The client is 3.6 and has no slot for them, so the runes are ordinary
/// rune templates on the table; JondoFix gives them their names.
/// </summary>
public static class Dracorunes
{
    public enum Kind { Turquoise, Emerald, Crimson, Ochre, Ivory, Ebony }

    public const int FirstTemplate = 30695;
    public const int FirstSealEffect = 9900;

    private static readonly Dictionary<int, Kind> ByTemplate = new()
    {
        [30695] = Kind.Turquoise, [30696] = Kind.Emerald, [30697] = Kind.Crimson,
        [30698] = Kind.Ochre, [30699] = Kind.Ivory, [30700] = Kind.Ebony,
    };

    // Attribute, matching elemental damage, % resistance, fixed resistance, FIXED elemental damage.
    private static readonly int[][] Elements =
    [
        [118, 97, 210, 240, 1063], // earth / strength
        [126, 99, 213, 243, 1066], // fire / intelligence
        [123, 96, 211, 241, 1065], // water / chance
        [119, 98, 212, 242, 1064], // air / agility
    ];

    public static Kind? Of(int template) => ByTemplate.TryGetValue(template, out var kind) ? kind : null;

    public static bool IsSealed(IEnumerable<Equipment.ItemEffect> effects)
        => effects.Any(e => e.Effect >= FirstSealEffect && e.Effect < FirstSealEffect + 6);

    /// <summary>The transformed lines, or null when the target element is already on the item.</summary>
    public static List<Equipment.ItemEffect>? Apply(Kind kind, IReadOnlyList<Equipment.ItemEffect> effects)
    {
        var result = effects.Select(e => new Equipment.ItemEffect(e.Effect, e.Value, e.DiceNum, e.DiceSide, e.Text)).ToList();
        bool Has(int effect) => result.Any(e => e.Effect == effect && e.Value != 0);

        if (kind == Kind.Ebony)
        {
            int power = 0, damage = 0;
            foreach (var column in Elements)
            {
                int stat = result.Where(e => e.Effect == column[0] && e.Value > 0).Select(e => (int)e.Value).DefaultIfEmpty(0).Max();
                int blow = result.Where(e => e.Effect == column[1] || e.Effect == column[4]).Where(e => e.Value > 0).Select(e => (int)e.Value).DefaultIfEmpty(0).Max();
                power = Math.Max(power, stat);
                damage = Math.Max(damage, blow);
            }
            result.RemoveAll(e => Elements.Any(c => (e.Effect == c[0] || e.Effect == c[1] || e.Effect == c[4]) && e.Value > 0));
            if (power > 0) result.Add(new Equipment.ItemEffect(Forgemagic.Power, power * 7 / 10, 0, 0));
            if (damage > 0) result.Add(new Equipment.ItemEffect(138, damage * 7 / 10, 0, 0));
        }
        else
        {
            int target = kind switch
            {
                Kind.Turquoise => 2, Kind.Emerald => 0, Kind.Crimson => 1, Kind.Ochre => 3,
                Kind.Ivory => 2, _ => -1,
            };
            if (target < 0) return null;
            var to = Elements[target];
            // An element already present cannot be the destination: no double strength, chance...
            if (kind == Kind.Ivory ? Has(to[2]) || Has(to[3]) : Has(to[0]) || Has(to[1])) return null;

            // Only one element changes. Which of the item's elements is taken is random; the
            // colour fixes the destination (Turquoise = chance, Emerald = strength, etc.).
            long Score(int i)
            {
                int[] lines = kind == Kind.Ivory ? [Elements[i][2], Elements[i][3]] : [Elements[i][0], Elements[i][1], Elements[i][4]];
                return result.Where(e => lines.Contains(e.Effect)).Sum(e => e.Value);
            }
            var candidates = Enumerable.Range(0, Elements.Length).Where(i => i != target &&
                (kind == Kind.Ivory
                    ? Has(Elements[i][2]) || Has(Elements[i][3])
                    : Has(Elements[i][0]) || Has(Elements[i][1]) || Has(Elements[i][4]))).ToArray();
            if (candidates.Length == 0) return null;
            long best = candidates.Max(Score);
            var tied = candidates.Where(i => Score(i) == best).ToArray();
            // The strongest element is changed; a draw between equally valued elements is broken
            // by lot rather than always taking the first one in the table.
            int source = tied[Random.Shared.Next(tied.Length)];
            var from = Elements[source];
            int[] dest = kind == Kind.Ivory ? [to[2], to[3]] : [to[0], to[1], to[4]];
            int[] origins = kind == Kind.Ivory ? [from[2], from[3]] : [from[0], from[1], from[4]];

            for (int i = 0; i < result.Count; i++)
            {
                var e = result[i];
                int slot = Array.IndexOf(origins, e.Effect);
                if (slot < 0) continue;
                result[i] = new Equipment.ItemEffect(dest[slot], e.Value, e.DiceNum, e.DiceSide, e.Text);
            }
        }

        result.Add(new Equipment.ItemEffect(FirstSealEffect + (int)kind, 0, 0, 0));
        return result;
    }
}
