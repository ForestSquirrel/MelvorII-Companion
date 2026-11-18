using System.Diagnostics;
using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>The combat simulator: one enemy fought again and again with the Combat tab's loadout (CombatEngine).</summary>
internal sealed partial class SimView
{
    private SimSetupDto CombatSetup()
    {
        var state = State;
        var actions = new List<SimActionDto>();
        foreach (var e in Data.OfType("Enemy"))
        {
            var area = lk.Locations.AreasOf(e.Id).FirstOrDefault();
            if (area is null) continue;
            string group = area.Type == "Dungeon" ? $"{area.DisplayName} (dungeon, no drops)" : area.DisplayName ?? area.Id;
            actions.Add(new SimActionDto(e.Id, e.DisplayName ?? e.Id, e.Icon, group, enemies.CombatLevel(e), true));
        }
        string? savedFood = save?.Current?.ReadSelectedFood(CombatFight.Entity);
        return new SimSetupDto("combat", "Combat", Skills.Icon("MelvorBase:Attack"), state?.Level("MelvorBase:Hitpoints") ?? 99,
            state?.Xp.GetValueOrDefault("MelvorBase:Hitpoints") ?? ExperienceTable.XpForLevel(99), true, actions,
            ToolbeltSlotDtos(CombatFight.Entity), savedFood is null ? null : Item(savedFood), FoodChoices(CombatFight.Entity));
    }

    /// <summary>The calculator's view of the fight (seeded run, unlimited food): expected rates for the targets and the comparison.</summary>
    private FightResult? CombatExpected(GameObject enemy, CombatView.Resolved r)
    {
        var area = lk.Locations.AreasOf(enemy.Id).FirstOrDefault();
        try
        {
            var exact = CombatFight.Fight(Data, enemy, r.Levels, r.Loadout, r.Mods, area, enemies.CombatLevel(enemy), r.Imbuement);
            var food = r.Food is null ? null : new CombatFood(r.Food, null, r.WithoutFood);
            return CombatFight.Simulate(exact, new CombatSetupInput(Data, r.Levels, r.Loadout, r.Mods, enemy, area, food, r.Imbuement), 300, 10);
        }
        catch (Exception) { return null; }
    }

    private IReadOnlyList<SimTargetDto> CombatTargets(string enemyId, FightResult? expected)
    {
        if (Data.Get("Enemy", enemyId) is not { } enemy) return [];
        expected ??= CombatExpected(enemy, combat.Resolve(new CombatRequest(null, null, null, null, null)));
        var state = State;
        double kills = expected?.KillsPerHour ?? 0;
        var list = new List<SimTargetDto>
        {
            new("kills", $"{enemy.DisplayName} killed", enemy.Icon, "kills", kills > 0 ? kills : null, null),
            new("death", "You die", null, "event", expected?.DeathsPerHour, null),
        };
        foreach (var d in (expected?.Drops ?? CombatFight.Drops(enemy, 0)).OrderBy(d => d.Chance))
        {
            if (Data.Get("Item", d.ItemId) is not { } item) continue;
            list.Add(new SimTargetDto(d.ItemId, item.DisplayName ?? d.ItemId, item.Icon, d.Chance >= 1 ? "every kill" : d.Chance < 0.01 ? "rare drop" : "drop",
                kills > 0 ? d.Chance * kills : null, state?.Stats.Get(StatisticsReader.ItemFound, d.ItemId) ?? 0));
        }
        return list;
    }

