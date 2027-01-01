// SPDX-License-Identifier: MIT
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

public sealed class RankingStats(int width, double minimumKph)
{
    internal int Width => width;
    internal double MinimumKph => minimumKph;
    public int Calibrations { get; internal set; }
    public int Ranked { get; internal set; }
    public int BelowFloor { get; internal set; }
    public int Fallbacks { get; internal set; }
    public int OutsideWidth { get; internal set; }
}

public static partial class CombatOptimizer
{
    // One delta per outfit, shared across legal casts. Deliberately keep power,
    // resistance, scoped stat multipliers and enemy modifiers at the core values.
    private sealed record Outfit(Dictionary<string, string> Gear, double[] Stats)
    {
        internal double AccuracyLevel, DamageLevel, Accuracy, Light, FlatMin, FlatMax, MaxBonus, Interval, Speed;
    }

    private sealed partial class AttackProjection
    {
        private List<Outfit> PrepareOutfits(Dictionary<string, string> core,
            List<(Dictionary<string, string> Gear, Row Row)> candidates)
        {
            if (candidates.Count == 0) return [];
            if (candidates.Count == 1) return [new(candidates[0].Gear, candidates[0].Row.Stats)];
            var style = pool.Meta.Styles[stance.StyleId];
            var outfits = new List<Outfit>(candidates.Count);
            // The core is fixed across all rows. Count its contributions once and
            // skip tiers that even the union of the remaining pieces cannot reach.
            var available = candidates.SelectMany(x => x.Row.Gear).Distinct().ToArray();
            var tiers = pool.PossibleSets.SelectMany(set =>
            {
                int equipped = core.Values.Count(set.Items.Contains);
                int possible = available.Count(pair => set.Items.Contains(pair.Value));
                return set.Tiers.Where(t => t.Item1 > equipped && t.Item1 <= equipped + possible)
                    .Select(t => (set.Items, Needed: t.Item1 - equipped, t.Mods));
            }).ToArray();
            foreach (var (gear, row) in candidates)
            {
                var outfit = new Outfit(gear, row.Stats);
                foreach (var item in row.Gear.Values) Add(pool.GetInfo(item)!.Mods);
                foreach (var tier in tiers)
                    if (row.Gear.Values.Count(tier.Items.Contains) >= tier.Needed) Add(tier.Mods);
                outfits.Add(outfit);

                void Add(ModifierSet mods)
                {
                    foreach (var m in mods.Entries)
                    {
                        if (!Possible(m) || !m.Context.Contains(ModifierSet.ComponentKey(CombatFight.Entity, "Player"))) continue;
                        switch (m.Name)
                        {
                            case "FlatLight": outfit.Light += m.Value; break;
                            case "FlatMinHit": outfit.FlatMin += m.Value; break;
                            case "FlatMaxHit": outfit.FlatMax += m.Value; break;
                            case "PercentMaxHit": outfit.MaxBonus += m.Value; break;
                            case "PercentAccuracyRating": outfit.Accuracy += m.Value; break;
                            case "FlatAttackInterval": outfit.Interval += m.Value; break;
                            case "PercentAttackInterval": outfit.Speed += m.Value; break;
                            case "FlatCombatLevel":
                                foreach (var r in style.AccuracyLevels)
                                    if (m.Context.Contains("CombatLevel=" + r.LevelId)) outfit.AccuracyLevel += m.Value * r.Ratio;
                                foreach (var r in style.MaxHitLevels)
                                    if (m.Context.Contains("CombatLevel=" + r.LevelId)) outfit.DamageLevel += m.Value * r.Ratio;
                                break;
                        }
                    }
                }
            }

            return outfits;
        }

        private void RankOutfits(Dictionary<string, string> core, List<Outfit> outfits, string?[] spells, string? ammo)
        {
            if (outfits.Count == 0) return;
            foreach (var spell in spells)
            {
                if (outfits.Count == 1)
                {
                    Measure(outfits[0].Gear, spell, ammo, null);
                    continue;
                }
                var (p, e, mods) = Prepare(core, spell, null);
                foreach (var pick in screen!.Prioritize(outfits, p, e, mods, spell))
                    Measure(pick.Gear, spell, ammo, null);
            }
        }
    }

