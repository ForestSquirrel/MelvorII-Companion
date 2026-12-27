// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;
using Melvor.Core.Data;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>
/// Rates of a single enemy with the loadout in the save. Dispersion is measured between kills.
/// The duration's deviation is expressed as a fraction of the average time per kill.
/// </summary>
public sealed record ObservedFight(PlanRow Row, string? Food, double FoodPerHour, double DurationDeviation)
{
    public IReadOnlyDictionary<(string Section, string Key), double> Deviation { get; init; }
        = new Dictionary<(string, string), double>();
    public IReadOnlyDictionary<string, int> DropSizes { get; init; } = new Dictionary<string, int>();
    public double EnemyHpDamagePerHour { get; init; }
    public double EvadesPerHour { get; init; }
    public string? Stance { get; init; }
    public string? Style { get; init; }
    public string? Imbuement { get; init; }

    /// <summary>A recommended change on the same enemy, ignoring stack sizes and slots occupied by two-handed gear.</summary>
    internal bool Matches(WorldSnapshot w, OptimizerCandidate setup)
    {
        if (Stance != setup.Stance || Imbuement != setup.Imbuement || (setup.Spell is not null && w.Spell.Spell != setup.Spell))
            return false;
        var belt = w.Toolbelts.GetValueOrDefault(CombatFight.Entity);
        return w.Worn.Count(p => p.Value is { Item: not null, IsOccupied: false }) == setup.Equipment.Count
            && setup.Equipment.All(p => w.Worn.TryGetValue(p.Key, out var slot) && !slot.IsOccupied && slot.Item == p.Value)
            && (belt?.Count ?? 0) == setup.Toolbelt.Count
            && setup.Toolbelt.All(p => belt!.TryGetValue(p.Key, out var tool) && tool.Item == p.Value)
            && (w.ActivePrayers ?? w.Prayers).Values.Order(StringComparer.Ordinal).SequenceEqual(setup.Prayers.Order(StringComparer.Ordinal));
    }

    public double Xp(string entity) => entity == WorldCombat.Hitpoints ? Row.XpPerHour : Row.XpTo?.GetValueOrDefault(entity) ?? 0;

    /// <summary>Time-weighted rates when the Combat Aurora expires inside a gap. Keep the larger per-kill spread.</summary>
    internal ObservedFight UntilExpiry(double fraction, ObservedFight after)
    {
        double Mix(double x, double y) => fraction * x + (1 - fraction) * y;
        Dictionary<string, double> Rates(IReadOnlyDictionary<string, double> x, IReadOnlyDictionary<string, double> y) =>
            x.Keys.Union(y.Keys).ToDictionary(k => k, k => Mix(x.GetValueOrDefault(k), y.GetValueOrDefault(k)), StringComparer.Ordinal);
        return this with
        {
            Row = Row with
            {
                ActionsPerHour = Mix(Row.ActionsPerHour, after.Row.ActionsPerHour),
                XpPerHour = Mix(Row.XpPerHour, after.Row.XpPerHour),
                XpTo = WorldCombat.Skills.Where(s => s.Entity != WorldCombat.Hitpoints)
                    .ToDictionary(s => s.Entity, s => Mix(Xp(s.Entity), after.Xp(s.Entity)), StringComparer.Ordinal),
                Gives = Rates(Row.Gives, after.Row.Gives),
                Costs = Rates(Row.Costs, after.Row.Costs),
                Earns = Row.Earns is null && after.Row.Earns is null ? null
                    : Rates(Row.Earns ?? WorldSnapshot.Empty<double>(), after.Row.Earns ?? WorldSnapshot.Empty<double>()),
            },
            FoodPerHour = Mix(FoodPerHour, after.FoodPerHour),
            EnemyHpDamagePerHour = Mix(EnemyHpDamagePerHour, after.EnemyHpDamagePerHour),
            EvadesPerHour = Mix(EvadesPerHour, after.EvadesPerHour),
            DurationDeviation = Math.Max(DurationDeviation, after.DurationDeviation),
            Deviation = Deviation.Keys.Union(after.Deviation.Keys)
                .ToDictionary(k => k, k => Math.Max(Deviation.GetValueOrDefault(k), after.Deviation.GetValueOrDefault(k))),
        };
    }
}

