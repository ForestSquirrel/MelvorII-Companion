// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections.Immutable;
using System.Text.Json;
using Melvor.Calc.Planning;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>Simulate complete routes. A discovery changes which animal to hunt next.
/// Traps and other supplies are paid for using exactly the amounts the simulator spent.</summary>
public static class HuntingForecast
{
    private const string Key = WorldSims.Hunting;
    private const string Entity = Hunting.Entity;

    public static RouteForecast Solve(WorldSnapshot start, IWorldRates rates, HuntingGoal goal, SearchOptions options,
        Action<int, int>? progress = null)
    {
        int count = Math.Clamp(options.Fork.HuntingSamples, 1, 1024);
        var run = Prepare(start, rates, goal, options, count);
        // A long collectable route can have hundreds of supply steps. Keep
        // just the times, then replay the winning seed with the same caches.
        var results = new (double Hours, int Sample)[count];
        for (int i = 0; i < count; i++)
        {
            progress?.Invoke(i, count);
            var trial = run(i);
            if (RouteForecast.AtLimit(trial)) return new(trial, [double.PositiveInfinity], options.Luck, i);
            results[i] = (trial.Reached ? trial.Hours : double.PositiveInfinity, i);
        }
        int sample = RouteForecast.SelectSample(results, options.Luck);
        return new(run(sample), results.Select(p => p.Hours).ToArray(), options.Luck, sample);
    }

    internal static Func<int, WorldRun> Prepare(WorldSnapshot start, IWorldRates rates, HuntingGoal goal, SearchOptions options, int count)
    {
        var cancel = options.Fork.Cancellation;
        cancel.ThrowIfCancellationRequested();
        // The calculator's standard trap may be excluded even when another
        // trap or a trapless route is available. Apply costs to the method we
        // actually simulate and still reject excluded primary products.
        var lists = rates.Lists;
        var rows = rates.SavedRates.Rows(start, Key).Where(r => !lists.BansProduct(r)).DistinctBy(r => r.RowId).ToDictionary(r => r.RowId);
        var book = goal.Book;
        var animals = new List<Animal>();
        var bank = start.BankCounts();
        var remove = start.ToolbeltOf(Entity)?.Where(p => lists.Banned.Contains(p.Value.Item)
            && WorldSims.ToolbeltConsumable(goal.Data, p.Value.Item)).ToDictionary(p => p.Key, _ => (string?)null);
        var (mods, state) = WorldSims.Loadout(goal.Data, start, Entity, remove, start.Food.GetValueOrDefault(Entity));
        var traps = new Dictionary<string, string>(StringComparer.Ordinal);
        if (lists.Banned.Count > 0)
            foreach (var type in goal.Data.OfType("HuntingTrapType"))
            {
                var permitted = Hunting.TrapsOfType(goal.Data, type.Id).Where(t => !lists.Banned.Contains(t.Id)).ToList();
                if (Hunting.BestOwned(permitted, bank) is { } trap) traps[type.Id] = trap.Id;
            }
        int startingLevel = Level(start);
        foreach (var animal in book.Animals)
        {
            if (!rows.TryGetValue(animal.Id, out var row)) continue;
            // Keep quests and other requirements closed. A pure level lock can
            // open later in this very route.
            if (!row.Unlocked && (!animal.Json.TryGetProperty("Requirements", out var req) ||
                req.EnumerateArray().Any(r => ActionCtx.Str(r, "Type") != "MelvorBase:Level") ||
                row.LevelRequired <= startingLevel)) continue;
            if (ActionCtx.Num(animal.Json, "BaseJournalTrappingExperience") <= 0) continue;
            bool discovered = !start.Journal.TryGetValue(animal.Id, out var entry) || entry.Discovered;
            var tools = WorldSims.Tools(goal.Data, start, Entity, new SimLoadout(animal.Id, remove, Unlimited: true), mods, animal);
            // Choose the best trap owned at the start (or the default basic
            // trap), and also consider trapless when its requirements hold.
            void AddMethod(HuntingSetup setup, int unlock)
            {
                var at = state;
                if (unlock > startingLevel && state is not null)
                    at = state.With(xp: new Dictionary<string, double>(state.Xp) { [Entity] = ExperienceTable.XpForLevel(unlock) });
                if (setup.Trapless && animal.Json.TryGetProperty("TraplessRequirements", out var requires) && at?.AllMet(requires) != true) return;
                // Hunting level gates access in Next. Only journal levels
                // change rates under a given method and starting modifiers.
                var cache = new HuntingResult?[MoreProgressReader.JournalLevelCap + 1];
                var journal = new Dictionary<string, (bool, double)>();
                HuntingResult Stats(int jl)
                {
                    if (cache[jl] is { } result) return result;
                    journal[animal.Id] = (discovered, MoreProgressReader.JournalXpFor(jl));
                    return cache[jl] = Hunting.Calculate(goal.Data, animal, mods, unlock, at, journal, bank, setup);
                }
                animals.Add(new Animal(row, unlock, Stats, tools));
            }
            if (lists.Banned.Count == 0) AddMethod(HuntingSetup.Default, row.LevelRequired);
            else if (ActionCtx.Str(animal.Json, "TrapType") is { } type && traps.ContainsKey(type))
                AddMethod(HuntingSetup.Default with { TrapByType = traps }, row.LevelRequired);
            if (animal.Json.TryGetProperty("EnableTrapless", out var enabled) && enabled.ValueKind == JsonValueKind.True)
            {
                int unlock = row.LevelRequired;
                if (animal.Json.TryGetProperty("TraplessRequirements", out var conditions) && conditions.ValueKind == JsonValueKind.Array)
                    foreach (var r in conditions.EnumerateArray())
                        if (ActionCtx.Str(r, "Type") == "MelvorBase:Level" && r.TryGetProperty("Data", out var d)
                            && d.TryGetProperty("Component", out var c) && ActionCtx.Str(c, "Entity") == Entity)
                            unlock = Math.Max(unlock, (int)ActionCtx.Num(d, "Level"));
                AddMethod(HuntingSetup.Default with { Trapless = true }, unlock);
            }
        }

        return i =>
        {
            cancel.ThrowIfCancellationRequested();
            var run = Route(start, rates, goal, options, animals, i, count);
            cancel.ThrowIfCancellationRequested();
            return run;
        };
    }

