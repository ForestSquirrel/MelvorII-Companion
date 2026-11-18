using System.Diagnostics;
using System.Text.Json;
using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>Combat setup to compute: gear (slot → item; null = the save's), stance, spell, prayers, food (null = the save's; "none").</summary>
public sealed record CombatRequest(Dictionary<string, string>? Equipment, string? Stance, string? Spell, List<string>? Prayers, string? Food);

public sealed record CombatStatLineDto(string Name, string Value, string? Hint = null);

/// <summary>Effects and bonuses the worn gear gives (one group per item).</summary>
public sealed record GearEffectsDto(ObjectRefDto Item, IReadOnlyList<EffectLineDto> Lines);

public sealed record CombatChoiceDto(ObjectRefDto Item, string? Sub = null);

public sealed record CombatSetupDto(
    IReadOnlyDictionary<string, int> Levels, string? Stance, IReadOnlyList<ObjectRefDto> Stances, string? Spell, IReadOnlyList<CombatChoiceDto> Spells,
    IReadOnlyList<string> Prayers, IReadOnlyList<CombatChoiceDto> PrayerChoices, int PrayerSlots, string? Food, IReadOnlyList<CombatChoiceDto> Foods);

public sealed record CombatEnemyRowDto(
    string Id, string Name, string? Icon, string? Area, int CombatLevel, int Hp, IReadOnlyDictionary<string, double?> Values, string? Risk,
    IReadOnlyList<ItemRateDto> Drops, IReadOnlyList<StatDto2> Breakdown, IReadOnlyList<string> EnemyAttacks);

public sealed record CombatDto(
    CombatSetupDto Setup, IReadOnlyList<CombatStatLineDto> Offence, IReadOnlyList<CombatStatLineDto> Defence, IReadOnlyList<GearEffectsDto> Effects,
    SurvivalDto? Survival, IReadOnlyList<CalcColumnDto> Columns, IReadOnlyList<CombatEnemyRowDto> Enemies, IReadOnlyList<string> NotModelled, double ComputeMs);

/// <summary>Combat calculator for the Combat tab: the player's stats for a loadout and a fight against every enemy.</summary>
internal sealed class CombatView(Lookups lk, EnemyView enemies, SaveWatcher? save)
{
    private GameData Data => lk.Data;

    private static readonly string[] NotModelled =
    [
        "Combat effects (burn, poison, bleed, stun…) are listed but not in the rates yet",
        "Weapon special attacks, ward, armour breaking, slayer and dungeon bonuses, loot modifiers, ammo and rune use",
        "Enemies hitting through a % of your current HP use ~65 % of max HP on average",
    ];

    private Dictionary<string, int> Levels()
    {
        var xp = save?.Current?.ReadExperience() ?? new Dictionary<string, double>();
        return Data.OfType("CombatLevel").ToDictionary(l => l.Id, l =>
        {
            string? entity = l.Json.TryGetProperty("Component", out var c) ? ActionCtx.Str(c, "Entity") : null;
            return entity is not null && xp.TryGetValue(entity, out var v) ? ExperienceTable.LevelFromXp(v) : 99;
        }, StringComparer.Ordinal);
    }

