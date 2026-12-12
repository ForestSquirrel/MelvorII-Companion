using Melvor.Host;
using Xunit.Abstractions;

namespace Melvor.Core.Tests;

public class FoodTests(ITestOutputHelper output)
{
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

    // Sources: a source names a skill, a place without one, or one action; "fastest" takes the preset's source off.
    [Fact]
    public void Source_names_qualify_to_group_ids_and_way_keys()
    {
        Assert.Equal("MelvorBase:Cooking", FoodSources.Qualify("Cooking"));
        Assert.Equal("MelvorBase:Fishing", FoodSources.Qualify("MelvorBase:Fishing"));
        Assert.Equal("group:Shop", FoodSources.Qualify("Shop"));
        Assert.Equal("group:Openables", FoodSources.Qualify("group:Openables"));
        Assert.Equal("way:CookingRecipe|MelvorBase:Bread", FoodSources.Qualify("way:CookingRecipe|MelvorBase:Bread"));
    }

    [GameDataFact]
    public void User_choices_go_over_the_preset()
    {
        var preset = FoodSources.Defaults(TestEnv.Data);
        Assert.Equal("MelvorBase:Cooking", preset["MelvorBase:Bread"]);
        var map = FoodSources.Resolve(TestEnv.Data, new Dictionary<string, string>
        {
            ["MelvorBase:Bread"] = FoodSources.Fastest,
            ["MelvorBase:Raw_Shrimp"] = "Shop",
        });
        Assert.False(map.ContainsKey("MelvorBase:Bread"));
        Assert.Equal("group:Shop", map["MelvorBase:Raw_Shrimp"]);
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
            foreach (var s in sources.Take(20))
                output.WriteLine($"{s.Item.Name} (in {s.UsedBy}): preset {s.Preset ?? "fastest"}, used {s.UsedGroup}/{s.UsedName}{(s.Fallback ? " (fallback)" : "")} — "
                    + string.Join(", ", s.Options.Select(o => $"{(o.Way ? "  " : "")}{o.Label} {(o.UnitHours is { } h ? $"{h * 3600:0.##} s" : "n/a")}")));
            var bread = sources.FirstOrDefault(s => s.Item.Id == "MelvorBase:Bread");
            if (bread is not null && !bread.Fallback)
                Assert.Equal("MelvorBase:Cooking", bread.UsedGroup);

            // Pick every available skill-level option of the first item that has two, and check it is taken.
            var item = sources.First(s => s.Options.Count(o => !o.Way && o.UnitHours is not null) >= 2);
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
}
