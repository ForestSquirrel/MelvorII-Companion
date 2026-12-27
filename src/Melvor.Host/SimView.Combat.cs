// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Text.Json;
using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// The combat simulator: one enemy fought again and again, or a dungeon run wave after wave, with the
/// Combat loadout (CombatEngine). The run ends at the first death, as combat does in game.
/// </summary>
internal sealed partial class SimView
{
    private SimSetupDto CombatSetup()
    {
        var state = State;
        var actions = new List<SimActionDto>();
        var tasks = save?.Current?.ReadSlayerTasks().SlayerTaskEnemies() ?? new Dictionary<string, List<SlayerTask>>();
        foreach (var d in Data.OfType("Dungeon"))
        {
            // Shown with its boss (the last wave's enemy); marked when a wave's enemy is a slayer task.
            var onTask = DungeonEnemies(d).SelectMany(e => combat.SlayerTaskDtos(tasks, e.Id) ?? []).ToList();
            actions.Add(new SimActionDto(d.Id, d.DisplayName ?? d.Id, DungeonEnemies(d).LastOrDefault()?.Icon ?? d.Icon, "Dungeons (full runs)", DungeonLevel(d), Unlocked(state, d),
                SlayerTasks: onTask.Count > 0 ? onTask : null));
        }
        foreach (var e in Data.OfType("Enemy"))
        {
            var area = FightArea(state, e.Id);
            if (area is null) continue;
            actions.Add(new SimActionDto(e.Id, e.DisplayName ?? e.Id, e.Icon, area.DisplayName ?? area.Id, enemies.CombatLevel(e), Unlocked(state, area),
                SlayerTasks: combat.SlayerTaskDtos(tasks, e.Id)));
        }
        string? savedFood = save?.Current?.ReadSelectedFood(CombatFight.Entity);
        return new SimSetupDto("combat", "Combat", Skills.Icon("MelvorBase:Attack"), state?.Level("MelvorBase:Hitpoints") ?? 99,
            state?.Xp.GetValueOrDefault("MelvorBase:Hitpoints") ?? ExperienceTable.XpForLevel(99), true, actions,
            ToolbeltSlotDtos(CombatFight.Entity), savedFood is null ? null : Item(savedFood), FoodChoices(CombatFight.Entity))
        {
            TrainingLevels = state is null ? null : TrainableSkills.ToDictionary(s => s, state.VirtualLevel, StringComparer.Ordinal),
        };
    }

    private static bool Unlocked(Melvor.Core.Progress.PlayerState? state, GameObject area) =>
        state is null || !area.Json.TryGetProperty("UnlockRequirements", out var u) || u.ValueKind != JsonValueKind.Array || state.AllMet(u) != false;

    /// <summary>A dungeon's highest enemy combat level (for the picker).</summary>
    private int DungeonLevel(GameObject dungeon) =>
        DungeonEnemies(dungeon).Select(enemies.CombatLevel).DefaultIfEmpty(1).Max();

    internal IEnumerable<GameObject> DungeonEnemies(GameObject dungeon) =>
        dungeon.Json.TryGetProperty("Enemies", out var w) && w.ValueKind == JsonValueKind.Array
            ? w.EnumerateArray().SelectMany(x => x.TryGetProperty("Enemies", out var es) && es.ValueKind == JsonValueKind.Array ? es.EnumerateArray() : [])
                .Select(x => Data.Get("Enemy", ActionCtx.Str(x, "Enemy") ?? "")).OfType<GameObject>().Distinct()
            : [];

    /// <summary>
    /// The combat area an enemy is fought in: the first non-dungeon area the player has unlocked, else the first
    /// one. An enemy can sit in several (Siltspinner: a quest's Act 2 area and Silted Oasis).
    /// </summary>
    private GameObject? FightArea(Melvor.Core.Progress.PlayerState? state, string enemyId)
    {
        var areas = lk.Locations.LootAreasOf(enemyId);
        return areas.FirstOrDefault(a => Unlocked(state, a)) ?? areas.FirstOrDefault();
    }