    private sealed record Animal(PlanRow Row, int Unlock, Func<int, HuntingResult> At, IReadOnlyList<ToolUse> Tools)
    {
        public string Id => Row.RowId;
        public HuntingResult Now(WorldSnapshot w) => At(MoreProgressReader.JournalLevel(w.Journal.GetValueOrDefault(Id).Xp.Value));
    }
    private sealed record Pick(Animal Animal, HashSet<string>? Find, double Score);

    private static int Level(WorldSnapshot w) => ExperienceTable.SkillLevel(w.Xp.GetValueOrDefault(Entity).Value);

    private static Pick? Next(HuntingGoal goal, WorldSnapshot w, IReadOnlyList<Animal> animals,
        IReadOnlySet<Animal> blocked, HashSet<string> found, SearchOptions options, out int unlock)
    {
        Pick? best = null;
        unlock = 0;
        int level = Level(w);
        foreach (var a in animals)
        {
            if (blocked.Contains(a) || a.Unlock > ExperienceTable.SkillCap) continue;
            double xp = w.Journal.GetValueOrDefault(a.Id).Xp.Value;
            int jl = MoreProgressReader.JournalLevel(xp);
            if (goal.JournalLevel > 0 && jl >= goal.JournalLevel) continue;
            var calc = a.At(jl);
            var stats = calc.Stats!;
            if (stats.TrapItem is null && !stats.Trapless || !(calc.CatchesPerHour > 0)) continue;
            double catches;
            HashSet<string>? targets = null;
            if (goal.JournalLevel > 0)
            {
                double gain = calc.JournalXpPerCatch;
                if (!(gain > 0)) continue;
                catches = (MoreProgressReader.JournalXpFor(goal.JournalLevel) - xp) / gain;
            }
            else
            {
                double weight = 0, total = 0;
                foreach (var (species, value) in stats.Species)
                {
                    total += value;
                    if (goal.Target.Measure == GuildMeasure.Collectables)
                    {
                        foreach (var item in goal.Book.Species[species].Extras)
                            if (item.Collectable && item.Chance > 0 && !found.Contains(item.Item))
                            {
                                (targets ??= new(StringComparer.Ordinal)).Add(item.Item);
                                weight += value * item.Chance;
                            }
                    }
                    else if (!found.Contains(species) && (goal.Target.Subject is null || goal.Target.Subject == species))
                    {
                        (targets ??= new(StringComparer.Ordinal)).Add(species);
                        weight += value;
                    }
                }
                if (!(weight > 0 && stats.RareSpeciesChance > 0)) continue;
                catches = total / weight / stats.RareSpeciesChance;
            }
            if (a.Unlock > level)
            {
                if (unlock == 0 || a.Unlock < unlock) unlock = a.Unlock;
                continue;
            }
            // Rank by the expected time to the next credit. The timer, loot,
            // level changes and input costs below use actual simulated rolls.
            double hours = catches / calc.CatchesPerHour;
            double score = hours;
            foreach (var (item, _, _, rate) in calc.Costs)
            {
                if (options.Loop.IsFree?.Invoke(item) == true) continue;
                double missing = hours * rate - w.Stock(item);
                if (missing > 0 && options.UnitHours.GetValueOrDefault(item) is { } unit) score += unit * missing;
            }
            if (best is null || score < best.Score) best = new Pick(a, targets, score);
        }
        return best;
    }