/// <summary>
/// Simulate the actual equipment and target, independently of the optimizer's recommended loadout.
/// A tracker keeps just the last simulation. Changing stack counts or progress on the same Slayer
/// task doesn't change the rates. The next level, stance, food, enemy or modifier does.
/// </summary>
public sealed class CombatObservations(GameData data)
{
    private string? _key;
    private ObservedFight? _last;

    internal static string Setup(WorldSnapshot world) =>
        string.Join("|", string.Join(",", world.Worn.Select(x => x.Key + "=" + x.Value.Item)),
            string.Join(",", world.Toolbelts.TryGetValue(CombatFight.Entity, out var belt) ? belt.Select(x => x.Key + "=" + x.Value.Item) : []),
            world.Food.GetValueOrDefault(CombatFight.Entity), world.Spell, string.Join(",", (world.ActivePrayers ?? world.Prayers).Values),
            string.Join(",", world.Stances), string.Join(",", world.SlayerTasks.Values.Select(t => t.MasterId + "=" + t.EnemyId)));

    public ObservedFight? Rates(WorldSnapshot world, CombatActivity fight)
    {
        if (fight.Enemy is not { } id || fight.Dungeon is not null || data.Get("Enemy", id) is not { } enemy) return null;
        var aurora = ObservedAurora.From(world, CombatFight.Entity);
        string key = string.Join("|", id, fight.Area, Setup(world), aurora?.EventId, DeclaredInputs.Key(world,
            [WorldInput.Levels, WorldInput.ShopPurchases, WorldInput.Pets, WorldInput.Astrology, WorldInput.Bonfire,
             WorldInput.Guild, WorldInput.TechniqueLevels, WorldInput.JournalLevels, WorldInput.JournalCounts, WorldInput.Quests]));
        if (_key == key) return _last;
        var loadout = world.ActiveLoadout(data);
        string? food = loadout.FoodId;
        var levels = world.CombatLevels(data);
        var bare = world.Modifiers(data);
        if (aurora is not null && data.Get("RareBonusesEvent", aurora.EventId) is { } bonus)
            bare = AuroraRules.Apply(bonus, bare);
        var mods = SkillFood.With(bare, food is null ? null : data.Get("Item", food), CombatFight.Entity);
        var input = new CombatSetupInput(data, levels, loadout, mods, enemy, fight.Area is null ? null : data.Get("CombatArea", fight.Area),
            food is null ? null : new CombatFood(food, null, bare), world.Spell.Imbuement,
            Toolbelt: world.ToolbeltOf(CombatFight.Entity)?.ToDictionary(x => x.Key, x => x.Value.Item, StringComparer.Ordinal));
        _last = Simulate(input);
        _key = key;
        return _last;
    }

    private sealed class Sample
    {
        public double Sum { get; private set; }
        private double _squares;
        public void Record(double cumulative)
        {
            double change = cumulative - Sum;
            _squares += change * change;
            Sum = cumulative;
        }

        public double Deviation(long n) => Math.Sqrt(Math.Max(0, _squares / n - Math.Pow(Sum / n, 2)));
    }