    /// <summary>The fight to simulate: an enemy in its first unlocked (non-dungeon) area, or a dungeon (Area = the dungeon).</summary>
    internal (GameObject Enemy, GameObject? Area, bool IsDungeon)? Target(string id)
    {
        if (Data.Get("Dungeon", id) is { } d && DungeonEnemies(d).FirstOrDefault() is { } first) return (first, d, true);
        if (Data.Get("Enemy", id) is { } e) return (e, FightArea(State, e.Id), false);
        return null;
    }

    /// <summary>The calculator's view of the fight (seeded run, unlimited food and supplies).</summary>
    private RunSummary? CombatExpected((GameObject Enemy, GameObject? Area, bool IsDungeon) t, CombatView.Resolved r)
    {
        try
        {
            var food = r.Food is null ? null : new CombatFood(r.Food, null, r.WithoutFood);
            return CombatFight.Summarize(new CombatSetupInput(Data, r.Levels, r.Loadout, r.Mods, t.Enemy, t.Area, food, r.Imbuement,
                Toolbelt: r.Toolbelt), t.IsDungeon ? 30 : 300, 10);
        }
        catch (Exception) { return null; }
    }

    private IReadOnlyList<SimTargetDto> CombatTargets(string id, RunSummary? expected)
    {
        if (Target(id) is not { } t) return [];
        expected ??= CombatExpected(t, combat.Resolve(new CombatRequest(null, null, null, null, null)));
        var state = State;
        double kills = expected?.KillsPerHour ?? 0, runs = expected?.DungeonsPerHour ?? 0;
        var list = new List<SimTargetDto>();
        if (t.IsDungeon) list.Add(new("dungeons", $"{t.Area!.DisplayName} completed", t.Area.Icon, "dungeon runs", runs > 0 ? runs : null, null));
        list.Add(new("kills", t.IsDungeon ? "Enemies killed" : $"{t.Enemy.DisplayName} killed", t.Enemy.Icon, "kills", kills > 0 ? kills : null, null));
        list.Add(new("death", "You die (ends the run)", null, "event", expected?.DeathsPerHour, null));
        var drops = t.IsDungeon
            ? t.Area!.Json.TryGetProperty("Rewards", out var rw) && rw.ValueKind == JsonValueKind.Object ? CombatFight.Drops(rw, runs) : []
            : CombatFight.Drops(t.Enemy, kills);
        double per = t.IsDungeon ? runs : kills;
        foreach (var d in drops.OrderBy(d => d.Chance))
        {
            if (Data.Get("Item", d.ItemId) is not { } item) continue;
            list.Add(new SimTargetDto(d.ItemId, item.DisplayName ?? d.ItemId, item.Icon,
                t.IsDungeon ? "dungeon reward" : d.Chance >= 1 ? "every kill" : d.Chance < 0.01 ? "rare drop" : "drop",
                per > 0 ? d.Chance * per : null, state?.Stats.Get(StatisticsReader.ItemFound, d.ItemId) ?? 0));
        }
        return list;
    }

