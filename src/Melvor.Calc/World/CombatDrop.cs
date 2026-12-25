using System.Text.Json;
using Melvor.Core.Data;

namespace Melvor.Calc.World;

/// <summary>
/// Total of one item per enemy kill. The positive outcomes form a conditional CDF. A separate
/// success probability lets a rare table skip long runs of misses without stepping through kills.
/// </summary>
public sealed class CombatDrop
{
    private readonly double[] _cdf;
    private readonly int[] _stacks;
    public string Item { get; }
    public double Chance { get; }
    public double Mean { get; }
    public double Variance { get; }
    public bool FixedStack => _stacks.Length == 1;
    public bool Certain => FixedStack && Chance == 1;
    public int Min => _stacks[0];
    public int Max => _stacks[^1];
    private readonly int _stride;
    internal IReadOnlyList<(int Stack, double P)> Outcomes { get; }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, LootWait?> _waits = new();

    internal CombatDrop(string item, IEnumerable<(int Amount, double Probability)> outcomes)
    {
        Item = item;
        var positive = outcomes.Where(x => x.Amount > 0 && x.Probability > 0).OrderBy(x => x.Amount).ToList();
        double total = positive.Sum(x => x.Probability);
        if (!(total > 0)) throw new ArgumentException("A loot table needs a positive stack.", nameof(outcomes));
        Chance = total >= 1 - 1e-12 ? 1 : total;
        double cumulative = 0;
        _stacks = positive.Select(x => x.Amount).ToArray();
        int first = Chance == 1 ? Min : 0;
        foreach (int stack in _stacks)
        {
            int diff = stack - first;
            while (diff > 0) (_stride, diff) = (diff, _stride % diff);
        }
        Outcomes = positive.Select(x => (x.Amount, x.Probability / total)).ToArray();
        _cdf = positive.Select(x => (cumulative += x.Probability) / total).ToArray();
        Mean = Chance * positive.Sum(x => x.Probability * x.Amount) / total;
        Variance = (1 - Chance) * Mean * Mean + Chance * positive.Sum(x => x.Probability * (x.Amount - Mean) * (x.Amount - Mean)) / total;
    }

    /// <summary>Stack size on a successful kill at uniform draw u in [0,1).</summary>
    internal int Stack(double u)
    {
        if (FixedStack) return Max;
        int i = Array.BinarySearch(_cdf, u);
        return _stacks[Math.Min(i >= 0 ? i + 1 : ~i, _stacks.Length - 1)];
    }

    internal LootWait? Wait(int need) => _waits.GetOrAdd(need, target => LootWait.Build(this, target));

    // Keep an approximated block on the same grid as an actual sum of stacks. With
    // guaranteed 3 or 9 per kill, for example, five kills can pay 15, 21, 27, ... 45.
    internal double Block(double kills, double estimate)
    {
        double low = Chance == 1 ? kills * Min : 0;
        if (_stride == 0) return low;
        return Math.Clamp(low + _stride * Math.Round((estimate - low) / _stride), low, kills * Max);
    }

    internal static CombatDrop? For(GameData data, string enemy, string item, CombatChances chances)
    {
        if (!chances.DropsLoot || data.Get("Enemy", enemy) is not { } e ||
            !e.Json.TryGetProperty("Drops", out var drops) || drops.ValueKind != JsonValueKind.Object) return null;
        bool bury = data.Get("Item", item)?.Json is { } def && def.TryGetProperty("Capabilities", out var c)
            && c.ValueKind == JsonValueKind.Object && c.TryGetProperty("MelvorBase:Bury", out _);
        return Read(drops, item, chances.ItemDouble, bury ? chances.BuryDouble : 0);
    }

    // CombatLootComponent.ProvideDrops. Rows in one table are mutually exclusive. Different
    // tables roll independently and the same item can also be fixed. Apply the one shared double
    // to the sum only after combining the stacks (each with its own buriable roll).
    internal static CombatDrop? Read(JsonElement drops, string item, double itemDouble, double buryDouble)
    {
        var sum = new Dictionary<int, double> { [0] = 1 };
        static void Add(Dictionary<int, double> dist, int q, double p)
        {
            if (p > 0) dist[q] = dist.GetValueOrDefault(q) + p;
        }
        void Range(Dictionary<int, double> dist, JsonElement row, double weight)
        {
            int min = Math.Max(0, (int)ActionCtx.Num(row, "MinQuantity"));
            int max = Math.Max(min, (int)ActionCtx.Num(row, "MaxQuantity"));
            double probability = weight / (max - min + 1);
            for (int q = min; q <= max; q++)
            {
                Add(dist, q, probability * (1 - buryDouble));
                Add(dist, q * 2, probability * buryDouble);
            }
        }
        void Combine(Dictionary<int, double> roll)
        {
            if (roll.Count == 0) return;
            Add(roll, 0, 1 - roll.Values.Sum());
            var next = new Dictionary<int, double>();
            foreach (var (a, pa) in sum)
                foreach (var (b, pb) in roll)
                    Add(next, a + b, pa * pb);
            sum = next;
        }

        if (drops.TryGetProperty("FixedItems", out var fixedItems))
            foreach (var row in fixedItems.EnumerateArray())
                if (ActionCtx.Str(row, "Item") == item)
                {
                    var roll = new Dictionary<int, double>();
                    Range(roll, row, 1);
                    Combine(roll);
                }
        if (drops.TryGetProperty("ItemTables", out var tables))
            foreach (var table in tables.EnumerateArray())
            {
                double chance = Math.Clamp(ActionCtx.Num(table, "Chance"), 0, 1);
                if (chance == 0 || !table.TryGetProperty("Table", out var rows)) continue;
                double total = rows.EnumerateArray().Sum(x => ActionCtx.Num(x, "Weight"));
                if (!(total > 0)) continue;
                var roll = new Dictionary<int, double>();
                foreach (var row in rows.EnumerateArray())
                    if (ActionCtx.Str(row, "Item") == item)
                        Range(roll, row, chance * ActionCtx.Num(row, "Weight") / total);
                Combine(roll);
            }
        var result = new Dictionary<int, double>();
        foreach (var (q, p) in sum)
            if (q > 0)
            {
                Add(result, q, p * (1 - itemDouble));
                Add(result, q * 2, p * itemDouble);
            }
        return result.Count == 0 ? null : new CombatDrop(item, result.Select(x => (x.Key, x.Value)));
    }
}
