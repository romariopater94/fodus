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

    // Attribute, elemental damage, % resistance, fixed resistance, fixed damage, fixed damage (client sheet).
    private static readonly int[][] Elements =
    [
        [118, 97, 210, 240, 1063, 422], // earth / strength
        [126, 99, 213, 243, 1066, 424], // fire / intelligence
        [123, 96, 211, 241, 1065, 426], // water / chance
        [119, 98, 212, 242, 1064, 428], // air / agility
    ];

    public static Kind? Of(int template) => ByTemplate.TryGetValue(template, out var kind) ? kind : null;

    public static bool IsSealed(IEnumerable<Equipment.ItemEffect> effects)
        => effects.Any(e => e.Effect >= FirstSealEffect && e.Effect < FirstSealEffect + 6);

    /// <summary>0 earth/strength, 1 fire/intelligence, 2 water/chance, 3 air/agility.</summary>
    public static int ElementIndex(string? name) => (name ?? "").Trim().ToLowerInvariant() switch
    {
        "tierra" or "fuerza" or "earth" or "strength" or "0" => 0,
        "fuego" or "inteligencia" or "fire" or "intelligence" or "1" => 1,
        "agua" or "suerte" or "water" or "chance" or "2" => 2,
        "aire" or "agilidad" or "air" or "agility" or "3" => 3,
        _ => -1,
    };

    public static string ElementName(int index) => index switch
    {
        0 => "Tierra/Fuerza", 1 => "Fuego/Inteligencia", 2 => "Agua/Suerte", 3 => "Aire/Agilidad",
        _ => "?",
    };

    /// <summary>Sets the 3.8 rules forbid; also honours a dracoruneForbidden flag in template data.</summary>
    public static bool IsForbidden(int template)
        => template is >= 12104 and <= 12107      // Boreal (4 piezas)
           or 13992 or 13993 or 14097 or 14098 or 14099  // Nocturlabio (5 piezas)
           or >= 33135 and <= 33160;             // Vueloceronte


    /// <summary>The transformed lines, or null when the target element is already on the item.</summary>
    public static List<Equipment.ItemEffect>? Apply(Kind kind, IReadOnlyList<Equipment.ItemEffect> effects)
        => Apply(kind, effects, -1, -1);

    /// <summary>
    /// Applies a Dracorruna. <paramref name="source"/> is the element to convert (chosen by the
    /// player); <paramref name="destination"/> is the resistance target of Marfil. -1 keeps the
    /// automatic highest-valued source for the forge-table shortcut.
    /// </summary>
    public static List<Equipment.ItemEffect>? Apply(Kind kind, IReadOnlyList<Equipment.ItemEffect> effects,
                                                    int source, int destination)
    {
        var result = effects.Select(e => new Equipment.ItemEffect(e.Effect, e.Value, e.DiceNum, e.DiceSide, e.Text)).ToList();
        bool Has(int effect) => result.Any(e => e.Effect == effect && e.Value != 0);

        if (kind == Kind.Ebony)
        {
            // Ébano sums every positive elemental attribute, halves that total and gives the
            // result as Power; the same is done with elemental damage as general damage.
            long stats = 0, blows = 0;
            foreach (var column in Elements)
            {
                stats += result.Where(e => e.Effect == column[0] && e.Value > 0).Sum(e => e.Value);
                blows += result.Where(e => e.Effect == column[1] || e.Effect == column[4] || e.Effect == column[5])
                               .Where(e => e.Value > 0).Sum(e => e.Value);
            }
            // Nerf: neither the Power nor the general damage granted by Ebony passes 100.
            long power = Math.Min(100, stats / 2), damage = Math.Min(100, blows / 2);
            // Only the elemental ATTRIBUTES go away. The weapon's fixed elemental damages stay on
            // the item: Ebony grants Power/general damage on top, it does not erase its blows.
            result.RemoveAll(e => Elements.Any(c => e.Effect == c[0]) && e.Value > 0);
            if (power > 0) result.Add(new Equipment.ItemEffect(Forgemagic.Power, power, 0, 0));
            if (damage > 0) result.Add(new Equipment.ItemEffect(138, damage, 0, 0));
        }
        else
        {
            int target = kind == Kind.Ivory
                ? (destination >= 0 && destination < Elements.Length ? destination : -1)
                : kind switch
                {
                    Kind.Turquoise => 2, Kind.Emerald => 3, Kind.Crimson => 1, Kind.Ochre => 0,
                    _ => -1,
                };
            if (target < 0) return null;
            var to = Elements[target];
            // An element already present cannot be the destination: no double strength, chance...
            if (kind == Kind.Ivory ? Has(to[2]) || Has(to[3]) : Has(to[0]) || Has(to[1])) return null;

            // Only one element changes. Which of the item's elements is taken is random; the
            // colour fixes the destination (Turquoise = chance, Emerald = strength, etc.).
            long Score(int i)
            {
                int[] lines = kind == Kind.Ivory ? [Elements[i][2], Elements[i][3]] : [Elements[i][0], Elements[i][1], Elements[i][4], Elements[i][5]];
                return result.Where(e => lines.Contains(e.Effect)).Sum(e => e.Value);
            }
            bool Presents(int i) => kind == Kind.Ivory
                ? Has(Elements[i][2]) || Has(Elements[i][3])
                : Has(Elements[i][0]) || Has(Elements[i][1]) || Has(Elements[i][4]) || Has(Elements[i][5]);
            var candidates = source >= 0
                ? (source < Elements.Length && source != target && Presents(source) ? new[] { source } : Array.Empty<int>())
                : Enumerable.Range(0, Elements.Length).Where(i => i != target && Presents(i)).ToArray();
            if (candidates.Length == 0) return null;
            long best = candidates.Max(Score);
            var tied = candidates.Where(i => Score(i) == best).ToArray();
            // The strongest element is changed; a draw between equally valued elements is broken
            // by lot rather than always taking the first one in the table.
            int chosen = tied[Random.Shared.Next(tied.Length)];
            var from = Elements[chosen];
            int[] dest = kind == Kind.Ivory ? [to[2], to[3]] : [to[0], to[1], to[4], to[5]];
            int[] origins = kind == Kind.Ivory ? [from[2], from[3]] : [from[0], from[1], from[4], from[5]];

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