    // Sample complete kills only. Drops use the engine's exact expected quantities for the mean
    // and rolled quantities for the spread. Thus even a rare drop never rolled in this sample is priced.
    private static ObservedFight? Simulate(CombatSetupInput input)
    {
        var engine = new CombatEngine(input, 12345);
        var t = engine.Tally;
        var duration = new Sample();
        var samples = new Dictionary<(string Section, string Key), Sample>();
        var expected = new Dictionary<string, double>(StringComparer.Ordinal);
        long kills = 0;
        void Record(string section, string id, double total)
        {
            if (!samples.TryGetValue((section, id), out var sample)) samples[(section, id)] = sample = new Sample();
            sample.Record(total);
        }
        engine.Run(_ =>
        {
            if (t.Kills == kills) return false;
            kills = t.Kills;
            duration.Record(t.Hours);
            Record("damage", input.Enemy.Id, t.EnemyHpDamage);
            Record("evades", input.Enemy.Id, t.EnemyAttacks - t.EnemyHits);
            foreach (var (skill, xp) in t.Xp) Record("xp", skill, xp);
            if (t.PrayerXp > 0) Record("xp", "MelvorBase:Prayer", t.PrayerXp);
            if (input.Loadout.Prayers.Count > 0) Record("used", PrayerRules.Points, t.PrayerPoints);
            if (input.Food is { } f) Record("food", f.ItemId, t.FoodEaten);
            foreach (var (item, used) in t.Used) Record("used", item, used);
            foreach (var (item, qty) in t.Drops) Record(item == UnitCosts.Gold ? "currency" : "drop", item, qty);
            foreach (var (item, qty) in t.ExpectedDrops) expected[item] = qty;
            return kills >= 600;
        }, (long)(10 * CombatEngine.TicksPerHour));
        if (kills == 0 || duration.Sum <= 0) return null;
        double hours = duration.Sum;
        Dictionary<string, double> Rates(string section) => samples.Where(p => p.Key.Section == section)
            .ToDictionary(p => p.Key.Key, p => p.Value.Sum / hours, StringComparer.Ordinal);
        var drops = expected.Where(p => input.Data.Get("Item", p.Key) is not null)
            .ToDictionary(p => p.Key, p => p.Value / hours, StringComparer.Ordinal);
        var source = new PlanCombatSource(input.Enemy.Id, input.Enemy.DisplayName ?? input.Enemy.Id, kills / hours,
            Rates("xp"), drops, Rates("used"))
        {
            Prayer = engine.PrayerRates(hours), GoldPerHour = expected.GetValueOrDefault(UnitCosts.Gold) / hours,
        };
        double food = input.Food is { } f && samples.TryGetValue(("food", f.ItemId), out var eaten) ? eaten.Sum / hours : 0;
        return new ObservedFight(WorldCombat.Fight(source, null)!, input.Food?.ItemId, food, duration.Deviation(kills) * kills / hours)
        {
            Stance = input.Loadout.StanceId,
            Imbuement = CombatFight.ActiveImbuement(input.Data, input.Loadout, input.ImbuementId)?.Id,
            Style = input.Loadout.StanceId is { } stance && input.Data.Get("AttackStance", stance) is { } st
                ? ActionCtx.Str(st.Json, "CombatStyle") : null,
            EnemyHpDamagePerHour = samples[("damage", input.Enemy.Id)].Sum / hours,
            EvadesPerHour = samples[("evades", input.Enemy.Id)].Sum / hours,
            Deviation = samples.ToDictionary(p => p.Key, p => p.Value.Deviation(kills)),
            DropSizes = CombatFight.Drops(input.Enemy, 1, engine.BaseModifiers).ToDictionary(d => d.ItemId, d => d.Quantity, StringComparer.Ordinal),
        };
    }
}