    public CombatDto Compute(CombatRequest req)
    {
        var clock = Stopwatch.StartNew();
        var current = save?.Current;
        var levels = Levels();
        var gear = req.Equipment ?? current?.ReadEquipment()?.Slots.Where(s => s.ItemId is not null && !s.IsOccupied)
            .ToDictionary(s => s.SlotId, s => s.ItemId!) ?? new Dictionary<string, string>();
        var weaponTypes = Data.OfType("WeaponType").Select(o => o.Id).ToHashSet();
        var allStances = Data.OfType("AttackStance").Select(o => o.Id).ToHashSet();
        var savedStances = current?.ReadSelectedStances(weaponTypes, allStances) ?? new Dictionary<string, string>();
        var savedSpell = current?.ReadSelectedSpell().Spell;
        var savedPrayers = current?.ReadSelectedPrayers().Values.ToList() ?? [];
        string? savedFood = current?.ReadSelectedFood(CombatFight.Entity);
        string? food = req.Food switch { null or "" => savedFood, "none" => null, var f => f };

        var probe = new CombatLoadout(gear, null, req.Spell ?? savedSpell, req.Prayers ?? savedPrayers, food);
        var stanceIds = CombatFight.Stances(Data, probe);
        string? wt = CombatFight.WeaponType(Data, probe)?.Id;
        string stance = req.Stance is { } s && stanceIds.Contains(s) ? s
            : wt is not null && savedStances.TryGetValue(wt, out var saved) && stanceIds.Contains(saved) ? saved : stanceIds[0];
        var loadout = probe with { StanceId = stance };

        var mods = PlayerModifiers.Build(Data, current, wornOverride: gear);
        mods = SkillFood.With(mods, food is null ? null : Data.Get("Item", food), CombatFight.Entity);

        // Player stats without an enemy (no triangle, no darkness), with prayers.
        var plain = CombatFight.FightModifiers(Data, mods, loadout, "", Data.OfType("Enemy").First(), "", null);
        var player = CombatModel.Compute(Data, CombatFight.PlayerSetup(Data, levels, loadout, plain, 0));
        // Auto-eat in combat: the combat food component's threshold on the combat max HP (which has modifiers).
        double threshold = SurvivalInfo.For(plain, CombatFight.Entity, 1, food).Threshold;
        var survival = new SurvivalInfo(player.MaxHitpoints, threshold,
            (int)Math.Round(threshold * player.MaxHitpoints, MidpointRounding.ToEven) + 1, food);

        var rows = new List<CombatEnemyRowDto>();
        foreach (var enemy in Data.OfType("Enemy"))
        {
            var area = lk.Locations.AreasOf(enemy.Id).FirstOrDefault();
            FightResult r;
            try { r = CombatFight.Fight(Data, enemy, levels, loadout, mods, area, enemies.CombatLevel(enemy)); }
            catch (Exception) { continue; }
            var risk = survival.Risk(r.EnemyMaxHit, r.EnemyHitChance > 0);
            rows.Add(new CombatEnemyRowDto(enemy.Id, r.Name, r.Icon, area?.DisplayName, r.CombatLevel, r.EnemyHp,
                Finite(new Dictionary<string, double?>
                {
                    ["hit"] = r.HitChance, ["dmg"] = r.DamagePerHit, ["kill"] = double.IsFinite(r.KillSeconds) ? r.KillSeconds * 1000 : null,
                    ["kills"] = r.KillsPerHour, ["xp"] = r.XpPerHour, ["enemyHit"] = r.EnemyHitChance, ["maxhit"] = r.EnemyMaxHit,
                    ["taken"] = r.DamageTakenPerHour, ["food"] = food is null ? null : r.FoodPerHour, ["prayer"] = r.PrayerPointsPerHour,
                    ["gp"] = r.Drops.Where(d => d.ItemId == "MelvorBase:GoldPieces").Sum(d => d.PerHour),
                }),
                risk switch { HitRisk.Safe => "safe", HitRisk.Careful => "careful", HitRisk.Deadly => "deadly", _ => null },
                r.Drops.Where(d => Data.Get("Item", d.ItemId) is not null && double.IsFinite(d.PerHour)).Take(12)
                    .Select(d => new ItemRateDto(lk.Ref("Item", d.ItemId), d.PerHour, d.Chance, d.Quantity, d.When)).ToList(),
                [.. r.Breakdown.Select(StatDto), .. r.Player.Breakdown.Select(StatDto)],
                r.EnemyAttacks.Select(a => $"{a.Name} ({a.Chance:P0}{(a.Hits > 1 ? $", {a.Hits} hits" : "")}{(a.Avoidable ? "" : ", can't miss")}, up to {a.MaxPerHit}{(a.OnHitEffects.Count > 0 ? $"; on hit: {string.Join(", ", a.OnHitEffects)}" : "")})").ToList()));
        }

        return new CombatDto(Setup(levels, loadout, stanceIds, savedFood), Offence(player), Defence(player), GearEffects(gear),
            new SurvivalDto(survival.MaxHp, survival.Threshold, survival.AutoEatHp, food is null ? null : lk.Ref("Item", food)),
            [
                Col("hit", "Hit chance", "percent", true), Col("dmg", "Dmg / hit", "number"), Col("kill", "Kill time", "seconds", true),
                Col("kills", "Kills / h", "number", true), Col("xp", "XP / h", "number", true, true), Col("gp", "GP / h", "number", true),
                Col("enemyHit", "Enemy hit", "percent", true), Col("maxhit", "Enemy max hit", "int", true), Col("taken", "Damage taken / h", "number", true),
                Col("food", food is null ? "Food / h" : $"{lk.Ref("Item", food).Name} / h", "number", true), Col("prayer", "Prayer pts / h", "number"),
            ],
            rows, NotModelled, clock.Elapsed.TotalMilliseconds);
    }

    /// <summary>Infinite/NaN (e.g. a kill that never happens) → null: JSON can't carry them.</summary>
    private static Dictionary<string, double?> Finite(Dictionary<string, double?> values) =>
        values.ToDictionary(kv => kv.Key, kv => kv.Value is { } v && double.IsFinite(v) ? kv.Value : null);

    private static CalcColumnDto Col(string key, string label, string format, bool sortable = false, bool primary = false) => new(key, label, format, sortable, primary);

    private static StatDto2 StatDto(StatBreakdown s) => new(s.Name, double.IsFinite(s.Value) ? s.Value : 0, double.IsFinite(s.Value) ? s.Formula : s.Formula + " (never: no damage gets through)",
        s.Parts.Select(p => new ModifierPartDto(p.Stat, p.Total,
            p.Counted.Select(e => new ModifierEntryDto(e.Source.Kind, e.Source.Name, e.Value, null))
                .Concat(p.Skipped.Select(e => new ModifierEntryDto(e.Source.Kind, e.Source.Name, e.Value, e.Unevaluated))).ToList())).ToList());

    private CombatSetupDto Setup(Dictionary<string, int> levels, CombatLoadout l, IReadOnlyList<string> stanceIds, string? savedFood)
    {
        var bank = save?.Current is null ? null : save.Bank;
        string Owned(string id) => bank is null ? "" : $"{bank.GetValueOrDefault(id):N0} in bank";
        var spells = Data.OfType("MagicSpell").Select(sp => new CombatChoiceDto(lk.Ref("MagicSpell", sp.Id) with { Icon = sp.Icon },
            sp.Json.TryGetProperty("Stats", out var st) && st.TryGetProperty("Stats", out var ss)
                ? string.Join(", ", ss.EnumerateArray().Select(x => $"{lk.NameOf("CombatStat", ActionCtx.Str(x, "Stat") ?? "")} {ActionCtx.Num(x, "Value")}")) : null)).ToList();
        var prayers = Data.OfType("Prayer").Select(p => new CombatChoiceDto(lk.Ref("Prayer", p.Id) with { Icon = p.Icon },
            p.Json.TryGetProperty("Cost", out var c) ? $"{ActionCtx.Num(c, "Quantity")} pts per enemy attack" : null)).ToList();
        var foods = Data.OfType("Item").Where(i => i.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object && c.TryGetProperty("MelvorBase:Food", out _))
            .Select(i => (Item: i, Have: bank?.GetValueOrDefault(i.Id) ?? 0, Heal: i.Json.GetProperty("Capabilities").GetProperty("MelvorBase:Food").TryGetProperty("BaseHealing", out var h) ? h.GetDouble() : 0))
            .OrderByDescending(x => x.Have > 0).ThenByDescending(x => x.Heal)
            .Select(x => new CombatChoiceDto(lk.Ref("Item", x.Item.Id), $"heals {x.Heal:0} · {Owned(x.Item.Id)}{(SkillFood.AffectsSkill(x.Item, CombatFight.Entity) ? " · has a combat bonus" : "")}")).ToList();
        int slots = Data.Get(GameData.EntityConfigType, CombatFight.Entity) is { } cfg && cfg.Json.TryGetProperty("PrayerSlots", out var ps) ? ps.GetArrayLength() : 2;
        return new CombatSetupDto(levels, l.StanceId, stanceIds.Select(s => lk.Ref("AttackStance", s) with { Icon = Data.Get("AttackStance", s)?.Icon }).ToList(),
            l.SpellId, spells, l.Prayers, prayers, slots, l.FoodId, foods);
    }

    private string StatName(string id) => lk.NameOf("CombatStat", id);

    private IReadOnlyList<CombatStatLineDto> Offence(CombatantStats p)
    {
        string style = lk.NameOf("CombatStyle", p.StyleId);
        var list = new List<CombatStatLineDto>
        {
            new("Style · stance", $"{style} · {lk.NameOf("AttackStance", p.Setup.StanceId)}"),
            new("Accuracy rating", $"{p.AccuracyRating:N0}"),
            new("Max hit", $"{p.MaxHit:N0}", $"min hit {p.MinHit:N0}"),
            new("Attack interval", $"{p.AttackInterval / 1000:0.###} s"),
            new("Power rating", string.Join(", ", p.Power.Select(kv => $"{kv.Value:N0}"))),
        };
        if (p.CritChance > 0) list.Add(new("Critical hit", $"{p.CritChance:P1}", $"× {p.CritMultiplier:0.##} damage"));
        if (p.Lifesteal > 0) list.Add(new("Lifesteal", $"{p.Lifesteal:P1}"));
        if (p.PercentDamageDealt != 0) list.Add(new("Damage dealt", $"{p.PercentDamageDealt:+0.#%;-0.#%}"));
        return list;
    }

    private IReadOnlyList<CombatStatLineDto> Defence(CombatantStats p)
    {
        var list = new List<CombatStatLineDto>
        {
            new("Max hitpoints", $"{p.MaxHitpoints:N0}"),
            new("Armour", $"{p.Armour:N0}"),
            new("Protection rating", string.Join(", ", p.Protection.Select(kv => $"{kv.Value:N0}"))),
        };
        if (p.MaxWard > 0) list.Add(new("Ward", $"{p.MaxWard:N0}"));
        if (p.PercentDamageTaken != 0) list.Add(new("Damage taken", $"{p.PercentDamageTaken:+0.#%;-0.#%}"));
        if (p.DamageNegationChance > 0) list.Add(new("Negate a hit", $"{p.DamageNegationChance:P1}"));
        // Evasion per attacker stance, grouped by the attacker's style.
        foreach (var style in Data.OfType("CombatStyle"))
        {
            var parts = Data.OfType("AttackStance").Where(s => ActionCtx.Str(s.Json, "CombatStyle") == style.Id)
                .Select(s => $"{s.DisplayName} {p.EvasionRatings.GetValueOrDefault(s.Id):N0}").ToList();
            if (parts.Count > 0) list.Add(new($"Evasion vs {style.DisplayName}", string.Join(" · ", parts)));
        }
        return list;
    }

    /// <summary>Each worn item's bonuses and combat effects ("x % chance to apply Bleed on hit") as text lines.</summary>
    private IReadOnlyList<GearEffectsDto> GearEffects(IReadOnlyDictionary<string, string> gear)
    {
        var list = new List<GearEffectsDto>();
        foreach (var id in gear.Values.Distinct())
            if (Data.Get("Item", id) is { } item && item.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object
                && c.TryGetProperty("MelvorBase:Equipment", out var eq) && eq.TryGetProperty("Bonuses", out var b) && b.ValueKind == JsonValueKind.Object)
            {
                var lines = lk.Lines(b);
                if (lines.Count > 0) list.Add(new GearEffectsDto(lk.Ref("Item", id), lines));
            }
        return list;
    }
}