    private sealed partial class EncounterScreen
    {
        internal IEnumerable<Outfit> Prioritize(List<Outfit> outfits, CombatantStats p, CombatantStats e,
            ModifierSet mods, string? spell)
        {
            var audit = Rank!;
            audit.Calibrations++;
            audit.Ranked += outfits.Count;
            var stance = _pool.Meta.Stances[p.Setup.StanceId];
            var style = _pool.Meta.Styles[stance.StyleId];
            double Stat(string name) => CombatModel.Stat(p, mods, name);
            double accLevel = style.AccuracyLevels.Sum(r => p.Levels.GetValueOrDefault(r.LevelId) * r.Ratio);
            double damageLevel = style.MaxHitLevels.Sum(r => p.Levels.GetValueOrDefault(r.LevelId) * r.Ratio);
            double accuracy = p.Stats.GetValueOrDefault(stance.AccuracyStat);
            double strength = p.Stats.GetValueOrDefault(style.StrengthBonusStat);
            double spellHit = p.Stats.GetValueOrDefault(style.MaxHitStat);
            double damageBonus = p.Stats.GetValueOrDefault(style.DamageBonusStat);
            double pctAcc = Stat("PercentAccuracyRating"), pctMax = Stat("PercentMaxHit");
            double flatMax = Stat("FlatMaxHit"), triangle = Stat("MaxHitCombatTriangle");
            double flatMin = Stat("FlatMinHit"), minOfMax = Stat("MinHitBasedOnMaxHit");
            double interval = p.Stats.GetValueOrDefault(style.AttackIntervalStat);
            double speed = Stat("PercentAttackInterval"), flatInterval = Stat("FlatAttackInterval");
            double factor = CombatModel.DamageFactor(p, e, mods, p.Setup.DamageTypeId);
            double flatChance = CombatModel.FlatHitChance(p, mods);
            int evasion = e.EvasionRatings.GetValueOrDefault(stance.Id, 1);
            double spawn = SpawnTime(mods);
            double budget = audit.MinimumKph > 0 ? 3600000 / audit.MinimumKph - spawn : double.PositiveInfinity;
            var eligible = new List<(Outfit Outfit, double Time)>();
            var reserves = new List<(Outfit Outfit, double Time)>();
            // A whole group can miss when the proxy is optimistic about one piece
            // and pessimistic about another. Keep near ties within a time margin.
            const double tolerance = 1.02;
            var first = outfits[0].Gear;
            var common = _attackItems.All(id => _pool.GetInfo(id)?.WeaponType is not null)
                ? Strikes(first, spell, stance.Id) : null;
            double fastest = double.PositiveInfinity;
            foreach (var row in outfits)
            {
                var table = common ?? Strikes(row.Gear, spell, stance.Id);
                var stats = row.Stats;
                int baseMax = CombatModel.BaseMaxHit(style, damageLevel + row.DamageLevel, strength + stats[1],
                    spellHit + stats[2], damageBonus + stats[3]);
                int max = Math.Max(1, (int)Math.Floor((baseMax * (1 + pctMax + row.MaxBonus) + flatMax + row.FlatMax) * (1 + triangle)));
                int min = Math.Clamp((int)Math.Floor(1 + flatMin + row.FlatMin + max * minOfMax), 1, max);
                var profile = new DamageProfile(min, max, p.CritChance, p.CritMultiplier, e.DamageNegationChance,
                    factor, e.Armour, e.MaxWard, e.MaxHitpoints);
                var (hits, _, qualifying) = Estimate(profile, table);
                // The interval axis is negated in the apparel Pareto vector.
                double turn = Math.Max(250, Math.Floor((interval - stats[5]) * (1 + speed + row.Speed)
                    + flatInterval + row.Interval)) + table.Delay;
                double lightFactor = 1 - .05 * Math.Clamp(p.DarknessPenalty - row.Light, 0, CombatModel.MaxDarkness);
                double raw = Math.Floor((accLevel + row.AccuracyLevel + 9) * (accuracy + stats[0] + 64));
                int rating = Math.Max(1, (int)(Math.Floor(raw * (1 + pctAcc + row.Accuracy)) * lightFactor));
                double chance = CombatModel.HitChance(rating, evasion, flatChance);

                // Project the kill budget backwards into a required hit chance.
                // With zero time for a complete turn, no direct hit can arrive.
                double perTurn = chance * table.Hits;
                double time = perTurn > 0 ? Math.Max(1, hits / perTurn) * turn : double.PositiveInfinity;
                if (_input.BigHitAt is not null)
                {
                    if (double.IsFinite(time)) eligible.Add((row, -Priority(profile, 3600000 / (time + spawn), hits, qualifying)));
                    continue;
                }
                fastest = Math.Min(fastest, time);
                if (budget >= turn && perTurn > 0 && hits <= perTurn * (budget / turn))
                    eligible.Add((row, time));
                else
                {
                    audit.BelowFloor++;
                    if (time <= Math.Max(budget, fastest) * tolerance) reserves.Add((row, time));
                }
            }
            double limit = Math.Max(budget, fastest) * tolerance;
            foreach (var pick in reserves)
                if (pick.Time <= limit)
                {
                    eligible.Add(pick);
                    audit.Fallbacks++;
                }
            audit.OutsideWidth += Math.Max(0, eligible.Count - audit.Width);
            return eligible.OrderBy(x => x.Time).Take(audit.Width).Select(x => x.Outfit);
        }
    }
}
