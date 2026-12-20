using Jondo.Unity.Launcher;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Jondo.Unity.Server.Managers
{
    /// <summary>
    /// Smithmagic: the global pool of 101 weight, and the table of what each point costs.
    /// </summary>
    /// <remarks>
    /// An item carries one bag of <see cref="WeightCap"/> of weight for its modifications — the
    /// part of every line above what the template rolls, and every exo line in full. Natural
    /// statistics weigh nothing against the bag.
    ///
    /// A rune adds its points at a 100 % success and takes nothing off the item: there are no
    /// partial successes, no failures that hurt, and no pool to pay. If the points the rune would
    /// add do not fit in the bag, or the line is at its cap, the rune is refused and NOT spent.
    ///
    /// The weight of a point is the client's own effectPowerRate (EffectsDataRoot), read from
    /// datos/effect_weights.json: vitality 0,2, a characteristic 1, power 2, wisdom 3, fixed
    /// resistance 2, % resistance 6, elemental damage 5, fixed damage 20, critical 10, summons
    /// 30, range 51, MP 90 and AP 100. That is the second column of the table and gives its
    /// third one: 505 of vitality, 101 of a characteristic, 50 of power, 33 of wisdom, 16 of %,
    /// 20 of elemental damage, 5 of fixed damage, 10 of critical, 3 summons, 1 range, 1 MP, 1 AP.
    ///
    /// Items below level 180, and lines the template does not roll, use the reduced caps:
    /// 200 vitality, 50 of a characteristic, 15 of fixed damage and 2 critical. PA and PM are
    /// mutually exclusive and there is at most one exo of PA, PM and range; range stops at six.
    ///
    /// Transcendence runes close the item to any further smithmagic. Audit is off: items already
    /// over the pool are left as they are rather than reverted to their base jet.
    /// </remarks>
    public static class Forgemagic
    {
        /// <summary>The hidden line that keeps the pool, in hundredths of weight.</summary>
        public const int PoolEffect = -1;

        /// <summary>Item type of the runes.</summary>
        public const int RuneType = 78;

        /// <summary>The signature rune: "Runa de firma".</summary>
        public const int SignatureRune = 7508;

        /// <summary>"Fabricado por: #4", the crafter's signature.</summary>
        public const int CraftedBy = 988;

        /// <summary>"Modificado por: #4", the magus' signature ('Hero-Example' in the captures).</summary>
        public const int ModifiedBy = 985;

        /// <summary>Potencia / daños generales (effect 138).</summary>
        public const int Power = 138;
        public const int ActionPoints = 111;
        public const int MovementPoints = 128;
        public const int Range = 117;
        public const int Invocations = 182;

        /// <summary>The ONE bag an item has for its modifications, in weight (overs and exos).</summary>
        public const double WeightCap = 101;

        /// <summary>Below this level the reduced caps of the table apply.</summary>
        public const int LowLevel = 180;
        public const int LowVitalityCap = 200;
        public const int LowStatCap = 50;
        public const int LowFixedDamageCap = 15;
        public const int LowCritCap = 2;

        /// <summary>Total range an item may carry, natural and exo together.</summary>
        public const int MaxRange = 6;

        // ─── The client's effect catalogue ──────────────────────────────────────────────────

        /// <summary>What smithmagic needs to know of an effect.</summary>
        public readonly struct EffectInfo
        {
            public EffectInfo(double weight, int category, bool useDice, int opposite, int bonusType)
            {
                Weight = weight; Category = category; UseDice = useDice; Opposite = opposite;
                BonusType = bonusType;
            }

            /// <summary>effectPowerRate: what a point weighs.</summary>
            public double Weight { get; }
            public int Category { get; }
            public bool UseDice { get; }
            /// <summary>The effect that takes away what this one gives, and the other way round.</summary>
            public int Opposite { get; }
            public int BonusType { get; }
            public bool IsWeaponDamage => Category == 2;

            /// <summary>A characteristic that takes away: its weight is negative (-0.5 a point of -strength).</summary>
            public bool IsMalus => BonusType < 0 || Weight < 0;
        }

        private static readonly Dictionary<int, EffectInfo> _effects = new Dictionary<int, EffectInfo>();

        public static void Initialize()
        {
            _effects.Clear();
            _templates.Clear();
            string path = Paths.EffectWeightsJson;
            if (!File.Exists(path))
            {
                Console.WriteLine($"[Forgemagic] {Path.GetFileName(path)} is missing; no rune can weigh anything.");
                return;
            }

            try
            {
                // { "125": [weight, category, useDice, oppositeId, bonusType], ... }
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                foreach (var entry in doc.RootElement.EnumerateObject())
                {
                    if (!int.TryParse(entry.Name, out int id)) continue;
                    var v = entry.Value;
                    _effects[id] = new EffectInfo(v[0].GetDouble(), v[1].GetInt32(), v[2].GetInt32() != 0,
                                                  v[3].GetInt32(), v[4].GetInt32());
                }
                Console.WriteLine($"[Forgemagic] {_effects.Count} effects, " +
                                  $"{_effects.Values.Count(e => e.Weight > 0)} with a weight.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Forgemagic] Could not read {Path.GetFileName(path)}: {ex.Message}");
            }
        }

        public static EffectInfo InfoOf(int effect) => _effects.TryGetValue(effect, out var e) ? e : default;

        /// <summary>What a point of this effect weighs.</summary>
        public static double WeightOf(int effect) => InfoOf(effect).Weight;

        /// <summary>For tests: an effect declared by hand.</summary>
        internal static void Declare(int effect, double weight, int opposite = 0, int bonusType = 1,
                                     int category = 0, bool useDice = true)
            => _effects[effect] = new EffectInfo(weight, category, useDice, opposite, bonusType);

        // ─── Item templates ─────────────────────────────────────────────────────────────────

        /// <summary>A line an item template can roll: the effect and its range.</summary>
        public readonly record struct TemplateLine(int Effect, int Min, int Max, int Value);

        /// <summary>What the template of an item says: its level, its type and its lines.</summary>
        public sealed class Template
        {
            public int Gid { get; init; }
            public int Level { get; init; }
            public int Type { get; init; }
            public IReadOnlyList<TemplateLine> Lines { get; init; } = Array.Empty<TemplateLine>();

            /// <summary>The highest a characteristic can roll, or null when the template has none.</summary>
            public int? MaxOf(int effect)
            {
                foreach (var line in Lines)
                    if (line.Effect == effect) return line.Max;
                return null;
            }
        }

        private static readonly ConcurrentDictionary<int, Template?> _templates = new ConcurrentDictionary<int, Template?>();

        /// <summary>The template of an item, read once.</summary>
        public static Template? TemplateOf(int gid) => _templates.GetOrAdd(gid, ReadTemplate);

        /// <summary>For tests: a template declared by hand.</summary>
        internal static void Declare(Template template) => _templates[template.Gid] = template;

        private static Template? ReadTemplate(int gid)
        {
            try
            {
                using var connection = new SqliteConnection(DatabaseManager.WorldConnectionString);
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT Type, Data FROM ItemTemplates WHERE Id = $gid;";
                command.Parameters.AddWithValue("$gid", gid);
                using var reader = command.ExecuteReader();
                if (!reader.Read()) return null;
                int type = reader.GetInt32(0);
                using var doc = JsonDocument.Parse(reader.GetString(1));
                int level = doc.RootElement.TryGetProperty("level", out var l) ? l.GetInt32() : 0;

                var lines = new List<TemplateLine>();
                foreach (var e in DatabaseManager.GetItemEffectsData(DatabaseManager.GetItemTemplatePossibleEffects(gid)))
                {
                    if (e.EffectId == 0) continue;
                    if (IsCompound(e.EffectId))
                    {
                        // Its numbers are no range: the 1175 of a dofus is its spell and that
                        // spell's grade, in that order. Sorted, a Crimson Dofus came out as spell
                        // 1 at a grade the size of a spell id, and the client's tooltip broke on it.
                        lines.Add(new TemplateLine(e.EffectId, e.DiceNum, e.DiceSide, e.Value));
                        continue;
                    }
                    int min = e.DiceNum != 0 ? e.DiceNum : e.Value;
                    int max = e.DiceSide != 0 ? e.DiceSide : min;
                    if (max < min) (min, max) = (max, min);
                    lines.Add(new TemplateLine(e.EffectId, min, max, e.Value));
                }
                return new Template { Gid = gid, Level = level, Type = type, Lines = lines };
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Forgemagic] Could not read the template of {gid}: {ex.Message}");
                return null;
            }
        }

        // ─── Crafting: the roll of a new item ───────────────────────────────────────────────

        /// <summary>
        /// The effects of a freshly crafted item, each ordinary characteristic rolled once in its
        /// template's range: two Plussains (8537) are two different rolls of 4 to 6 strength.
        /// Weapon damage keeps its range and a compound effect its three numbers.
        /// </summary>
        /// <param name="quality">
        /// A percent of the way each rolled characteristic comes from its roll to its best -- the top
        /// of a bonus, the bottom of a malus --: the Almanax's «calidad de los objetos fabricados».
        /// </param>
        public static List<Equipment.ItemEffect> Roll(Template template, Random dice, int quality = 0)
        {
            // A pet comes into the world at level 0, and grows (Pets).
            if (Pets.IsPet(template.Gid)) return Pets.Fresh(template.Gid);

            var effects = new List<Equipment.ItemEffect>();
            foreach (var line in template.Lines)
            {
                var info = InfoOf(line.Effect);
                if (info.IsWeaponDamage && line.Max != line.Min)
                {
                    effects.Add(new Equipment.ItemEffect(line.Effect, 0, line.Min, line.Max));
                    continue;
                }
                if (info.UseDice || info.Weight != 0)
                {
                    int rolled = line.Max > line.Min ? dice.Next(line.Min, line.Max + 1) : line.Max;
                    if (quality > 0 && line.Max > line.Min)
                    {
                        int best = info.IsMalus ? line.Min : line.Max;
                        rolled += (int)Math.Round((best - rolled) * Math.Min(quality, 100) / 100.0, MidpointRounding.AwayFromZero);
                    }
                    effects.Add(new Equipment.ItemEffect(line.Effect, rolled, 0, 0));
                    continue;
                }
                // A compound effect -- the spell of a dofus, a title -- travels with its numbers.
                effects.Add(new Equipment.ItemEffect(line.Effect, line.Value, line.Min, line.Max));
            }
            return effects;
        }

        /// <summary>
        /// The effects of an item at its perfect jet: every characteristic at its best, the top of
        /// its range for a bonus and the bottom for a malus. Weapon damage keeps its range and a
        /// compound effect its three numbers, as in <see cref="Roll"/>.
        /// </summary>
        public static List<Equipment.ItemEffect> Perfect(Template template)
        {
            var effects = new List<Equipment.ItemEffect>();
            foreach (var line in template.Lines)
            {
                var info = InfoOf(line.Effect);
                if (info.IsWeaponDamage && line.Max != line.Min)
                {
                    effects.Add(new Equipment.ItemEffect(line.Effect, 0, line.Min, line.Max));
                    continue;
                }
                if (info.UseDice || info.Weight != 0)
                {
                    effects.Add(new Equipment.ItemEffect(line.Effect, info.IsMalus ? line.Min : line.Max, 0, 0));
                    continue;
                }
                effects.Add(new Equipment.ItemEffect(line.Effect, line.Value, line.Min, line.Max));
            }
            return effects;
        }

        /// <summary>Whether two copies of this template can share a stack: nothing in it rolls.</summary>
        public static bool Stacks(Template template)
            => !Pets.IsPet(template.Gid)
               && template.Lines.All(l => l.Min == l.Max || InfoOf(l.Effect).IsWeaponDamage || IsCompound(l.Effect));

        /// <summary>
        /// An effect that carries its numbers as they are -- a dofus's spell and grade, a title, a
        /// wrapped gift --: no weapon damage, no rolled characteristic. Never rolled nor sorted.
        /// </summary>
        internal static bool IsCompound(int effect)
        {
            var info = InfoOf(effect);
            return !info.IsWeaponDamage && !info.UseDice && info.Weight == 0;
        }

        // ─── The rune ───────────────────────────────────────────────────────────────────────

        /// <summary>What a rune adds: one characteristic and how many points of it.</summary>
        public readonly record struct Rune(int Gid, int Effect, int Points)
        {
            public double Weight => Points * WeightOf(Effect);
        }

        /// <summary>The rune an item is, or null when it is no stat rune.</summary>
        public static Rune? RuneOf(int gid)
        {
            var template = TemplateOf(gid);
            if (template == null || template.Type != RuneType) return null;
            foreach (var line in template.Lines)
            {
                if (WeightOf(line.Effect) > 0 && line.Max > 0) return new Rune(gid, line.Effect, line.Max);
            }
            return null;
        }

        // ─── The rules ───────────────────────────────────────────────────────────────────────

        /// <summary>What happened to the rune.</summary>
        public enum Outcome
        {
            /// <summary>The rune entered; nothing else moved.</summary>
            Clean,
            /// <summary>Kept for the wire: the new table has no partial success.</summary>
            Partial,
            /// <summary>The rune did not enter and nothing was spent.</summary>
            Failure,
        }

        /// <summary>The hidden pool line, kept only so old items still read the same.</summary>
        public enum PoolChange { Same = 0, Up = 1, Down = 2 }

        /// <summary>The odds are now only 100 % when it fits and 0 % when it does not.</summary>
        public readonly record struct Odds(double Clean, double Partial, double Failure);

        /// <summary>The characteristic lines of an item, the ones a rune can move.</summary>
        private static bool IsStatLine(Equipment.ItemEffect e)
            => e.Effect > 0 && e.Text == null && e.DiceNum == 0 && e.DiceSide == 0 && WeightOf(e.Effect) != 0
               && !InfoOf(e.Effect).IsWeaponDamage;

        public static double WeightOfItem(IEnumerable<Equipment.ItemEffect> effects)
            => effects.Where(IsStatLine).Sum(e => e.Value * WeightOf(e.Effect));

        /// <summary>What the item would weigh with every line at its maximum.</summary>
        public static double MaxWeightOf(Template template)
            => template.Lines.Where(l => WeightOf(l.Effect) != 0 && !InfoOf(l.Effect).IsWeaponDamage)
                             .Sum(l => l.Max * WeightOf(l.Effect));

        private static bool IsApMpRange(int effect)
            => effect == ActionPoints || effect == MovementPoints || effect == Range;

        private static bool AnyPositive(IReadOnlyList<Equipment.ItemEffect> effects, int effect)
            => effects.Any(e => e.Effect == effect && IsStatLine(e) && e.Value > 0);

        /// <summary>
        /// How much of an item's weight is already spent on modifications: only what a line
        /// passes its natural maximum, and every exo line in full. Natural stats weigh nothing.
        /// </summary>
        public static double OverWeightOf(Template template, IReadOnlyList<Equipment.ItemEffect> effects)
        {
            double total = 0;
            foreach (var e in effects)
            {
                if (e.Effect == PoolEffect || !IsStatLine(e) || e.Value <= 0) continue;
                int natural = template.MaxOf(e.Effect) ?? 0;
                if (e.Value <= natural) continue;
                total += (e.Value - natural) * WeightOf(e.Effect);
            }
            return total;
        }

        /// <summary>
        /// The third column of the table: the most points this line may hold. What is not on the
        /// item naturally, or is on an item under level 180, gets the reduced cap.
        /// </summary>
        public static int CapacityOf(Template template, int effect)
        {
            double w = WeightOf(effect);
            if (w <= 0) return 0;
            int natural = template.MaxOf(effect) ?? 0;
            bool reduced = template.Level < LowLevel || natural <= 0;
            int broad = (int)Math.Floor(WeightCap / w + 1e-9);

            if (Math.Abs(w - 0.2) < 1e-9) return reduced ? LowVitalityCap : broad;   // vitalidad 505 / 200
            if (Math.Abs(w - 1.0) < 1e-9) return reduced ? LowStatCap : broad;       // fue/int/sue/agi 101 / 50
            if (Math.Abs(w - 20.0) < 1e-9) return reduced ? LowFixedDamageCap : broad; // daño fijo 5 / 15
            if (Math.Abs(w - 10.0) < 1e-9) return natural > 0 ? natural + 1 : LowCritCap; // críticos
            // Power (general damage) is the one line where the server allows a full 100 points:
            // at one unit of weight per point it still fits the single 101-point pool.
            if (effect == Power) return 100;
            if (effect == Range) return Math.Min(natural + 1, MaxRange); // +1 alcance sobre el natural
            return broad;
        }

        /// <summary>Whether this rune fits the bag and the line cap, and what it would weigh.</summary>
        private static bool Fits(Template template, IReadOnlyList<Equipment.ItemEffect> effects, Rune rune,
                                 out double used, out double add)
        {
            used = OverWeightOf(template, effects);
            add = 0;
            if (template == null || rune.Points <= 0) return false;
            if (effects.Any(e => e.Effect == NoMoreSmithmagic) || Dracorunes.IsSealed(effects)) return false; // item cerrado

            int effect = rune.Effect;
            double w = WeightOf(effect);
            if (w <= 0) return false;

            int natural = template.MaxOf(effect) ?? 0;
            int current = effects.Where(e => e.Effect == effect && IsStatLine(e)).Sum(e => (int)e.Value);
            int after = current + rune.Points;

            // PA y PM se excluyen; un solo exo mayor de PA, PM y alcance.
            if (effect == ActionPoints && (AnyPositive(effects, MovementPoints) || (current > 0 && natural <= 0))) return false;
            if (effect == MovementPoints && (AnyPositive(effects, ActionPoints) || (current > 0 && natural <= 0))) return false;
            if (effect == Range && current > 0 && natural <= 0) return false;

            if (after > CapacityOf(template, effect)) return false;
            if (effect == Range && after > MaxRange) return false;
            add = Math.Max(0, (after - Math.Max(current, natural)) * w);
            return used + add <= WeightCap + 1e-9;
        }

        /// <summary>A rune enters at 100 % when it fits; otherwise it is refused at 0 %.</summary>
        public static Odds OddsOf(Template template, IReadOnlyList<Equipment.ItemEffect> effects, Rune rune)
            => Fits(template, effects, rune, out _, out _)
               ? new Odds(1, 0, 0) : new Odds(0, 0, 1);

        /// <summary>
        /// Kept only so the old tests still compile: there is no separate "base" roll any more,
        /// the odds come from <see cref="OddsOf"/>. The tests that used it are skipped.
        /// </summary>
        public static Odds Base(Template template, IReadOnlyList<Equipment.ItemEffect> effects)
            => OddsOf(template, effects, new Rune(0, 0, 0));

        /// <summary>What a rune did.</summary>
        public sealed class Result
        {
            public Outcome Outcome { get; init; }
            public PoolChange PoolChange { get; init; }
            /// <summary>The hidden pool line afterwards: the new rules never move it.</summary>
            public double Pool { get; init; }
            public List<Equipment.ItemEffect> Effects { get; init; } = new List<Equipment.ItemEffect>();
            public Odds Odds { get; init; }
            /// <summary>Always empty now: a rune never takes anything off the item.</summary>
            public Dictionary<int, int> Lost { get; init; } = new Dictionary<int, int>();
            public bool Succeeded => Outcome != Outcome.Failure;
        }

        /// <summary>The pool an item carries, in weight, as its hidden line (hundredths).</summary>
        public static double PoolOf(IEnumerable<Equipment.ItemEffect> effects)
            => effects.Where(e => e.Effect == PoolEffect).Sum(e => e.Value) / 100.0;

        /// <summary>The points go in, eating the opposite malus first. With a template the line cap bites.</summary>
        private static void Add(Dictionary<int, int> lines, List<int> order, Rune rune, Template? template)
        {
            int points = rune.Points;
            int opposite = InfoOf(rune.Effect).Opposite;
            if (opposite != 0 && InfoOf(opposite).IsMalus && lines.TryGetValue(opposite, out int malus) && malus > 0)
            {
                int eaten = Math.Min(malus, points);
                lines[opposite] = malus - eaten;
                points -= eaten;
            }
            if (points <= 0) return;
            if (!lines.ContainsKey(rune.Effect)) order.Add(rune.Effect);
            int had = lines.TryGetValue(rune.Effect, out int antes) ? antes : 0;
            int nuevo = had + points;
            if (template != null) nuevo = Math.Min(nuevo, CapacityOf(template, rune.Effect));
            lines[rune.Effect] = nuevo;
        }

        private static Result Refused(IReadOnlyList<Equipment.ItemEffect> effects, Odds odds)
            => new Result
            {
                Outcome = Outcome.Failure, PoolChange = PoolChange.Same,
                Pool = PoolOf(effects), Effects = effects.ToList(), Odds = odds,
            };

        private static Result Done(Template template, IReadOnlyList<Equipment.ItemEffect> effects,
                                   Rune rune, int points)
        {
            var lines = new Dictionary<int, int>();
            var order = new List<int>();
            var others = new List<Equipment.ItemEffect>();
            foreach (var e in effects)
            {
                if (e.Effect == PoolEffect) continue;
                if (!IsStatLine(e)) { others.Add(e); continue; }
                if (!lines.ContainsKey(e.Effect)) order.Add(e.Effect);
                lines[e.Effect] = lines.TryGetValue(e.Effect, out int had) ? had + (int)e.Value : (int)e.Value;
            }
            Add(lines, order, new Rune(rune.Gid, rune.Effect, points), template);

            var result = new List<Equipment.ItemEffect>(others);
            foreach (int effect in order)
                if (lines[effect] != 0) result.Add(new Equipment.ItemEffect(effect, lines[effect], 0, 0));
            result.AddRange(effects.Where(e => e.Effect == PoolEffect));
            return new Result
            {
                Outcome = Outcome.Clean, PoolChange = PoolChange.Same, Pool = PoolOf(effects),
                Effects = result, Odds = new Odds(1, 0, 0),
            };
        }

        /// <summary>
        /// Put a rune on an item. When it fits there is no roll: it enters at 100 % and nothing is
        /// lost. When it does not, the rune is refused and is not consumed (WorkshopHandler spends
        /// it only when the outcome succeeds).
        /// </summary>
        public static Result Apply(Template template, IReadOnlyList<Equipment.ItemEffect> effects,
                                   Rune rune, Random dice)
        {
            if (!Fits(template, effects, rune, out _, out _))
                return Refused(effects, new Odds(0, 0, 1));
            return Done(template, effects, rune, rune.Points);
        }

        /// <summary>
        /// For the forgegod path: the administrator's rune enters whatever the table says. A
        /// failure still leaves the item untouched.
        /// </summary>
        public static Result Resolve(Template template, IReadOnlyList<Equipment.ItemEffect> effects,
                                     Rune rune, Outcome outcome, Odds odds, Random dice, double castigo = 0)
            => outcome == Outcome.Failure
               ? Refused(effects, odds)
               : Done(template, effects, rune, rune.Points);

        // ─── Transcendence ──────────────────────────────────────────────────────────────────

        /// <summary>Item type of the transcendence runes, the Infinite Dreams' "Runa Ta/Buta/Suta".</summary>
        public const int TranscendenceType = 211;

        /// <summary>"Ninguna forjamagia futura": what a transcendence leaves on the item.</summary>
        public const int NoMoreSmithmagic = 2825;

        /// <summary>The transcendence's density: what the line may already weigh is 101 minus this.</summary>
        public const int TranscendenceDensity = 2826;

        /// <summary>"#1% de probabilidades de éxito": 100 on all 81 of them.</summary>
        public const int SuccessChance = 2827;

        /// <summary>A transcendence rune: the characteristic, its points, its density and its chance.</summary>
        public readonly record struct Transcendence(int Gid, int Effect, int Points, int Density, int Chance);

        /// <summary>The transcendence rune an item is, or null.</summary>
        /// <remarks>
        /// Its template says it all: the characteristic (+10 strength for a Ta Fu), 2827 "100% de
        /// probabilidades de éxito", 2825 "Ninguna forjamagia futura", and 2826, which has no text
        /// and is 40 for a Ta, 60 for a Buta, 80 for a Suta. That last one is the density rule the
        /// community's table follows to the unit: the line the rune goes onto may already weigh
        /// 101 minus it -- 61, 41 and 21 strength; 8, 5 and 3 AP reduction; 12, 8 and 4 elemental
        /// damage; 6 and 2 critical.
        /// </remarks>
        public static Transcendence? TranscendenceOf(int gid)
        {
            var template = TemplateOf(gid);
            if (template == null || template.Type != TranscendenceType) return null;
            int density = 0, chance = 100, effect = 0, points = 0;
            foreach (var line in template.Lines)
            {
                if (line.Effect == TranscendenceDensity) density = line.Max;
                else if (line.Effect == SuccessChance) chance = line.Max;
                else if (line.Effect != NoMoreSmithmagic && WeightOf(line.Effect) > 0 && line.Max > 0)
                {
                    effect = line.Effect;
                    points = line.Max;
                }
            }
            // The four hard exos stay hard: there are no transcendence runes for AP, MP,
            // range or invocations, whatever the rune's template would otherwise say.
            if (ForbiddenTranscendence(effect) || ForbiddenTranscendence(InfoOf(effect).Opposite)) return null;
            return effect == 0 ? null : new Transcendence(gid, effect, points, density, chance);
        }

        /// <summary>AP, MP, range and invocations have no transcendence runes at all.</summary>
        private static bool ForbiddenTranscendence(int effect)
            => effect is ActionPoints or MovementPoints or Range or Invocations;

        /// <summary>
        /// Why a transcendence cannot go onto this item, or null when it can: never twice, never on
        /// an item over its maximum or with an exo, and never onto a line that already weighs more
        /// than 101 minus the rune's density.
        /// </summary>
        public static string? TranscendenceRefusal(Template template, IReadOnlyList<Equipment.ItemEffect> effects, Transcendence rune)
        {
            if (effects.Any(e => e.Effect == NoMoreSmithmagic)) return "the item takes no smithmagic any more";
            foreach (var e in effects)
            {
                // The hunting weapon characteristic is the one exception: an item carrying it may
                // still be sealed, as the client's own help says ("salvo arma de caza").
                if (e.Effect == PlayerCriteria.HuntingWeaponEffect) continue;
                if (!IsStatLine(e) || InfoOf(e.Effect).IsMalus || e.Value <= 0) continue;
                // Power may legally reach 100 in this server's smithmagic, so that is its natural
                // ceiling for the over-check even though the client's template only rolls 50.
                int? max = e.Effect == Power ? 100 : template.MaxOf(e.Effect);
                if (max == null || max <= 0) return $"exo {e.Effect}";
                if (e.Value > max) return $"over {e.Effect} ({e.Value} over {max})";
            }
            double already = effects.Where(e => e.Effect == rune.Effect && IsStatLine(e)).Sum(e => e.Value) * WeightOf(rune.Effect);
            if (already > WeightCap - rune.Density + 1e-9)
                return $"the line weighs {already:0.##}, more than {WeightCap - rune.Density}";
            return null;
        }

        /// <summary>A transcendence that goes on: its points, and the item closed to smithmagic.</summary>
        public static Result Transcend(IReadOnlyList<Equipment.ItemEffect> effects, Transcendence rune)
        {
            var lines = new Dictionary<int, int>();
            var order = new List<int>();
            var others = new List<Equipment.ItemEffect>();
            foreach (var e in effects)
            {
                if (e.Effect == PoolEffect || !IsStatLine(e)) { others.Add(e); continue; }
                if (!lines.ContainsKey(e.Effect)) order.Add(e.Effect);
                lines[e.Effect] = lines.TryGetValue(e.Effect, out int had) ? had + (int)e.Value : (int)e.Value;
            }
            Add(lines, order, new Rune(rune.Gid, rune.Effect, rune.Points), template: null);

            var result = new List<Equipment.ItemEffect>(others.Where(o => o.Effect != PoolEffect));
            foreach (int effect in order)
                if (lines[effect] != 0) result.Add(new Equipment.ItemEffect(effect, lines[effect], 0, 0));
            result.Add(new Equipment.ItemEffect(NoMoreSmithmagic, 0, 0, 0));
            result.AddRange(others.Where(o => o.Effect == PoolEffect));
            return new Result
            {
                Outcome = Outcome.Clean, PoolChange = PoolChange.Same, Pool = PoolOf(effects),
                Effects = result, Odds = new Odds(1, 0, 0),
            };
        }

        /// <summary>The effects of an item with a signature in place of whatever it had.</summary>
        public static List<Equipment.ItemEffect> Signed(IEnumerable<Equipment.ItemEffect> effects, int signature, string name)
        {
            var result = effects.Where(e => e.Effect != signature).ToList();
            result.Add(new Equipment.ItemEffect(signature, 0, 0, 0, name));
            return result;
        }

        /// <summary>The effects the way the database keeps them: [[effect, value, diceNum, diceSide(, text)], ...].</summary>
        public static string Serialize(IEnumerable<Equipment.ItemEffect> effects)
        {
            var parts = new List<string>();
            foreach (var e in effects)
            {
                string numbers = $"{e.Effect},{e.Value},{e.DiceNum},{e.DiceSide}";
                parts.Add(e.Text == null ? $"[{numbers}]" : $"[{numbers},{JsonSerializer.Serialize(e.Text)}]");
            }
            return "[" + string.Join(",", parts) + "]";
        }
    }
}