/// <summary>
/// One uninterrupted fight checked against the game's combat clock. Check the pace by elapsed time,
/// then check the rewards and supplies of the kills that actually happened. A faster fight shouldn't
/// independently flag every skill and item. Each interval can straddle two partially completed fights.
/// </summary>
public sealed record CombatCheck(TimeSpent Spent, IReadOnlyList<FlowCheck> Flows)
{
    public static CombatCheck? Of(Observation from, Observation to, ObservedFight fight, double share = 0.02)
    {
        if (from.Combat is not { Paused: false, Enemy: { } enemy } activity || to.Combat != activity
            || fight.Row.EnemyId != enemy || fight.Row.ActionsPerHour <= 0) return null;
        var a = from.World;
        var b = to.World;
        var spent = SaveClock.Spent(a, b, CombatFight.Entity);
        if (spent.Total <= 0 || CombatObservations.Setup(a) != CombatObservations.Setup(b)) return null;
        const string prefix = CombatFight.Entity + "EnemyKilled|";
        if (b.Statistics.Any(p => p.Key.StartsWith(prefix, StringComparison.Ordinal) && p.Key != prefix + enemy
            && p.Value > a.Statistics.GetValueOrDefault(p.Key))) return null;

        var row = fight.Row;
        double start = WorldCombat.Kills(a, enemy), kills = WorldCombat.Kills(b, enemy) - start;
        if (kills < 0) return null;
        double estimate = row.ActionsPerHour * spent.Total;
        var flows = new List<FlowCheck>
        {
            new("kills", enemy, start, estimate, kills, Math.Max(1, Math.Max(share * estimate, 3 * fight.DurationDeviation * Math.Sqrt(estimate)))),
        };
        void Check(string section, string id, double rate, double initial, double observed)
        {
            double unit = rate / row.ActionsPerHour;
            double predicted = kills * unit;
            double sigma = fight.Deviation.GetValueOrDefault((section, id));
            double batch = section is "drop" or "currency" ? fight.DropSizes.GetValueOrDefault(id, 1) : Math.Max(1, unit);
            double tol = Math.Max(share * predicted, Math.Max(batch, 3 * sigma * Math.Sqrt(kills + 1)));
            flows.Add(new FlowCheck(section, id, initial, predicted, observed, tol));
        }
        void Item(string section, string stat, string item, double rate)
        {
            string key = CombatFight.Entity + stat + WorldSnapshot.StatisticKeySeparator + item;
            double initial = a.Statistics.GetValueOrDefault(key);
            Check(section, item, rate, initial, b.Statistics.GetValueOrDefault(key) - initial);
        }

        void EnemyCounter(string section, string stat, double rate)
        {
            string key = stat + WorldSnapshot.StatisticKeySeparator + enemy;
            if (!b.Statistics.TryGetValue(key, out double end)) return;
            double initial = a.Statistics.GetValueOrDefault(key);
            Check(section, enemy, rate, initial, end - initial);
        }

        EnemyCounter("damage", WorldCombat.DamageStat, fight.EnemyHpDamagePerHour);
        EnemyCounter("evades", WorldCombat.EvadeStat, fight.EvadesPerHour);
        foreach (var (_, skill) in WorldCombat.Skills)
        {
            double initial = a.Xp.GetValueOrDefault(skill).Value;
            double observed = b.Xp.GetValueOrDefault(skill).Value - initial;
            if (fight.Xp(skill) > 0 || observed != 0) Check("xp", skill, fight.Xp(skill), initial, observed);
        }
        foreach (var (id, rate) in row.Gives) Item("drop", "ItemGained", id, rate);
        // The combat loot counter survives spending and excludes sales, purchases and non-combat income.
        if (row.Earns?.GetValueOrDefault(UnitCosts.Gold) is > 0 and var gp)
            Item("currency", "CurrencyGained", UnitCosts.Gold, gp);
        if (fight.Food is { } food) Item("food", "FoodItemEaten", food, fight.FoodPerHour);
        foreach (var (id, rate) in row.Costs)
        {
            if (id == PrayerRules.Points)
            {
                // Burying bones or burning logs moves the wallet without changing combat spending.
                Item("used", "PrayerTotalCurrencyConsumed", id, rate);
                continue;
            }
            // CombatItemUsed records ammunition and spell costs. Toolbelt potions have a separate
            // consumption mechanism, so an absent counter for one is not evidence of zero use.
            if (a.Toolbelts.TryGetValue(CombatFight.Entity, out var belt) && belt.Values.Any(t => t.Item == id)) continue;
            Item("used", "ItemUsed", id, rate);
        }
        return new CombatCheck(spent, flows);
    }
}