    private static WorldRun Route(WorldSnapshot start, IWorldRates rates, HuntingGoal goal, SearchOptions options,
        List<Animal> animals, int sample, int samples)
    {
        var world = start;
        var stretches = new List<WorldStretch>();
        var events = new List<TimedEvent>();
        var cancel = options.Fork.Cancellation;
        var found = new HashSet<string>(StringComparer.Ordinal);
        var blocked = new HashSet<Animal>();
        if (goal.Target.Measure is GuildMeasure.RareSpecies or GuildMeasure.Collectables)
            foreach (var stat in goal.Target.Units!.Keys)
                if (start.Statistics.GetValueOrDefault(stat) >= 1)
                    found.Add(stat[(stat.IndexOf(WorldSnapshot.StatisticKeySeparator) + 1)..]);
        double hours = 0;
        string? shortage = null;
        int leg = 0;
        WorldRun Finish(string? reason = null)
        {
            events.Add(new(hours, reason is null ? new GoalReached(goal.Name) : new Stuck(reason), ImmutableHashSet<WorldInput>.Empty));
            return new(start, world, stretches, events, reason is null, hours);
        }

        void Include(WorldRun supply)
        {
            if (supply.Stretches.Any(s => s.ToLevel > s.FromLevel))
            {
                blocked.Clear();
                shortage = null;
            }
            stretches.AddRange(supply.Stretches.Select(s => s with { From = hours + s.From, To = hours + s.To }));
            events.AddRange(supply.Events.Where(e => e.Event is not GoalReached).Select(e => e with { Hours = hours + e.Hours }));
            world = supply.End with
            {
                Journal = world.Journal, JournalCounts = world.JournalCounts, Statistics = world.Statistics, Found = world.Found,
            };
            hours += supply.Hours;
        }

        bool TrainForTrap()
        {
            // A lucky run may use too few traps to unlock the next recipe
            // naturally. Only train when no remaining hunt is available.
            const string craft = "crafting";
            if (blocked.Count == 0 || !options.Loop.Suppliers.Contains(craft) || rates.SkillEntity(craft) is not { } entity) return false;
            var traps = blocked.Select(a => a.Now(world).TrapItemId).OfType<string>().ToHashSet(StringComparer.Ordinal);
            int current = ExperienceTable.SkillLevel(world.Xp.GetValueOrDefault(entity).Value);
            int next = rates.Rows(start, craft).Where(r => r.LevelRequired > current && r.LevelRequired <= ExperienceTable.SkillCap
                && r.Gives.Keys.Any(traps.Contains)).Select(r => r.LevelRequired).DefaultIfEmpty().Min();
            if (next == 0) return false;
            var target = new WorldGoal.Xp(entity, ExperienceTable.XpForLevel(next));
            var training = Supply(start, world, rates, target, options, sample, samples, leg, craft);
            if (!training.Reached || training.End.Xp.GetValueOrDefault(entity).Value < target.Total - 1e-6) return false;
            Include(training);
            blocked.Clear();
            leg++;
            return true;
        }

        while (goal.Target.Left(world) > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var pick = Next(goal, world, animals, blocked, found, options, out int unlock);
            int level = Level(world);
            bool training = pick is null;
            if (training)
            {
                var fastest = unlock == 0 ? null : animals.Where(a => a.Unlock <= level && !blocked.Contains(a) && a.Now(world).XpPerHour > 0)
                    .MaxBy(a => a.Now(world).XpPerHour);
                if (fastest is null)
                {
                    if (TrainForTrap()) continue;
                    return Finish(shortage ?? (unlock == 0 ? "No available animal can advance the remaining Hunting journal goal."
                        : $"Hunting {unlock} is required."));
                }
                pick = new Pick(fastest, null, 0);
            }
            var animal = pick!.Animal;
            string id = animal.Id;
            var entry = world.Journal.GetValueOrDefault(id, new JournalEntry(true, Flow.Zero));
            double xp = world.Xp.GetValueOrDefault(Entity).Value;
            int jl = MoreProgressReader.JournalLevel(entry.Xp.Value);
            var stats = animal.At(jl).Stats!;
            var trap = stats.TrapItem;
            if (trap is null && !stats.Trapless) { blocked.Add(animal); continue; }
            var stop = training ? new SimStop(StopKind.Level, unlock) : new SimStop(StopKind.Hours, SkillSim.MaxHours);
            var hunt = new HuntingSim((_, journal, _, _) => animal.At(journal).Stats!, xp, entry.Xp.Value,
                long.MaxValue / 4, 0, static item => item, species => goal.Book.Species[species], stop, unchecked(71237 + sample * 1000003 + leg * 10007))
            {
                JournalTarget = !training && goal.JournalLevel > 0 ? goal.JournalLevel : null,
                FindAny = pick.Find,
                Cancellation = cancel,
            };
            var result = hunt.WithTools(animal.Tools, static _ => { }, static item => item).Run();
            if (result.HitCap || result.Hours >= SkillSim.MaxHours) return Finish(Stuck.Limit);
            var needs = result.Spent.Where(t => options.Loop.IsFree?.Invoke(t.Key) != true).ToDictionary();
            if (trap is not null && options.Loop.IsFree?.Invoke(trap) != true)
                needs[trap] = Math.Max(1, hunt.RequiredTraps);
            var stock = new WorldGoal.Stock(needs);
            if (!stock.Ready(world))
            {
                var supplies = Supply(start, world, rates, stock, options, sample, samples, leg);
                if (!supplies.Reached)
                {
                    if (supplies.Events.LastOrDefault()?.Event is Stuck { Why: Stuck.Limit or Stuck.DateLimit } limit)
                        return Finish(limit.Why);
                    blocked.Add(animal);
                    var shortItem = needs.FirstOrDefault(t => world.Stock(t.Key) + 1e-9 < t.Value);
                    var name = goal.Data.Get("Item", shortItem.Key)?.DisplayName ?? shortItem.Key;
                    shortage = $"Cannot supply {shortItem.Value:N0} × {name} for {animal.Row.Name}.";
                    continue;
                }
                Include(supplies);
            }
            if (Math.Round(result.Hours * TimeSpan.TicksPerHour) >= DateTime.MaxValue.Ticks - world.Time.Ticks)
                return Finish(Stuck.DateLimit);
            double before = goal.Target.Read(world);
            world = Apply(world, id, entry, hunt.JournalXp, result, goal.Book, options.Loop);
            if (goal.Target.Units is { } units && goal.JournalLevel == 0)
            {
                // Training can incidentally find more than one new species.
                var hits = goal.Target.Measure == GuildMeasure.RareSpecies ? result.Occurrences.Keys : result.Gained.Keys;
                foreach (var hit in hits)
                    if (units.ContainsKey(goal.Target.Measure == GuildMeasure.RareSpecies ? HuntingGoal.SpeciesKey(hit) : HuntingGoal.ItemKey(hit)))
                        found.Add(hit);
            }
            int after = Level(world);
            var step = new HuntStep(entry.Xp.Value, hunt.JournalXp, jl, MoreProgressReader.JournalLevel(hunt.JournalXp),
                (int)result.Counters.GetValueOrDefault("Tracking steps"), (int)result.Counters.GetValueOrDefault("Trap attempts"),
                trap, hunt.RequiredTraps, hunt.Found, training);
            double credit = goal.Target.Read(world) - before;
            if (credit <= 0 && after <= level) return Finish("This hunt could not advance the journal goal.");
            string method = trap is null ? "Trapless" : goal.Data.Get("Item", trap)?.DisplayName ?? trap;
            stretches.Add(new WorldStretch(Key, id, $"{animal.Row.Name} · {method}", animal.Row.Variant, hours, hours + result.Hours, level, after,
                result.XpGained / result.Hours, result.Counters.GetValueOrDefault("Catches"), result.Gained, result.Spent, true)
            {
                Hunt = step, TaskProgress = credit,
            });
            foreach (var e in result.Log.Where(e => e.Kind == "level" && e.Id.StartsWith("level-", StringComparison.Ordinal)))
                if (int.TryParse(e.Id.AsSpan(6), out int next) && next <= ExperienceTable.SkillCap)
                    events.Add(new(hours + e.Hours, new LevelUp(Entity, next, []), ImmutableHashSet<WorldInput>.Empty));
            hours += result.Hours;
            leg++;
        }
        return Finish();
    }

