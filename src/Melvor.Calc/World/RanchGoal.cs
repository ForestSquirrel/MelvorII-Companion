// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>Buy land, build or upgrade its enclosure, then buy the missing animals.</summary>
public sealed record HerdOrder(IReadOnlyList<HerdPurchase> Steps, Stuck? Blocked = null);

public sealed record HerdPurchase(string Land, string Label, IReadOnlyDictionary<string, double> Items,
    IReadOnlyDictionary<string, double> Currencies, string? Enclosure = null, string? Animal = null, int Count = 1)
    : LaneEvent(RanchLane.LaneId)
{
    public override EventKind Kind => EventKind.Decision;
    protected override int Step => 8;
}

/// <summary>Guild progress from live animals, independent of pasture yields.</summary>
public sealed record RanchGoal : WorldGoal
{
    public const string AliveStat = "MelvorBase:RanchingAnimalTimeSpentAliveStatistic";
    public string? AnimalName { get; }
    public Func<WorldSnapshot, PlanLists, HerdOrder>? Order { get; init; }
    private bool Petting => Work!.Measure == GuildMeasure.PetAnimals;

    public RanchGoal(GuildWork work, string? animalName = null)
    {
        Work = work;
        AnimalName = animalName;
    }

    // TickLifespan and DictionaryStatistic.AddValue add 1/60 to a double
    // once per animal. Multiplying the displayed hours by 60 can be off
    // by a tick at a tier boundary. The largest task takes 4.26M adds.
    private static long RequiredMinutes(double current, double target, CancellationToken cancel)
    {
        long count = 0;
        for (; current < target; current += 1d / 60)
        {
            if ((count & 0xFFFF) == 0) cancel.ThrowIfCancellationRequested();
            count++;
        }
        return count;
    }

    // Between two herd changes all matching animals contribute one
    // minute at each of their enclosure's boundaries. Credit the last
    // minute before death. A replacement starts on the next boundary.
    private DateTime? Advance(WorldSnapshot w, DateTime from, DateTime? through, ref long remaining)
    {
        long earned = 0;
        int perMinute = 0;
        var clocks = new List<(DateTime At, int Count)>();
        foreach (var land in w.Pastures.Values)
        {
            if (!land.Purchased || land.Enclosure is null || RanchLane.NextMinute(land, from) is not { } first) continue;
            int n = land.Animals.Count(a => a.Animal == Work!.Subject);
            if (n == 0) continue;
            clocks.Add((first, n));
            perMinute += n;
            if (through is { } end && end >= first)
                earned += (1 + (end.Ticks - first.Ticks) / TimeSpan.TicksPerMinute) * n;
        }
        if (perMinute == 0) return null;
        if (through is not null && earned < remaining)
        {
            remaining -= earned;
            return through;
        }
        long full = (remaining - 1) / perMinute;
        remaining -= full * perMinute;
        foreach (var (time, n) in clocks.OrderBy(c => c.At))
        {
            remaining = Math.Max(0, remaining - n);
            if (remaining == 0) return time.AddMinutes(full);
        }
        throw new InvalidOperationException("The selected animal has no minute boundary.");
    }

