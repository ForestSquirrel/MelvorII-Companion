using Melvor.Host;
using Xunit.Abstractions;

namespace Melvor.Core.Tests;

public class FoodTests(ITestOutputHelper output)
{
    private static Lookups Lk => new(TestEnv.Data, TestEnv.Index);

    private static (FoodView View, SaveWatcher Watch) Setup()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var watch = new SaveWatcher(() => TestEnv.NewestSave, TimeSpan.FromHours(1));
        watch.Poll();
        var calc = new CalcView(lk, watch);
        var items = new ItemView(lk, watch) { Calc = calc };
        items.Unlocks = new Unlocks(lk, watch);
        var combat = new CombatView(lk, new EnemyView(lk, items), watch);
        return (new FoodView(lk, watch) { Calc = calc, Combat = combat, Items = items }, watch);
    }

    // Each food's HP/h is its HP over its chain hours, and its chain (raw materials first, the food last) adds up to
    // those hours: every step's own hours for what one food takes of it.
    [SaveFact]
    public void Food_chains_add_up_to_their_hours_and_end_in_the_food()
    {
        var (view, watch) = Setup();
        try
        {
            var rows = view.Get().Rows;
            Assert.NotEmpty(rows);
            var made = rows.Where(r => r.UnitHours is > 0).OrderByDescending(r => r.HpPerHour).ToList();
            Assert.NotEmpty(made);
            foreach (var r in made.Take(15))
                output.WriteLine($"{r.Item.Name}: {r.Hp:0.#} HP, {r.UnitHours * 3600:0.##} s, {r.HpPerHour:0} HP/h — "
                    + string.Join(" → ", r.Chain.Select(s => $"{s.Quantity:0.##}× {s.Item.Name} ({s.Group}: {s.Action})")));
            output.WriteLine($"No time: {string.Join(", ", rows.Where(r => r.UnitHours == 0).Select(r => r.Item.Name))}; can't make: {rows.Count(r => r.UnitHours is null)} of {rows.Count}");
            foreach (var r in made)
            {
                Assert.Equal(r.Hp / r.UnitHours!.Value, r.HpPerHour!.Value, 6);
                Assert.Equal(r.Item.Id, r.Chain[^1].Item.Id);
                Assert.Equal(r.UnitHours.Value, r.Chain.Sum(s => s.Hours), 1e-6 * r.UnitHours.Value);
            }
            // Cooking needs its raw ingredient first: some food's chain has more than one step.
            Assert.Contains(made, r => r.Chain.Count > 1);
        }
        finally { watch.Dispose(); }
    }

    // From the bank: a batch never takes more of an item than the bank holds, and its HP/h is its HP over its processing time.
    [SaveFact]
    public void Bank_batches_fit_in_the_bank()
    {
        var (view, watch) = Setup();
        try
        {
            var rows = view.Get().Rows;
            Assert.All(rows, r => Assert.NotNull(r.Bank));
            foreach (var r in rows.Where(r => r.Bank!.CanMake > 0 || r.Bank.InBank > 0).OrderByDescending(r => r.Bank!.CanMake * r.Hp))
                output.WriteLine($"{r.Item.Name}: in bank {r.Bank!.InBank}, can make {r.Bank.CanMake} in {r.Bank.Hours:0.##} h ({r.Bank.HpPerHour:0} HP/h), "
                    + $"limited by {r.Bank.LimitedBy?.Name}; uses {string.Join(", ", r.Bank.Uses.Select(u => $"{u.Quantity:0.#}/{u.InBank} {u.Item.Name}"))}");
            foreach (var r in rows.Select(r => r.Bank!).Where(b => b.CanMake > 0))
            {
                Assert.All(r.Uses, u => Assert.True(u.Quantity <= u.InBank + 1e-6, $"{u.Item.Name}: {u.Quantity} > {u.InBank}"));
                Assert.NotEmpty(r.Uses);
            }
        }
        finally { watch.Dispose(); }
    }

    // From bank, crafting only: nothing planted or ranched, so never more than with them, no seeds used, and it fits the bank.
    [SaveFact]
    public void Bank_crafting_only_plants_nothing()
    {
        var (view, watch) = Setup();
        try
        {
            var rows = view.Get().Rows;
            Assert.All(rows, r => Assert.NotNull(r.BankCraft));
            foreach (var r in rows)
            {
                var all = r.Bank!;
                var craft = r.BankCraft!;
                Assert.Equal(all.InBank, craft.InBank);
                Assert.True(craft.CanMake <= all.CanMake, $"{r.Item.Name}: {craft.CanMake} > {all.CanMake}");
                Assert.All(craft.Uses, u => Assert.True(u.Quantity <= u.InBank + 1e-6, $"{u.Item.Name}: {u.Quantity} > {u.InBank}"));
                Assert.All(craft.Uses, u => Assert.DoesNotContain("Seed", u.Item.Id, StringComparison.Ordinal));
                if (craft.CanMake < all.CanMake)
                    output.WriteLine($"{r.Item.Name}: crafting only {craft.CanMake} (limited by {craft.LimitedBy?.Name}), with farming/ranching {all.CanMake}");
            }
        }
        finally { watch.Dispose(); }
    }

    // Sources: a source names a skill, a place without one, or one action; "fastest" takes the preset's source off.
    [Fact]
    public void Source_names_qualify_to_group_ids_and_way_keys()
    {
        Assert.Equal("MelvorBase:Cooking", FoodSources.Qualify("Cooking"));
        Assert.Equal("MelvorBase:Fishing", FoodSources.Qualify("MelvorBase:Fishing"));
        Assert.Equal("group:Shop", FoodSources.Qualify("Shop"));
        Assert.Equal("group:Openables", FoodSources.Qualify("group:Openables"));
        Assert.Equal("way:CookingRecipe|MelvorBase:Bread", FoodSources.Qualify("way:CookingRecipe|MelvorBase:Bread"));
        Assert.Equal("free", FoodSources.Qualify("free"));
        Assert.Equal("group:Shop > MelvorBase:Cooking", FoodSources.Qualify("Shop > Cooking"));
    }

    // The default config: "_" keys are comments, entries keep file order.
    [Fact]
    public void Default_config_parses_in_order_without_comments()
    {
        var entries = FoodSources.Parse("""{ "_about": ["x"], "Raw*": "Fishing", "RawBeef": "fastest", "Bread": "Shop > Cooking" }""");
        Assert.Equal([("Raw*", "Fishing"), ("RawBeef", "fastest"), ("Bread", "Shop > Cooking")], entries);
    }

    // Wildcards cover every item with the prefix; an exact item wins over one wherever it stands; "fastest" leaves it off.
    [GameDataFact]
    public void Default_list_expands_wildcards_and_exact_items_win()
    {
        var map = FoodSources.Expand(Lk, [("RawBeef", "fastest"), ("Raw*", "Fishing"), ("RawShrimp", "Shop")]);
        Assert.Equal("MelvorBase:Fishing", map["MelvorBase:RawSardine"]);
        Assert.Equal("group:Shop", map["MelvorBase:RawShrimp"]);
        Assert.False(map.ContainsKey("MelvorBase:RawBeef"));
        Assert.DoesNotContain(map.Keys, k => k.EndsWith('*'));

        // "@Ranching": every item Ranching gives; an exact item still wins.
        var ranch = FoodSources.Expand(Lk, [("@Ranching", "free"), ("Milk", "Thieving")]);
        Assert.Equal("free", ranch["MelvorBase:Egg"]);
        Assert.Equal("MelvorBase:Thieving", ranch["MelvorBase:Milk"]);
        Assert.DoesNotContain("MelvorBase:RawShrimp", ranch.Keys);

        var defaults = FoodSources.Defaults(Lk);
        Assert.Equal("group:Shop > MelvorBase:Cooking", defaults["MelvorBase:Bread"]);
        Assert.Equal("MelvorBase:Fishing", defaults["MelvorBase:RawShrimp"]);
        Assert.False(defaults.ContainsKey("MelvorBase:RawBeef"));
        Assert.False(defaults.ContainsKey("MelvorBase:RawChicken"));
        Assert.Equal("free", defaults["MelvorBase:BucketofWater"]);
        Assert.Equal("free", defaults["MelvorBase:Wine"]);
        // The Grain Mill isn't modelled: its products come from the bank only.
        Assert.Equal("none", defaults["MelvorBase:Flour"]);
        Assert.Equal("none", defaults["MelvorBase:Sugar"]);
        Assert.Equal("none", defaults["MelvorBase:Grain"]);
        // Whatever Cooking makes is cooked (the bases: bought first when the shop sells them).
        Assert.Equal("MelvorBase:Cooking", defaults["MelvorBase:BeefSandwich"]);
        Assert.Equal("MelvorBase:Cooking", defaults["MelvorBase:Shrimp"]);
        Assert.Equal("group:Shop > MelvorBase:Cooking", defaults["MelvorBase:SweetDough"]);
        // Crops are farmed, stolen only when they can't be.
        Assert.Equal("MelvorBase:Farming > MelvorBase:Thieving", defaults["MelvorBase:Onion"]);
        // Ranching's cooking ingredients come from Ranching; its other products aren't on the list.
        Assert.Equal("MelvorBase:Ranching", defaults["MelvorBase:Egg"]);
        Assert.Equal("MelvorBase:Ranching", defaults["MelvorBase:Milk"]);
        Assert.Equal("MelvorBase:Ranching", defaults["MelvorBase:Honey"]);
        Assert.False(defaults.ContainsKey("MelvorBase:Wool"));
        Assert.False(defaults.ContainsKey("MelvorBase:UncutRuby"));
    }

    // A player's list replaces the default one: items off it take their fastest way; no wildcards there.
    [GameDataFact]
    public void Player_list_replaces_the_defaults()
    {
        Assert.Equal(FoodSources.Defaults(Lk), FoodSources.Resolve(Lk, null));
        var map = FoodSources.Resolve(Lk, new Dictionary<string, string>
        {
            ["MelvorBase:RawShrimp"] = "Shop",
            ["Bread"] = FoodSources.Fastest,
            ["Raw*"] = "Fishing",
        });
        Assert.Equal(new Dictionary<string, string> { ["MelvorBase:RawShrimp"] = "group:Shop" }, map);
    }

    // Each source an item offers, once chosen, is the way the item takes, at the hours the option showed.
    [SaveFact]
    public void Chosen_sources_are_the_ways_taken()
    {
        var (view, watch) = Setup();
        try
        {
            var list = view.Get();
            var sources = list.Sources!;
            Assert.NotEmpty(sources);
            // Every item on the default list is a row, in a food's chain or not.
            Assert.All(FoodSources.Defaults(Lk).Keys, id => Assert.Contains(sources, s => s.Item.Id == id));
            foreach (var s in sources)
                output.WriteLine($"{s.Item.Name} (in {s.UsedBy}): preset {s.Preset ?? "fastest"}, used {s.UsedGroup}/{s.UsedName}{(s.Fallback ? " (fallback)" : "")} — "
                    + string.Join(", ", s.Options.Select(o => $"{(o.Way ? "  " : "")}{o.Label} {(o.UnitHours is { } h ? $"{h * 3600:0.##} s" : "n/a")}")));
            // Onion: farmed (Farming 5 on any save that can steal it).
            if (sources.FirstOrDefault(s => s.Item.Id == "MelvorBase:Onion") is { } onion && onion.Options.Any(o => o.Key == "MelvorBase:Farming" && o.UnitHours is not null))
                Assert.Equal("MelvorBase:Farming", onion.UsedGroup);
            // The bases: bought or cooked whenever either has a way (Flour, Sugar, Grain come from the bank); else their
            // fastest way, flagged as a fallback.
            foreach (var id in new[] { "MelvorBase:Bread", "MelvorBase:SweetDough", "MelvorBase:CakeBase", "MelvorBase:SushiBase" })
                if (sources.FirstOrDefault(s => s.Item.Id == id) is { } b)
                {
                    bool can = b.Options.Any(o => o.Key is "MelvorBase:Cooking" or "group:Shop" && o.UnitHours is not null);
                    Assert.Equal(!can, b.Fallback);
                    if (can) Assert.Contains(b.UsedGroup, new[] { "group:Shop", "MelvorBase:Cooking" });
                }
            // From the bank, "none" items are the bank's stock: the bank's flour is baked into bread, and never overspent.
            var bankRows = list.Rows.Where(r => r.Bank is { CanMake: > 0 }).ToList();
            if (watch.Bank.GetValueOrDefault("MelvorBase:Flour") > 0 && bankRows.Any(r => r.Bank!.LimitedBy?.Id != "MelvorBase:Bread"))
                Assert.Contains(bankRows, r => r.Bank!.Uses.Any(u => u.Item.Id == "MelvorBase:Flour"));
            Assert.All(bankRows.SelectMany(r => r.Bank!.Uses), u => Assert.True(u.Quantity <= u.InBank + 1e-6, u.Item.Name));
            // "none": the item comes from the bank: no time in a chain, and From bank never takes more than the stock.
            var milk = view.Get(new Dictionary<string, string> { ["MelvorBase:Milk"] = "none" });
            var milkRow = milk.Sources!.Single(s => s.Item.Id == "MelvorBase:Milk");
            Assert.Equal("none", milkRow.UsedGroup);
            Assert.Equal(0, milkRow.UnitHours);
            Assert.False(milkRow.Fallback);
            Assert.All(milk.Rows.SelectMany(r => r.Chain).Where(c => c.Item.Id == "MelvorBase:Milk"), c => Assert.Equal(0, c.Hours));
            Assert.All(milk.Rows.Where(r => r.Bank is { CanMake: > 0 }), r =>
                Assert.All(r.Bank!.Uses.Where(u => u.Item.Id == "MelvorBase:Milk"), u => Assert.True(u.Quantity <= u.InBank + 1e-6)));
            // Free items take no time and are never taken from the bank.
            foreach (var free in sources.Where(s => s.Choice == "free"))
            {
                Assert.Equal("free", free.UsedGroup);
                Assert.Equal(0, free.UnitHours);
            }
            Assert.Contains(sources, s => s.Item.Id == "MelvorBase:BucketofWater" && s.UsedGroup == "free");
            Assert.All(list.Rows.Where(r => r.Bank is not null).SelectMany(r => r.Bank!.Uses), u => Assert.NotEqual("MelvorBase:BucketofWater", u.Item.Id));
            // Fish come from Fishing (or their fastest way when Fishing doesn't give them at this save's levels).
            Assert.All(sources.Where(s => s.Choice == "MelvorBase:Fishing" && s.Used is not null && !s.Fallback), s => Assert.Equal("MelvorBase:Fishing", s.UsedGroup));

            // Pick every available skill-level option of the first item that has two, and check it is taken.
            var item = sources.First(s => s.Options.Count(o => !o.Way && o.Key != "free" && o.UnitHours is not null) >= 2);
            foreach (var o in item.Options.Where(o => !o.Way && o.UnitHours is not null))
            {
                var again = view.Get(new Dictionary<string, string> { [item.Item.Id] = o.Key }).Sources!.Single(s => s.Item.Id == item.Item.Id);
                Assert.Equal(o.Key, again.Choice);
                Assert.False(again.Fallback);
                Assert.Equal(o.Key, again.UsedGroup);
                Assert.Equal(again.Options.Single(x => x.Key == o.Key).UnitHours!.Value, again.UnitHours!.Value, 9);
            }
        }
        finally { watch.Dispose(); }
    }

    // Quick toggles: Ranching free / Farming not available change the Full chain for what comes from those skills only,
    // and From bank not at all.
    [SaveFact]
    public void Quick_toggles_change_the_full_chain_only()
    {
        var (view, watch) = Setup();
        try
        {
            var plain = view.Get();
            var toggled = view.Get(null, new Dictionary<string, string> { ["Ranching"] = "free", ["MelvorBase:Farming"] = "none" });
            var src = toggled.Sources!.ToDictionary(s => s.Item.Id);
            foreach (var s in toggled.Sources!.Where(s => s.Toggled is not null))
                output.WriteLine($"{s.Item.Name}: {s.Toggled} → {s.UsedGroup}");
            foreach (var id in new[] { "MelvorBase:Egg", "MelvorBase:Milk" })
                if (src.TryGetValue(id, out var r)) { Assert.Equal("Ranching", r.Toggled); Assert.Equal("free", r.UsedGroup); }
            if (src.TryGetValue("MelvorBase:Onion", out var onion)) { Assert.Equal("Farming", onion.Toggled); Assert.Equal("none", onion.UsedGroup); }
            // Not from those skills on the list: untouched.
            foreach (var id in new[] { "MelvorBase:RawBeef", "MelvorBase:OakLog", "MelvorBase:Flour" })
                if (src.TryGetValue(id, out var r)) Assert.Null(r.Toggled);
            // From bank is the list's.
            var bankBefore = plain.Rows.ToDictionary(r => r.Item.Id, r => r.Bank);
            Assert.All(toggled.Rows, r => Assert.Equal(bankBefore[r.Item.Id]?.CanMake, r.Bank?.CanMake));
            // Free Ranching only makes chains quicker.
            var before = plain.Rows.Where(r => r.UnitHours is not null).ToDictionary(r => r.Item.Id, r => r.UnitHours!.Value);
            var onlyRanch = view.Get(null, new Dictionary<string, string> { ["Ranching"] = "free" });
            Assert.All(onlyRanch.Rows.Where(r => r.UnitHours is not null && before.ContainsKey(r.Item.Id)),
                r => Assert.True(r.UnitHours!.Value <= before[r.Item.Id] + 1e-9, r.Item.Name));
        }
        finally { watch.Dispose(); }
    }

    // Ranching is rated as the Planner has it: the save's pastures together (each kind with its care, times its count),
    // so an Egg takes 1 / (eggs per hour from every pasture), not one chicken's time.
    [SaveFact]
    public void Ranching_items_come_from_the_save_pastures()
    {
        var (view, watch) = Setup();
        try
        {
            var lk = Lk;
            var calc = new CalcView(lk, watch);
            var pastures = RanchPastures.GivesPerHour(calc, watch.Current, calc.State);
            foreach (var (id, ph) in pastures.OrderBy(kv => kv.Key))
                output.WriteLine($"{lk.NameOf("Item", id)}: {ph:0.##}/h from the pastures → {3600 / ph:0.#} s each");
            var sources = view.Get().Sources!.ToDictionary(s => s.Item.Id);
            foreach (var id in new[] { "MelvorBase:Egg", "MelvorBase:Milk", "MelvorBase:Honey" })
            {
                if (!sources.TryGetValue(id, out var s)) continue;
                output.WriteLine($"{s.Item.Name}: {s.UsedGroup}/{s.UsedName} {s.UnitHours * 3600:0.#} s");
                if (pastures.GetValueOrDefault(id) is > 0 and var ph)
                {
                    Assert.Equal("MelvorBase:Ranching", s.UsedGroup);
                    Assert.Equal("your pastures", s.UsedName);
                    Assert.Equal(1 / ph, s.UnitHours!.Value, 9);
                }
                else Assert.NotEqual("MelvorBase:Ranching", s.UsedGroup); // no pasture gives it: no Ranching way
            }
        }
        finally { watch.Dispose(); }
    }
}