    private SimResultDto RunCombat(SimRequest req)
    {
        var clock = Stopwatch.StartNew();
        var enemy = Data.Get("Enemy", req.Action) ?? throw new InvalidOperationException("Pick an enemy to fight.");
        var area = lk.Locations.AreasOf(enemy.Id).FirstOrDefault();
        var creq = (req.Combat ?? new CombatRequest(null, null, null, null, null)) with { Food = req.Food };
        var r = combat.Resolve(creq, req.Toolbelt);
        var expected = CombatExpected(enemy, r);
        var targets = CombatTargets(enemy.Id, expected);
        if (req.StopKind == "event" && req.StopTarget is { } st && st != "death" && targets.FirstOrDefault(t => t.Id == st) is not { PerHour: > 0 })
            throw new InvalidOperationException("That can't happen in this fight (you can't kill this enemy with this setup, or it doesn't drop that), so the simulation would never stop.");

        long? foodCount = r.Food is null || req.Unlimited ? null : req.FoodCount ?? Bank?.GetValueOrDefault(r.Food) ?? 1000;
        var startXp = State?.Xp ?? new Dictionary<string, double>();
        var engine = new CombatEngine(new CombatSetupInput(Data, r.Levels, r.Loadout, r.Mods, enemy, area,
            r.Food is null ? null : new CombatFood(r.Food, foodCount, r.WithoutFood), r.Imbuement), req.Seed).WithProgress(startXp);

        // The skill whose level the result shows (and a level stop counts): the one asked for, else the stance's main skill.
        var gains = Data.Get("AttackStance", r.Loadout.StanceId ?? "") is { } so && so.Json.TryGetProperty("ExperienceGain", out var g)
            ? g.EnumerateArray().Select(x => x.TryGetProperty("Component", out var c) ? ActionCtx.Str(c, "Entity") : null).OfType<string>().ToList() : [];
        string mainSkill = req.StopKind == "level" && req.StopTarget is { } ls ? ls : gains.FirstOrDefault(s => s != "MelvorBase:Hitpoints") ?? "MelvorBase:Hitpoints";
        int startLevel = engine.LevelOf(mainSkill);

        string reason = "";
        bool cap = false;
        double v = Math.Max(0, req.StopValue);
        engine.Run(e =>
        {
            var t = e.Tally;
            if ((t.Events & 0x3FF) == 0 && clock.Elapsed > SkillSim.MaxWallClock)
            {
                reason = $"Stopped after {SkillSim.MaxWallClock.TotalSeconds:0} s of computing ({t.Hours:N0} hours simulated)";
                cap = true;
                return true;
            }
            if (e.OutOfSupplies) { reason = "No ammo for this weapon: you can't attack"; return true; }
            switch (req.StopKind)
            {
                case "hours" when t.Hours >= v: reason = $"Simulated {v:N0} hours"; return true;
                case "level" when e.LevelOf(mainSkill) >= v: reason = $"Reached {Skills.Name(mainSkill)} level {e.LevelOf(mainSkill)}"; return true;
                case "supplies" when e.OutOfFood: reason = "Ran out of food"; return true;
                case "event" when req.StopTarget is { } target:
                    long n = target switch { "kills" => t.Kills, "death" => t.Deaths, _ => t.DropEvents.GetValueOrDefault(target) };
                    if (n >= v) { reason = $"Reached {v:N0} × {targets.FirstOrDefault(x => x.Id == target)?.Name ?? target}"; return true; }
                    break;
            }
            return false;
        }, (long)(SkillSim.MaxHours * CombatEngine.TicksPerHour));
        if (reason == "") { reason = $"Stopped at the {SkillSim.MaxHours:N0} hour limit"; cap = true; }

        var tally = engine.Tally;
        double h = Math.Max(tally.Hours, 1e-9);
        ObjectRefDto RefOf(string id) => Data.Get("Item", id) is not null ? Item(id) : Data.Get("Currency", id) is not null ? lk.Ref("Currency", id) : new ObjectRefDto(id, "Other", Skills.Name(id), null);
        var expectedDrops = (expected?.Drops ?? []).GroupBy(d => d.ItemId).ToDictionary(x => x.Key, x => x.Sum(d => d.PerHour));
        var gained = tally.Drops.Select(kv => new SimAmountDto(RefOf(kv.Key), kv.Value, kv.Value / h, expectedDrops.TryGetValue(kv.Key, out var e) ? e : null))
            .OrderByDescending(x => x.Item.Type == "Currency").ThenByDescending(x => x.Total).ToList();
        foreach (var (id, e) in expectedDrops)
            if (!tally.Drops.ContainsKey(id) && e > 0) gained.Add(new SimAmountDto(RefOf(id), 0, 0, e));

        var spent = new List<SimAmountDto>();
        if (r.Food is not null && tally.FoodEaten > 0) spent.Add(new SimAmountDto(Item(r.Food), tally.FoodEaten, tally.FoodEaten / h, expected?.FoodPerHour));
        foreach (var (id, q) in tally.Used.OrderByDescending(kv => kv.Value))
            spent.Add(new SimAmountDto(RefOf(id), q, q / h, expected?.UsedPerHour?.GetValueOrDefault(id)));
        if (tally.PrayerPoints > 0) spent.Add(new SimAmountDto(lk.Ref("Currency", "MelvorBase:PrayerPoints"), tally.PrayerPoints, tally.PrayerPoints / h, expected?.PrayerPointsPerHour));

        var counters = new List<SimCounterDto>();
        void C(string name, double total) { if (total != 0 || name is "Kills" or "Deaths") counters.Add(new SimCounterDto(name, total, total / h)); }
        C("Kills", tally.Kills);
        C("Deaths", tally.Deaths);
        C("Food eaten", tally.FoodEaten);
        C("Damage taken", tally.DamageTaken.Values.Sum());
        foreach (var (cause, d) in tally.DamageTaken.Where(kv => kv.Key != "Attacks")) C($"Damage taken: {cause}", d);
        C("Damage dealt", tally.DamageDealt.Values.Sum());
        foreach (var (cause, d) in tally.DamageDealt.Where(kv => kv.Key != "Attacks")) C($"Damage dealt: {cause}", d);
        foreach (var (cause, d) in tally.Healed) C($"Healed: {cause}", d);
        C("Your attacks", tally.PlayerAttacks);
        C("Your hits", tally.PlayerHits);
        C("Enemy attacks", tally.EnemyAttacks);
        C("Enemy hits", tally.EnemyHits);
        C("Stuns", tally.PlayerStunnedTurns);
        C("Enemy stunned turns", tally.EnemyStunnedTurns);
        foreach (var (skill, xp) in tally.Xp.OrderByDescending(kv => kv.Value)) C($"XP: {Skills.Name(skill)}", xp);
        C("XP: Prayer", tally.PrayerXp);
        var defs = CombatDefs.Of(Data);
        foreach (var (k, n) in tally.Applied.OrderByDescending(kv => kv.Value))
        {
            string id = k[(k.IndexOf(':') + 1)..];
            C($"Effect: {defs.Effect(id)?.Name ?? id} on {(k.StartsWith("player:") ? "you" : "enemy")}", n);
        }
        if (tally.MaxHitTaken > 0) counters.Add(new SimCounterDto("Biggest hit taken", tally.MaxHitTaken, 0));

        var log = engine.Log.Take(2000).Select(l => new SimLogDto(l.Hours, l.Kind, l.Kind == "drop" ? $"{Data.Get("Item", l.Id)?.DisplayName}: {l.Text}" : l.Text,
            Data.Get("Item", l.Id) is not null ? Item(l.Id) : null)).ToList();
        var inRun = targets.Select(t => t with
        {
            InRun = (int)Math.Min(int.MaxValue, t.Id switch { "kills" => tally.Kills, "death" => tally.Deaths, _ => tally.DropEvents.GetValueOrDefault(t.Id) }),
        }).ToList();

        // Auto-eat, as on the Combat tab.
        var plain = CombatFight.FightModifiers(Data, r.Mods, r.Loadout, null, null, r.Imbuement);
        var player = CombatModel.Compute(Data, CombatFight.PlayerSetup(Data, r.Levels, r.Loadout, plain, 0));
        double threshold = SurvivalInfo.For(plain, CombatFight.Entity, 1, r.Food).Threshold;
        var survival = new SurvivalDto(player.MaxHitpoints, threshold, (int)Math.Round(threshold * player.MaxHitpoints, MidpointRounding.ToEven) + 1,
            r.Food is null ? null : Item(r.Food));

        double xpTotal = tally.Xp.Values.Sum();
        return new SimResultDto(tally.Hours, tally.Events, xpTotal, xpTotal / h, expected?.XpPerHour, startLevel, engine.LevelOf(mainSkill),
            reason, cap, clock.Elapsed.TotalMilliseconds, gained, spent, counters, log, inRun, survival,
            r.Food is null ? null : Item(r.Food), foodCount);
    }
}