    /// <summary>
    /// Runes in the bank, the ammo in the quiver (the bank's if it's another ammo than the save's) and the
    /// combat potions in the toolbelt (only the equipped stack is spent; the bank's if another potion is picked).
    /// </summary>
    private Dictionary<string, long>? Supplies(CombatView.Resolved r)
    {
        if (Bank is not { } bank) return null;
        var s = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (id, q) in bank) s[id] = q;
        var worn = save?.Current?.ReadEquipment()?.Slots ?? [];
        foreach (var id in r.Loadout.Equipment.Values)
            if (worn.FirstOrDefault(w => w.ItemId == id && !w.IsOccupied && w.Quantity > 0) is { } slot) s[id] = slot.Quantity;
        var savedTb = save?.Current?.ReadToolbelts().GetValueOrDefault(CombatFight.Entity);
        foreach (var (slotId, id) in r.Toolbelt)
            if (savedTb is not null && savedTb.TryGetValue(slotId, out var had) && had.Item == id) s[id] = had.Quantity;
        return s;
    }

    private readonly JobSlot<JobStatusDto<SimResultDto>> _simulating = new();

    /// <summary>The combat simulation as a background job (one at a time; a new one cancels the running one).</summary>
    public JobStatusDto<SimResultDto> StartCombatSim(SimRequest req)
    {
        req = req with { Action = GameData.Qualify("MelvorBase", req.Action) };
        if (Target(req.Action) is null) throw new InvalidOperationException("Pick an enemy or a dungeon.");
        var job = _simulating.Start(new JobStatusDto<SimResultDto>("", "starting", 0, 0, 0, 0, false, null, null), (job, cancel, report) =>
        {
            var r = RunCombat(req, cancel, (fraction, hours) =>
                report(new JobStatusDto<SimResultDto>(job.Id, "simulating", 0, 0, fraction, 0, false, null, null, hours)));
            return new JobStatusDto<SimResultDto>(job.Id, "done", 0, 0, 1, 0, true, null, r, r.Hours);
        });
        return CombatSimStatus(job.Id)!;
    }

    public JobStatusDto<SimResultDto>? CombatSimStatus(string id) => _simulating.Get(id) is { } job ? job.Status() : null;

    public bool CancelCombatSim(string id) => _simulating.Cancel(id);

    /// <summary>
    /// <paramref name="progress"/> (every 1,024 events): the share of the run done, by the stop condition (hours, XP to the
    /// level, events, food eaten) or else by the compute-time and hour caps, and the hours simulated so far.
    /// </summary>
    private SimResultDto RunCombat(SimRequest req, CancellationToken cancel = default, Action<double, double>? progress = null)
    {
        var clock = Stopwatch.StartNew();
        var t = Target(req.Action) ?? throw new InvalidOperationException("Pick an enemy or a dungeon.");
        var creq = (req.Combat ?? new CombatRequest(null, null, null, null, null)) with { Food = req.Food };
        var r = combat.Resolve(creq, req.Toolbelt);
        var expected = CombatExpected(t, r);
        var targets = CombatTargets(req.Action, expected);
        if (req.StopKind == "event" && req.StopTarget is { } st && st != "death" && targets.FirstOrDefault(x => x.Id == st) is not { PerHour: > 0 })
            throw new InvalidOperationException("That can't happen in this fight (you can't win it with this setup, or it doesn't drop that), so the simulation would never stop.");

        long? foodCount = r.Food is null || req.Unlimited ? null : req.FoodCount ?? Bank?.GetValueOrDefault(r.Food) ?? 1000;
        var supplies = req.Unlimited ? null : Supplies(r);
        var startXp = State?.Xp ?? new Dictionary<string, double>();
        // The save's tasks end after their remaining kills; with the "Slayer task" toggle every kill counts, without end.
        var slayerLeft = r.Loadout.SlayerTask ? null
            : r.SlayerTasks.Values.SelectMany(ts => ts).ToDictionary(x => x.MasterId, x => Math.Max(0, x.Length - x.Progress), StringComparer.Ordinal);
        var engine = new CombatEngine(new CombatSetupInput(Data, r.Levels, r.Loadout, r.Mods, t.Enemy, t.Area,
            r.Food is null ? null : new CombatFood(r.Food, foodCount, r.WithoutFood), r.Imbuement, supplies, r.Toolbelt, slayerLeft), req.Seed).WithProgress(startXp);

        // The skill whose level the result shows (and a level stop counts): the one asked for, else the stance's main skill.
        var gains = Data.Get("AttackStance", r.Loadout.StanceId ?? "") is { } so && so.Json.TryGetProperty("ExperienceGain", out var g)
            ? g.EnumerateArray().Select(x => x.TryGetProperty("Component", out var c) ? ActionCtx.Str(c, "Entity") : null).OfType<string>().ToList() : [];
        string mainSkill = req.StopKind == "level" && req.StopTarget is { } ls ? ls : gains.FirstOrDefault(s => s != "MelvorBase:Hitpoints") ?? "MelvorBase:Hitpoints";
        int XpLevel(CombatEngine e) => ExperienceTable.LevelFromXp(e.XpOf(mainSkill));
        int startLevel = XpLevel(engine);
        if (req.StopKind == "level") SimStop.CheckLevel(startLevel, req.StopValue);

        string reason = "";
        bool cap = false;
        double v = Math.Max(0, req.StopValue);
        double xpFrom = engine.XpOf(mainSkill), xpTo = req.StopKind == "level" ? ExperienceTable.XpForLevel((int)v) : 0;
        double Fraction(CombatEngine e)
        {
            var tl = e.Tally;
            double capped = Math.Max(clock.Elapsed / SkillSim.MaxWallClock, tl.Hours / SkillSim.MaxHours);
            double byStop = req.StopKind switch
            {
                "hours" => v > 0 ? tl.Hours / v : 0,
                "level" => xpTo > xpFrom ? (e.XpOf(mainSkill) - xpFrom) / (xpTo - xpFrom) : 0,
                "supplies" when foodCount is > 0 => tl.FoodEaten / foodCount.Value,
                "event" when req.StopTarget is { } target and not "death" && v > 0 =>
                    (target switch { "kills" => tl.Kills, "dungeons" => tl.Dungeons, _ => tl.DropEvents.GetValueOrDefault(target) }) / v,
                _ => 0,
            };
            return Math.Clamp(Math.Max(byStop, capped), 0, 1);
        }
        engine.Run(e =>
        {
            var tl = e.Tally;
            if ((tl.Events & 0x3FF) == 0)
            {
                cancel.ThrowIfCancellationRequested();
                progress?.Invoke(Fraction(e), tl.Hours);
            }
            if ((tl.Events & 0x3FF) == 0 && clock.Elapsed > SkillSim.MaxWallClock)
            {
                reason = $"Stopped after {SkillSim.MaxWallClock.TotalSeconds:0} s of computing ({tl.Hours:N0} hours simulated)";
                cap = true;
                return true;
            }
            // Dying ends combat in game: the run ends there.
            if (tl.Deaths > 0) { reason = $"You died after {tl.Kills:N0} kills{(t.IsDungeon ? $" ({tl.Dungeons:N0} runs)" : "")}"; return true; }
            if (e.OutOfSupplies) { reason = e.OutOfSuppliesReason ?? "Out of supplies"; return true; }
            switch (req.StopKind)
            {
                case "hours" when tl.Hours >= v: reason = $"Simulated {v:N0} hours"; return true;
                case "level" when e.XpOf(mainSkill) >= xpTo:
                    int level = XpLevel(e);
                    string label = level > ExperienceTable.SkillCap ? "virtual level" : "level";
                    reason = $"Reached {Skills.Name(mainSkill)} {label} {level}";
                    return true;
                case "supplies" when e.OutOfFood: reason = "Ran out of food"; return true;
                case "event" when req.StopTarget is { } target:
                    long n = target switch { "kills" => tl.Kills, "death" => tl.Deaths, "dungeons" => tl.Dungeons, _ => tl.DropEvents.GetValueOrDefault(target) };
                    if (n >= v) { reason = $"Reached {v:N0} × {targets.FirstOrDefault(x => x.Id == target)?.Name ?? target}"; return true; }
                    break;
            }
            return false;
        }, (long)(SkillSim.MaxHours * CombatEngine.TicksPerHour));
        if (reason == "") { reason = $"Stopped at the {SkillSim.MaxHours:N0} hour limit"; cap = true; }

        var tally = engine.Tally;
        double h = Math.Max(tally.Hours, 1e-9);
        ObjectRefDto RefOf(string id) => Data.Get("Item", id) is not null ? Item(id) : Data.Get("Currency", id) is not null ? lk.Ref("Currency", id) : new ObjectRefDto(id, "Other", Skills.Name(id), null);
        var expectedDrops = expected?.DropsPerHour ?? new Dictionary<string, double>();
        var gained = new List<SimAmountDto>();
        // XP per combat skill first, then currencies and items.
        foreach (var (skill, xp) in tally.Xp.OrderByDescending(kv => kv.Value))
            gained.Add(new SimAmountDto(new ObjectRefDto(skill, "Skill", $"{Skills.Name(skill)} XP", Skills.Icon(skill)), xp, xp / h, expected?.XpBySkill.GetValueOrDefault(skill)));
        if (tally.PrayerXp > 0)
            gained.Add(new SimAmountDto(new ObjectRefDto("MelvorBase:Prayer", "Skill", "Prayer XP", Skills.Icon("MelvorBase:Prayer")), tally.PrayerXp, tally.PrayerXp / h, null));
        gained.AddRange(tally.Drops.Select(kv => new SimAmountDto(RefOf(kv.Key), kv.Value, kv.Value / h, expectedDrops.TryGetValue(kv.Key, out var e) ? e : null))
            .OrderByDescending(x => x.Item.Type == "Currency").ThenByDescending(x => x.Total));
        foreach (var (id, e) in expectedDrops)
            if (!tally.Drops.ContainsKey(id) && e > 0) gained.Add(new SimAmountDto(RefOf(id), 0, 0, e));

        var spent = new List<SimAmountDto>();
        if (r.Food is not null && tally.FoodEaten > 0) spent.Add(SimAmountDto.Spent(Item(r.Food), tally.FoodEaten, h, expected?.FoodPerHour, tally.RanOut));
        foreach (var (id, q) in tally.Used.OrderByDescending(kv => kv.Value))
            spent.Add(SimAmountDto.Spent(RefOf(id), q, h, expected?.UsedPerHour.GetValueOrDefault(id), tally.RanOut));
        if (tally.PrayerPoints > 0) spent.Add(new SimAmountDto(lk.Ref("Currency", "MelvorBase:PrayerPoints"), tally.PrayerPoints, tally.PrayerPoints / h, expected?.PrayerPointsPerHour));

        var counters = new List<SimCounterDto>();
        void C(string name, double total) { if (total != 0 || name is "Kills" or "Deaths") counters.Add(new SimCounterDto(name, total, total / h)); }
        if (t.IsDungeon) C("Dungeon runs", tally.Dungeons);
        C("Kills", tally.Kills);
        C("Slayer task kills", tally.SlayerTaskKills);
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
        var defs = CombatDefs.Of(Data);
        foreach (var (k, n) in tally.Applied.OrderByDescending(kv => kv.Value))
        {
            string id = k[(k.IndexOf(':') + 1)..];
            C($"Effect: {defs.Effect(id)?.Name ?? id} on {(k.StartsWith("player:") ? "you" : "enemy")}", n);
        }
        if (tally.MaxHitTaken > 0) counters.Add(new SimCounterDto("Biggest hit taken", tally.MaxHitTaken, 0));
        if (engine.SuppliesLeft is { } left)
            foreach (var id in tally.Used.Keys)
                counters.Add(new SimCounterDto($"Left: {Data.Get("Item", id)?.DisplayName ?? id}", left.GetValueOrDefault(id), 0));

        var log = engine.Log.Take(2000).Select(l => new SimLogDto(l.Hours, l.Kind, l.Kind == "drop" ? $"{Data.Get("Item", l.Id)?.DisplayName}: {l.Text}" : l.Text,
            Data.Get("Item", l.Id) is not null ? Item(l.Id) : null)).ToList();
        var inRun = targets.Select(x => x with
        {
            InRun = (int)Math.Min(int.MaxValue, x.Id switch { "kills" => tally.Kills, "death" => tally.Deaths, "dungeons" => tally.Dungeons, _ => tally.DropEvents.GetValueOrDefault(x.Id) }),
        }).ToList();

        // Auto-eat, as in the All enemies table.
        var plain = CombatFight.FightModifiers(Data, r.Mods, r.Loadout, null, null, r.Imbuement);
        var player = CombatModel.Compute(Data, CombatFight.PlayerSetup(Data, r.Levels, r.Loadout, plain, 0));
        double threshold = SurvivalInfo.For(plain, CombatFight.Entity, 1, r.Food).Threshold;
        var survival = new SurvivalDto(player.MaxHitpoints, threshold, (int)Math.Round(threshold * player.MaxHitpoints, MidpointRounding.ToEven) + 1,
            r.Food is null ? null : Item(r.Food));

        double xpTotal = tally.Xp.Values.Sum();
        return new SimResultDto(tally.Hours, tally.Events, xpTotal, xpTotal / h, expected?.XpPerHour, startLevel, XpLevel(engine),
            reason, cap, clock.Elapsed.TotalMilliseconds, gained, spent, counters, log, inRun, survival,
            r.Food is null ? null : Item(r.Food), foodCount);
    }
}