    private static WorldRun Supply(WorldSnapshot start, WorldSnapshot w, IWorldRates rates, WorldGoal target,
        SearchOptions options, int sample, int samples, int leg, string key = ProductGoal.Inventory)
    {
        // Keep the other skills' rate context stable across simulated journal
        // changes. Inventory, currencies and actual skill levels still carry over.
        var basis = w with { Journal = start.Journal, JournalCounts = start.JournalCounts, Statistics = start.Statistics, Found = start.Found };
        var loop = options.Loop with { WholeActions = true, Suppliers = [.. options.Loop.Suppliers.Where(s => s != Key && s != key)] };
        IActivityPolicy policy = target is WorldGoal.Stock ? new ProductionPolicy() : new RunnablePolicy(loop.IsFree);
        if (options.Odds is null) return EventLoop.Run(basis, rates, key, target, policy, loop);
        var fork = options.Fork with { SupplyRolls = new LootRolls(sample, samples, Cursor: (long)(leg + 1) << 32) };
        return ForkLoop.Run(basis, rates, options.Odds, key, target, policy, loop, fork).Leaves.Single().Run;
    }

    private static WorldSnapshot Apply(WorldSnapshot w, string id, JournalEntry entry, double journalXp,
        SimResult result, HuntingBook book, LoopOptions options)
    {
        var bank = w.Bank.ToBuilder();
        var stats = w.Statistics.ToBuilder();
        var counts = w.JournalCounts;
        foreach (var (item, spent) in result.Spent)
            if (options.IsFree?.Invoke(item) != true) bank[item] = new Flow(Math.Max(0, w.Stock(item) - spent));
        foreach (var (item, qty) in result.Gained)
        {
            bank[item] = new Flow(bank.GetValueOrDefault(item).Value + qty);
            var key = HuntingGoal.ItemKey(item);
            double had = stats.GetValueOrDefault(key);
            stats[key] = had + qty;
            if (had < 1 && had + qty >= 1 && book.CollectableCounters.ContainsKey(key))
                counts = counts with { Collectables = counts.Collectables + 1 };
        }
        foreach (var (species, qty) in result.Occurrences)
            if (book.Species.ContainsKey(species))
            {
                var key = HuntingGoal.SpeciesKey(species);
                double had = stats.GetValueOrDefault(key);
                stats[key] = had + qty;
                if (had < 1 && had + qty >= 1) counts = counts with { RareSpecies = counts.RareSpecies + 1 };
            }
        var trapped = "MelvorBase:HuntingAnimalTrapped" + WorldSnapshot.StatisticKeySeparator + id;
        stats[trapped] = stats.GetValueOrDefault(trapped) + result.Counters.GetValueOrDefault("Catches");
        return w with
        {
            Time = w.Time.AddHours(result.Hours),
            Xp = w.Xp.SetItem(Entity, new Flow(w.Xp.GetValueOrDefault(Entity).Value + result.XpGained)),
            Bank = bank.ToImmutable(), JournalCounts = counts, Statistics = stats.ToImmutable(), Found = w.Found.Union(result.Gained.Keys),
            Journal = w.Journal.SetItem(id, entry with { Xp = new Flow(journalXp) }),
        };
    }
}