    public WorldRun Forecast(WorldSnapshot start, SavedSupplies supplies, CancellationToken cancel = default)
    {
        var task = Work!;
        if (Order is not null) return Setup(start, supplies);
        long left = Petting ? (long)Math.Ceiling(task.Left(start)) : RequiredMinutes(task.Read(start), task.Max, cancel);
        supplies = supplies.HerdForRun();
        var w = start;
        double t = 0, last = 0;
        string? shortage = null;
        var events = new List<TimedEvent>();
        var spans = new List<WorldStretch>();
        var empty = new Dictionary<string, double>();
        var none = new HashSet<WorldInput>();
        LaneView Now() => new(w, t, start.Time, true);
        void Wait()
        {
            if (last == t) return;
            string label = Petting ? "Wait for animals to ask for attention" : $"Wait for Ranching credit · {AnimalName}";
            spans.Add(new WorldStretch(task.Key, null, label, null, last, t, 0, 0, 0, 0, empty, empty, true)
                { SupplyItem = RanchLane.LaneId });
            last = t;
        }
        WorldRun Stop(string? why = null)
        {
            Wait();
            events.Add(new(t, why is null ? new GoalReached(Name) : new Stuck(why), none));
            return new(start, w, spans, events, why is null, t);
        }
        string Problem() => shortage ?? "Check Auto Buy and replacement costs.";
        var next = supplies.NextRanch(Now());
        while (left > 0)
        {
            cancel.ThrowIfCancellationRequested();
            if (Petting)
            {
                int ready = 0;
                bool later = false;
                foreach (var l in w.Pastures.Values)
                {
                    if (!l.Purchased || l.Enclosure is null) continue;
                    foreach (var a in l.Animals)
                    {
                        if (!a.WantsPets && later || !supplies.Pettable(w, l.Land, a)) continue;
                        if (a.WantsPets) ready++;
                        later |= a.WantsPetsAt is not null || a.DiesAt is not null && l.AutoBuy.Contains(a.Animal);
                    }
                }
                if (ready > 0)
                {
                    Wait();
                    int count = (int)Math.Min(ready, left);
                    var action = new AnimalsPetted(count);
                    var result = supplies.FireRanch(action, Now(), out var receipt);
                    if (receipt is null) return Stop("Check which animals are asking for attention.");
                    w = result.World;
                    events.Add(new(t, action, result.Touched) { Supply = receipt with { TaskProgress = count } });
                    left -= count;
                    if (left == 0) break;
                    next = supplies.NextRanch(Now());
                }
                else if (!later) return Stop($"Keep animals that request petting in an active enclosure. {Problem()}");
            }

            if (!Petting)
            {
                var view = Now();
                var end = Advance(w, view.TimeAt(t), next is { } due ? view.TimeAt(due.At) : null, ref left);
                if (end is null) return Stop($"Keep {AnimalName} in an active enclosure. {Problem()}");
                if (left == 0 && (next is null || end < view.TimeAt(next.Value.At)))
                {
                    t = view.HoursAt(end.Value);
                    break;
                }
            }
            if (next is null) return Stop("No active pasture timer can advance this task.");
            t = next.Value.At;
            // Pay for all events at this instant before asking the player
            // to pet animals or showing the saved supplies they will need.
            do
            {
                var e = next.Value.Event;
                if (e is AnimalDied { Rebought: false } death &&
                    (Petting ? supplies.Pettable(w, death.Land, w.Pastures[death.Land].Animals[death.Index])
                             : death.Animal == task.Subject))
                    shortage ??= supplies.ReplacementProblem(w, death);
                var outcome = supplies.FireRanch(e, Now(), out var change);
                w = outcome.World;
                events.Add(new(t, e, outcome.Touched) { Supply = change });
                next = supplies.NextRanch(Now());
            }
            while (next is { } same && same.At <= t + 1e-12);
        }
        return Stop();
    }

    private WorldRun Setup(WorldSnapshot start, SavedSupplies supplies)
    {
        var w = start;
        var events = new List<TimedEvent>();
        WorldRun Finish(Stuck? failure = null)
        {
            events.Add(new(0, failure is null ? new GoalReached(Name) : failure, new HashSet<WorldInput>()));
            return new(start, w, [], events, failure is null, 0);
        }
        if (Work!.Left(w) <= 0) return Finish();
        var order = Order!(w, supplies.Lists);
        if (order.Blocked is { } blocked) return Finish(blocked);
        foreach (var step in order.Steps)
        {
            var outcome = supplies.FireRanch(step, new(w, 0, start.Time, true), out var change);
            if (change is null) return Finish(new Stuck($"Check the enclosure, available items and GP for this step. {step.Label}"));
            events.Add(new(0, step, outcome.Touched) { Supply = change });
            w = outcome.World;
        }
        return Finish();
    }
}
