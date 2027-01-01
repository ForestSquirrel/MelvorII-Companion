// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Melvor.Host;
using Melvor.Core.Cache;
using Melvor.Core.Data;
using Melvor.Core.Extraction;
using Melvor.Core.Index;

// Headless developer CLI. Usage:
//   melvor-cli extract  <gameDir> <cacheDir> [--no-icons]
//   melvor-cli patterns <dataDir> [targetType]      (edge patterns, optionally only those hitting targetType)
//   melvor-cli index    <dataDir>                   (build reverse index, print summary + unclassified)
//   melvor-cli item     <dataDir> <itemId>          (sources/uses of one item)
//   melvor-cli save     [save.sav]                  (header + entity/component tree)
//   melvor-cli serve    <gameDir> <cacheDir> [save|dir] (run the local API host for UI development)
var cmd = args.FirstOrDefault();
var sw = Stopwatch.StartNew();
switch (cmd)
{
    case "diagnose":
    {
        if (args.Length is not (4 or 6) || args[2] != "--key" || (args.Length == 6 && args[4] is not ("--show" or "--replay")))
        {
            Console.Error.WriteLine("diagnose <report.zip> --key <private.pem> [--show <file> | --replay <cacheDir>]");
            return 1;
        }
        try
        {
            using var key = RSA.Create();
            key.ImportFromPem(File.ReadAllText(args[3]));
            using var input = File.OpenRead(args[1]);
            var files = DiagnosticReplay.Read(input, key);
            if (args.Length == 4)
                foreach (var (name, bytes) in files) Console.WriteLine($"{name} ({bytes.Length} bytes)");
            else if (args[4] == "--show")
            {
                if (!files.TryGetValue(args[5], out var content)) throw new InvalidDataException("Attachment missing.");
                var text = args[5] == "save.bin" ? Convert.ToBase64String(content) : Encoding.UTF8.GetString(content);
                Console.WriteLine(SafeText(text));
            }
            else
            {
                var result = DiagnosticReplay.ReplayCalculation(files, new GameCache(args[5]));
                if (files.TryGetValue("result.json", out var original))
                {
                    using var doc = JsonDocument.Parse(original);
                    if (doc.RootElement.TryGetProperty(result is PlanResultDto ? "totalHours" : "bestHours", out var hours))
                        Console.WriteLine($"Reported plan hours {hours.GetDouble():F4}");
                }
                if (result is PlanResultDto stable)
                    Console.WriteLine($"Planner (Stable) replay hours {stable.TotalHours:F4}, {stable.Steps.Count} steps");
                else if (result is WorldPlanResultDto beta)
                    Console.WriteLine($"Planner v2 (Beta) replay hours {beta.BestHours:F4}, reached {beta.Reached}, {beta.Rollouts} rollouts in {beta.SearchMs:F0} ms");
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Cannot read or replay report. {SafeText(ex.Message)}");
            return 1;
        }
        break;

        static string SafeText(string text) => new(text.Where(c => !char.IsControl(c) || c is '\n' or '\t').ToArray());
    }
    case "extract":
    {
        var cache = new GameCache(args[2]);
        var (status, lk) = cache.EnsureUpToDate(args[1], icons: !args.Contains("--no-icons"));
        Console.WriteLine($"{status}: game {lk.GameVersion}, cache {cache.Root} ({sw.ElapsedMilliseconds} ms)");
        break;
    }
    case "patterns":
    {
        using var data = GameData.LoadDirectory(args[1]);
        var (edges, _) = EdgeDiscovery.Discover(data);
        string? only = args.ElementAtOrDefault(2);
        var groups = edges.Where(e => only is null || e.TargetTypes.Contains(only))
            .GroupBy(e => e.Pattern).OrderBy(g => g.Key, StringComparer.Ordinal);
        foreach (var g in groups)
            Console.WriteLine($"{g.Count(),6}  {g.Key}  -> {string.Join(",", g.SelectMany(e => e.TargetTypes).Distinct())}");
        break;
    }
    case "index":
    {
        using var data = GameData.LoadDirectory(args[1]);
        var index = ReverseIndex.Build(data);
        Console.WriteLine($"objects {data.AllObjects.Count()}, edges {index.Edges.Count}, classified {index.Edges.Count(e => e.Role != EdgeRole.Unclassified)}, built in {sw.ElapsedMilliseconds} ms");
        Console.WriteLine($"production cycles: {index.Cycles.Count} (largest {index.Cycles.Select(c => c.Count).DefaultIfEmpty(0).Max()})");
        foreach (var c in index.Cycles)
            Console.WriteLine($"  cycle[{c.Count}]: {string.Join(" ", c.Take(12))}{(c.Count > 12 ? " …" : "")}");
        var unclassified = index.UnclassifiedItemPatterns();
        Console.WriteLine($"unclassified patterns pointing at Item: {unclassified.Count}");
        foreach (var p in unclassified) Console.WriteLine("  " + p);
        break;
    }
    case "item":
    {
        using var data = GameData.LoadDirectory(args[1]);
        var index = ReverseIndex.Build(data);
        string id = GameData.Qualify("MelvorBase", args[2]);
        Console.WriteLine($"== {id}  cycle group: {index.CycleGroupOf(id)?.ToString() ?? "-"}");
        Console.WriteLine("-- sources");
        foreach (var e in index.SourcesOf(id)) Console.WriteLine("  " + e);
        Console.WriteLine("-- uses");
        foreach (var e in index.UsesOf(id)) Console.WriteLine("  " + e);
        break;
    }
    case "tree":
    {
        // melvor-cli tree <dataDir> <itemId> [qty] [save.sav]
        using var data = GameData.LoadDirectory(args[1]);
        var index = ReverseIndex.Build(data);
        var skills = new Melvor.Core.Data.Skills(data, index);
        string id = GameData.Qualify("MelvorBase", args[2]);
        double qty = args.Length > 3 ? double.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture) : 1;
        IReadOnlyDictionary<string, long>? owned = args.Length > 4
            ? Melvor.Core.Saves.BankReader.ReadBank(Melvor.Core.Saves.SaveFile.Load(args[4])) : null;
        var root = AcquisitionTree.Build(index, id, qty, new TreeOptions { Owned = owned, IsUnavailable = skills.IsUnregistered });
        int count = 0;
        void Print(TreeNode n, string indent)
        {
            count++;
            string name(string type, string oid) => data.Get(type, oid)?.DisplayName ?? oid;
            string line = n.Kind switch
            {
                TreeNodeKind.Item => $"{name(n.Type, n.Id)} x{n.Quantity:0.##}{(n.Owned is { } o ? $" (own {o})" : "")}{(n.Satisfied ? " ✓" : "")}",
                TreeNodeKind.Action => $"[{n.Type}] {name(n.Type, n.Id)} ×{n.Times:0.##}{(n.Approximate ? " ≈" : "")}",
                TreeNodeKind.Cycle => $"↻ cycle → {name(n.Type, n.Id)}",
                TreeNodeKind.SeeAbove => $"↑ see above: {name(n.Type, n.Id)}",
                _ => $"… {(n.Hidden > 0 ? $"+{n.Hidden} " : "")}{n.Reason}",
            };
            Console.WriteLine(indent + line);
            foreach (var c in n.Children) Print(c, indent + "  ");
        }
        Print(root, "");
        Console.WriteLine($"({count} nodes, {sw.ElapsedMilliseconds} ms)");
        break;
    }
    case "where":
    {
        // melvor-cli where <dataDir> <itemId>: location paths of every source
        using var data = GameData.LoadDirectory(args[1]);
        var index = ReverseIndex.Build(data);
        var skills = new Melvor.Core.Data.Skills(data, index);
        var loc = new Melvor.Core.Data.Locations(data, index, skills);
        foreach (var e in index.SourcesOf(GameData.Qualify("MelvorBase", args[2])))
            foreach (var path in loc.PathsOf(e.SourceType, e.SourceId))
                Console.WriteLine($"  [{e.Role}] {string.Join(" › ", path)}");
        break;
    }
    case "effects":
    {
        // melvor-cli effects <dataDir> [itemId]: render equipment bonuses + enemy passives
        using var data = GameData.LoadDirectory(args[1]);
        var fx = new Melvor.Core.Data.EffectText(data, data.PackageRoots);
        var lines = new List<(string Owner, Melvor.Core.Data.EffectLine Line)>();
        foreach (var item in data.OfType("Item"))
            if (item.Json.TryGetProperty("Capabilities", out var caps) && caps.TryGetProperty("MelvorBase:Equipment", out var eq)
                && eq.TryGetProperty("Bonuses", out var b))
                lines.AddRange(fx.Bonuses(b).Select(l => (item.Id, l)));
        foreach (var p in data.OfType("CombatPassive"))
            if (p.Json.TryGetProperty("Modifiers", out var m)) lines.AddRange(fx.Bonuses(m).Select(l => (p.Id, l)));
        string? only = args.ElementAtOrDefault(2) is { } x ? GameData.Qualify("MelvorBase", x) : null;
        foreach (var (o, l) in lines.Where(t => only is null || t.Owner == only).Take(only is null ? 25 : 100)) Console.WriteLine($"{o}: {l}");
        if (args.Contains("--refs"))
            foreach (var r in lines.SelectMany(t => t.Line.Refs).DistinctBy(r => r.Id))
                Console.WriteLine($"  [{r.Name}{(r.Positive ? " +" : "")}] {r.Description}");
        Console.WriteLine($"{lines.Count} lines; fallback-looking (contains ': +' or ': -' from no template): {lines.Count(t => t.Line.Text.Contains(": +") || t.Line.Text.Contains(": -"))}");
        break;
    }
    case "wc":
    {
        // melvor-cli wc <dataDir> [save.sav]: woodcutting rates with the save's modifiers
        using var data = GameData.LoadDirectory(args[1]);
        var index = ReverseIndex.Build(data);
        var skills = new Melvor.Core.Data.Skills(data, index);
        var save = args.Length > 2 ? Melvor.Core.Saves.SaveFile.Load(args[2]) : null;
        var mods = Melvor.Core.Modifiers.PlayerModifiers.Build(data, save);
        int level = save is null ? 99 : Melvor.Core.Saves.ExperienceTable.SkillLevel(
            Melvor.Core.Saves.ProgressReader.ReadExperience(save).GetValueOrDefault(Melvor.Calc.Woodcutting.Entity));
        Console.WriteLine($"Woodcutting level {level}; modifier entries {mods.Entries.Count}; not read yet: {string.Join(", ", mods.NotYetRead)}");
        foreach (var g in mods.Guild)
            Console.WriteLine($"  guild {Melvor.Core.Data.Skills.Name(g.Skill),-14} points {g.PointsMin}-{g.PointsMax}/{g.TotalPoints} rank {data.Get("MasteryGuildRank", g.RankMin ?? "")?.DisplayName}{(g.RankMin != g.RankMax ? " .. " + data.Get("MasteryGuildRank", g.RankMax ?? "")?.DisplayName : "")} (done {g.TasksDone}, unknown {g.TasksUnknown}: {string.Join(",", g.UnknownConditions)})");
        foreach (var n in mods.Notes) Console.WriteLine("  note: " + n);
        foreach (var r in Melvor.Calc.Woodcutting.All(data, skills, mods, level))
            Console.WriteLine($"{(r.Unlocked ? " " : "x")} {r.Name,-22} lvl {r.LevelRequired,3}  int {r.IntervalMs,5}ms  hp {r.MaxHealth,3}  hits {r.HitsPerCut,6:0.00}  logs/h {r.LogsPerHour,8:0.0}  xp/h {r.XpPerHour,9:0}");
        var first = Melvor.Calc.Woodcutting.All(data, skills, mods, level).Last(r => r.Unlocked);
        Console.WriteLine($"-- breakdown: {first.Name}");
        foreach (var b in first.Breakdown)
        {
            Console.WriteLine($"  {b.Name} = {b.Value:0.###}   [{b.Formula}]");
            foreach (var part in b.Parts.Where(p => p.Counted.Count + p.Skipped.Count > 0))
            {
                Console.WriteLine($"     {part.Stat} total {part.Total:0.####}");
                foreach (var e in part.Counted) Console.WriteLine($"        + {e.Value:0.####} {e.Source.Kind}: {e.Source.Name}");
                foreach (var e in part.Skipped) Console.WriteLine($"        (not counted: {e.Unevaluated}) {e.Value:0.####} {e.Source.Kind}: {e.Source.Name}");
            }
        }
        break;
    }
    case "combat":
    {
        // melvor-cli combat <dataDir> <save.sav> [enemyId…] [--area=<combatAreaId>]: player combat stats and fights from the save's setup
        using var data = GameData.LoadDirectory(args[1]);
        var save = Melvor.Core.Saves.SaveFile.Load(args[2]);
        var xp = Melvor.Core.Saves.ProgressReader.ReadExperience(save);
        var levels = data.OfType("CombatLevel").ToDictionary(l => l.Id, l =>
            Melvor.Core.Saves.ExperienceTable.SkillLevel(xp.GetValueOrDefault(l.Json.GetProperty("Component").GetProperty("Entity").GetString()!)));
        var eq = Melvor.Core.Saves.EquipmentReader.ReadEquipment(save)!;
        var gear = eq.Slots.Where(x => x.ItemId is not null && !x.IsOccupied).ToDictionary(x => x.SlotId, x => x.ItemId!);
        var stances = Melvor.Core.Saves.MoreProgressReader.ReadSelectedStances(save, data.OfType("WeaponType").Select(o => o.Id).ToHashSet(), data.OfType("AttackStance").Select(o => o.Id).ToHashSet());
        string? food = Melvor.Core.Saves.MoreProgressReader.ReadSelectedFood(save, "MelvorBase:Combat");
        var loadout0 = new Melvor.Calc.CombatLoadout(gear, null, Melvor.Core.Saves.MoreProgressReader.ReadSelectedSpell(save).Spell,
            Melvor.Core.Saves.MoreProgressReader.ReadSelectedPrayers(save).Values.ToList(), food);
        string? wt = Melvor.Calc.CombatFight.WeaponType(data, loadout0)?.Id;
        var loadout = loadout0 with { StanceId = wt is not null ? stances.GetValueOrDefault(wt) : null };
        var mods = Melvor.Calc.SkillFood.With(Melvor.Core.Modifiers.PlayerModifiers.Build(data, save), food is null ? null : data.Get("Item", food), "MelvorBase:Combat");
        Console.WriteLine("levels " + string.Join(" ", levels.Select(kv => $"{kv.Key.Replace("MelvorBase:", "")}={kv.Value}")) + $"; weapon type {wt}, stance {loadout.StanceId}");
        Console.WriteLine("gear " + string.Join(" ", gear.Select(kv => $"{kv.Key.Replace("MelvorBase:", "")}={kv.Value.Replace("MelvorBase:", "")}"))
            + $"; spell {loadout.SpellId}; prayers {string.Join(",", loadout.Prayers)}; food {food}");
        var area = args.FirstOrDefault(a => a.StartsWith("--area=", StringComparison.Ordinal)) is { } aa ? data.Get("CombatArea", aa["--area=".Length..]) : null;
        foreach (var id in args.Skip(3).Where(a => !a.StartsWith("--", StringComparison.Ordinal)).DefaultIfEmpty("MelvorBase:Golbin"))
        {
            var enemy = data.Get("Enemy", id)!;
            var r = Melvor.Calc.CombatFight.Fight(data, enemy, levels, loadout, mods, area, 0);
            var p = r.Player;
            Console.WriteLine($"== {r.Name}: hp {r.EnemyHp}{(area is null ? "" : $", in {area.Id} (darkness penalty {r.Player.DarknessPenalty})")}");
            Console.WriteLine($"  player: style {p.StyleId} acc {p.AccuracyRating} max {p.MaxHit} min {p.MinHit} int {p.AttackInterval} hp {p.MaxHitpoints} armour {p.Armour} ev(stab/slash/crush) {p.EvasionRatings.GetValueOrDefault("MelvorBase:Stab")}/{p.EvasionRatings.GetValueOrDefault("MelvorBase:Slash")}/{p.EvasionRatings.GetValueOrDefault("MelvorBase:Crush")} power {string.Join(",", p.Power.Values)} prot {string.Join(",", p.Protection.Values)}");
            Console.WriteLine($"  enemy: acc {r.Enemy.AccuracyRating} max {r.Enemy.MaxHit} int {r.Enemy.AttackInterval} armour {r.Enemy.Armour}");
            Console.WriteLine($"  hit {r.HitChance:P1} dmg/hit {r.DamagePerHit:0.0} attacks/kill {r.AttacksPerKill:0.00} kill {r.KillSeconds:0.0}s kills/h {r.KillsPerHour:0.0} xp/h {r.XpPerHour:0}");
            Console.WriteLine($"  enemy hit {r.EnemyHitChance:P1} max {r.EnemyMaxHit} dmg/h {r.DamageTakenPerHour:0} food/h {r.FoodPerHour:0.0} prayer/h {r.PrayerPointsPerHour:0}");
            foreach (var b in r.Breakdown) Console.WriteLine($"    {b.Name} = {b.Value:0.###} [{b.Formula}]");
        }
        break;
    }
    case "save":
    {
        string path = args.ElementAtOrDefault(1)
            ?? GameLocator.FindSaves(GameLocator.DefaultUserDataSteamDir()).FirstOrDefault()?.FullName
            ?? throw new FileNotFoundException("No save found; pass a path.");
        var save = Melvor.Core.Saves.SaveFile.Load(path);
        Console.WriteLine($"{path}\nversion {save.Version}, {save.Header.CharacterName} ({save.Header.Gamemode}), saved {save.Header.Timestamp:u}, demo={save.Header.IsDemo}");
        foreach (var (entity, comps) in save.Entities)
            Console.WriteLine($"  {entity}: {string.Join(", ", comps.Select(c => $"{c.Key}[{c.Value.Length}]"))}");
        foreach (var (animal, (disc, jxp)) in Melvor.Core.Saves.MoreProgressReader.ReadHuntingJournal(save).Take(3))
            Console.WriteLine($"journal {animal}: discovered={disc} xp={jxp} level={Melvor.Core.Saves.MoreProgressReader.JournalLevel(jxp)}");
        {
            using var gd = GameData.LoadDirectory(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "cache", "data"));
            var wts = gd.OfType("WeaponType").Select(o => o.Id).ToHashSet();
            var sts = gd.OfType("AttackStance").Select(o => o.Id).ToHashSet();
            Console.WriteLine("stances: " + string.Join(", ", Melvor.Core.Saves.MoreProgressReader.ReadSelectedStances(save, wts, sts).Select(kv => $"{kv.Key}={kv.Value}")));
            Console.WriteLine($"spell: {Melvor.Core.Saves.MoreProgressReader.ReadSelectedSpell(save)}");
            Console.WriteLine("prayers: " + string.Join(", ", Melvor.Core.Saves.MoreProgressReader.ReadSelectedPrayers(save).Select(kv => $"{kv.Key}={kv.Value}")));
            Console.WriteLine($"combat food: {Melvor.Core.Saves.MoreProgressReader.ReadSelectedFood(save, "MelvorBase:Combat")}");
        }
        foreach (var (t, txp) in Melvor.Core.Saves.MoreProgressReader.ReadAgilityTechniques(save))
            Console.WriteLine($"technique {t}: xp={txp}");
        var shortcuts = Melvor.Core.Saves.MoreProgressReader.ReadAgilityShortcuts(save);
        Console.WriteLine($"agility shortcuts: {shortcuts.Count}" + string.Concat(shortcuts.Select(x => $"\n  {x.Path} / {x.Obstacle}")));
        Console.WriteLine($"bonfire: unlock bought={Melvor.Core.Saves.ProgressReader.ReadShopPurchases(save).ContainsKey("MelvorBase:UnlockBonfire")}, burning={Melvor.Core.Saves.MoreProgressReader.ReadActiveBonfire(save) ?? "-"}");
        foreach (var (recipe, fish) in Melvor.Core.Saves.FishingReader.ReadFishingPriorities(save))
            Console.WriteLine($"priority fish {recipe}: {fish}");
        Console.WriteLine($"fishing recipes read: {(save.HasComponent("MelvorBase:Fishing", "Action") ? "yes" : "no")}");
        foreach (var (tree, effects) in Melvor.Core.Saves.WoodcuttingReader.ReadOvergrowth(save))
            Console.WriteLine($"overgrowth {tree}: {string.Join(", ", effects.Select(kv => $"{kv.Key}={kv.Value}"))}");
        foreach (var fp in Melvor.Core.Saves.FarmingReader.ReadFarmingPlots(save))
            Console.WriteLine($"farming plot {fp.Plot}: state={fp.State} recipe={fp.Recipe ?? "-"} left={fp.TicksLeft / 60.0 / 3600:0.##} h of {fp.WaitTicks / 60.0 / 3600:0.##} h" +
                $" regrows={fp.RegrowsLeft} product={fp.Product ?? "-"}×{fp.ProductQuantity} selected={fp.Selected ?? "-"} auto plant/harvest={fp.AutoPlant}/{fp.AutoHarvest} compost={fp.Compost ?? "-"}");
        if (Melvor.Core.Saves.RanchingReader.ReadRanchingClock(save) is { } rc)
        {
            string In(DateTime? t) => t is { } x ? $"{(x - save.Header.UtcTimestamp).TotalMinutes:0.#} min" : "stopped";
            Console.WriteLine($"ranching timers: maintenance {In(rc.Maintenance)}, food {In(rc.Food)}, product {In(rc.Product)}, treat {In(rc.Treat)}");
        }
        foreach (var land in Melvor.Core.Saves.RanchingReader.ReadRanching(save).Where(l => l.Animals.Count > 0))
        {
            Console.WriteLine($"pasture {land.Land}: {land.Enclosure} maintenance={land.Maintenance:0.###} auto-buy=[{string.Join(", ", land.AutoBuy)}]");
            foreach (var a in land.Animals)
                Console.WriteLine($"  {a.Animal} {a.Variant}: hunger={a.Hunger:0.##} safety={a.Safety:0.##} satisfaction={a.Satisfaction:0.##} " +
                    $"dies in {a.LifespanTicks / 60:0.#} h, grows in {a.VariantTicks / 60:0.#} h, treats {a.TreatsGiven.Count}");
        }
        foreach (var re in Melvor.Core.Saves.RareEventsReader.ReadRareEvents(save).Where(x => x.EventId is not null || x.TimerRunning))
            Console.WriteLine($"rare events {re.EntityId}: active={re.EventId ?? "-"} activated={re.IsActivated} charges={re.ChargesLeft} timer={(re.TimerRunning ? "running" : "stopped")} {re.TicksLeft}/{re.WaitTicks}");
        var bank = Melvor.Core.Saves.BankReader.ReadBank(save);
        Console.WriteLine($"bank: {bank.Count} distinct items, {bank.Values.Sum()} total");
        foreach (var (item, q) in bank.OrderByDescending(kv => kv.Value).Take(10)) Console.WriteLine($"  {q,10}  {item}");
        var stats = Melvor.Core.Saves.StatisticsReader.ReadStatistics(save, Melvor.Core.Saves.BankReader.BankEntity);
        Console.WriteLine($"bank statistics: simple [{string.Join(", ", stats.Simple.Keys)}]");
        foreach (var (id, values) in stats.Item) Console.WriteLine($"  item stat {id}: {values.Count} items");
        Console.WriteLine($"found items: {Melvor.Core.Saves.StatisticsReader.ReadFoundItems(save).Count}");
        if (Melvor.Core.Saves.EquipmentReader.ReadEquipment(save) is { } eq)
        {
            Console.WriteLine("equipped: " + string.Join(", ", eq.Slots.Where(x => x.ItemId is not null).Select(x => $"{x.SlotId}={x.ItemId}{(x.Quantity > 1 ? " x" + x.Quantity : "")}{(x.IsOccupied ? " (occupied)" : "")}")));
            Console.WriteLine($"loadouts: {string.Join(", ", eq.Loadouts.Select(l => $"{l.Key}[{l.Value.Count(x => x.ItemId is not null)}]"))}");
        }
        break;
    }
    case "locate":
    {
        // What automatic detection finds (game folder, save folder, newest save); names only, never reads a save.
        string? game = GameLocator.FindGameDir();
        string saves = GameLocator.DefaultUserDataSteamDir();
        Console.WriteLine($"game:   {game ?? "(not found)"}");
        Console.WriteLine($"binary: {(game is null ? "-" : GameExtractor.FindBinary(game))}");
        Console.WriteLine($"saves:  {saves}{(Directory.Exists(saves) ? "" : " (missing)")}");
        Console.WriteLine($"newest: {GameLocator.FindSaves(saves).FirstOrDefault()?.FullName ?? "(none)"}");
        break;
    }
    case "serve":
    {
        // Headless host for UI development: melvor-cli serve <gameDir> <cacheDir> [saveFile | savesDir]
        string? savePath = args.ElementAtOrDefault(3);
        var app = Melvor.Host.ToolHost.Build(new Melvor.Host.ToolHostOptions
        {
            GameDir = args[1],
            CacheRoot = args[2],
            // One explicit file, or a saves folder / steam user-data dir (all save_*.sav below it).
            ListSaves = () => savePath is null ? GameLocator.FindSaves(GameLocator.DefaultUserDataSteamDir())
                : savePath.EndsWith(".sav", StringComparison.OrdinalIgnoreCase) ? [new FileInfo(savePath)]
                : Directory.EnumerateFiles(savePath, "save_*.sav", SearchOption.AllDirectories).Select(f => new FileInfo(f)).ToList(),
        });
        Console.WriteLine($"ready in {sw.ElapsedMilliseconds} ms: http://127.0.0.1:5177/api/status");
        app.Run();
        break;
    }
    default:
        Console.Error.WriteLine("commands: diagnose | extract | patterns | index | item | save | locate | serve");
        return 1;
}
return 0;
