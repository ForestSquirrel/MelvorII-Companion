using System.Diagnostics;
using System.Text.Json;
using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// Find the best loadout for one enemy or dungeon. Scope "owned": items in the bank or worn (or in a saved
/// loadout); "reachable" ("If I farm a bit"): also items with a way to get them at your levels (a recipe
/// you can do, a drop from an area or dungeon you can enter, a shop purchase you can buy, a chest you can
/// get), very rare drops (under 1 in 1,000) only with <see cref="OptimizeRequest.IncludeRare"/>. Equip
/// requirements always apply.
/// </summary>
public sealed record OptimizeRequest(
    string Target, CombatRequest? Combat, string Scope, bool IncludeRare, Dictionary<string, string?>? Pinned,
    string? Stance, string? Style, bool UsePrayers, bool UseImbuement, Dictionary<string, string?>? Toolbelt);

public sealed record OptimizeCandidateDto(
    IReadOnlyDictionary<string, string> Equipment, IReadOnlyList<ObjectRefDto> Items, ObjectRefDto Stance, ObjectRefDto? Spell,
    double KillsPerHour, double DungeonsPerHour, double XpPerHour, double DamageTakenPerHour, double FoodPerHour, double AmmoPerHour,
    double DeathsPerHour, double PrayerPointsPerHour, IReadOnlyList<ItemRateDto> Used, IReadOnlyList<ObjectRefDto> NotOwned);

public sealed record OptimizeResultDto(IReadOnlyList<OptimizeCandidateDto> Best, int Screened, int Simulated, double Ms, IReadOnlyList<string> Notes);

internal sealed partial class SimView
{
    public CalcView? Calc { get; set; }

    public OptimizeResultDto Optimize(OptimizeRequest req)
    {
        var clock = Stopwatch.StartNew();
        var t = Target(req.Target) ?? throw new InvalidOperationException("Pick an enemy or a dungeon.");
        var r = combat.Resolve(req.Combat ?? new CombatRequest(null, null, null, null, null), req.Toolbelt);
        var state = State;
        var bank = Bank;
        var notes = new List<string>();

        // Owned: bank, worn, saved loadouts.
        var copies = new Dictionary<string, long>(StringComparer.Ordinal);
        if (bank is not null) foreach (var (id, q) in bank) if (q > 0) copies[id] = q;
        if (save?.Current?.ReadEquipment() is { } eq)
        {
            foreach (var sl in eq.Slots) if (sl.ItemId is not null && !sl.IsOccupied) copies[sl.ItemId] = copies.GetValueOrDefault(sl.ItemId) + 1;
            foreach (var lo in eq.Loadouts.Values) foreach (var sl in lo) if (sl.ItemId is not null && !sl.IsOccupied) copies[sl.ItemId] = copies.GetValueOrDefault(sl.ItemId) + 1;
        }
        var owned = copies.Keys.ToHashSet(StringComparer.Ordinal);
        bool noSave = bank is null;
        if (noSave) notes.Add("No save: every item counts as available.");
        var reach = new Dictionary<string, bool>(StringComparer.Ordinal);
        bool Allowed(string id) => noSave || owned.Contains(id) || (req.Scope == "reachable" && Reachable(id, 2, reach, req.IncludeRare));

        var slots = new List<OptimizerSlot>();
        var items = Data.OfType("Item").Select(i => (Item: i, Eq: i.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object
            && c.TryGetProperty("MelvorBase:Equipment", out var e) ? e : default)).Where(x => x.Eq.ValueKind == JsonValueKind.Object).ToList();
        foreach (var slot in Data.OfType("EquipmentSlot"))
        {
            string fits = ActionCtx.Str(slot.Json, "FitsType") ?? slot.Id;
            var pool = items.Where(x => ActionCtx.Str(x.Eq, "Type") == fits
                    && (state is null || !x.Eq.TryGetProperty("Requirements", out var rq) || rq.ValueKind != JsonValueKind.Array || state.AllMet(rq) != false)
                    && Allowed(x.Item.Id))
                .Select(x => x.Item.Id).ToList();
            slots.Add(new OptimizerSlot(slot.Id, fits, pool));
        }

        // Spells you can cast (unlock requirements met).
        var spells = Data.OfType("MagicSpell").Where(s => state is null || !s.Json.TryGetProperty("UnlockRequirements", out var u)
            || u.ValueKind != JsonValueKind.Array || state.AllMet(u) != false).Select(s => s.Id).ToList();

        var baseMods = PlayerModifiers.Build(Data, save?.Current,
            req.Toolbelt is null ? null : new Dictionary<string, IReadOnlyDictionary<string, string?>> { [CombatFight.Entity] = req.Toolbelt },
            new Dictionary<string, string>());
        baseMods = SkillFood.With(baseMods, r.Food is null ? null : Data.Get("Item", r.Food), CombatFight.Entity);

        var result = CombatOptimizer.Find(new OptimizerInput(Data, r.Levels, baseMods, t.Enemy, t.Area, slots,
            req.Pinned ?? new Dictionary<string, string?>(), r.Loadout.Equipment, req.Stance, req.Style,
            req.UsePrayers ? r.Loadout.Prayers : [], req.UseImbuement ? r.Imbuement : null, r.Food, spells,
            // "Items I have": as many copies as you own; items you'd still get: no limit.
            req.Scope == "owned" && !noSave ? copies : null));
        notes.AddRange(result.Notes);
        var best = result.Best.Select(c => new OptimizeCandidateDto(
            c.Equipment, c.Equipment.Values.Select(Item).ToList(),
            lk.Ref("AttackStance", c.Stance) with { Icon = Data.Get("AttackStance", c.Stance)?.Icon },
            c.Spell is null ? null : lk.Ref("MagicSpell", c.Spell) with { Icon = Data.Get("MagicSpell", c.Spell)?.Icon },
            c.Run.KillsPerHour, c.Run.DungeonsPerHour, c.Run.XpPerHour, c.Run.DamageTakenPerHour, c.Run.FoodPerHour, c.AmmoPerHour,
            c.Run.DeathsPerHour, c.Run.PrayerPointsPerHour,
            c.Run.UsedPerHour.Where(kv => Data.Get("Item", kv.Key) is not null).Select(kv => new ItemRateDto(Item(kv.Key), kv.Value, 1, 1, "used")).ToList(),
            noSave ? [] : c.Equipment.Values.Where(id => !owned.Contains(id)).Select(Item).ToList())).ToList();
        return new OptimizeResultDto(best, result.Screened, result.Simulated, clock.Elapsed.TotalMilliseconds, notes);
    }

    /// <summary>
    /// A way to get the item with your levels: an unlocked skill action, a drop in an area or dungeon you can
    /// enter, a shop purchase you can buy, or a chest you could get (one level deep).
    /// </summary>
    private bool Reachable(string id, int depth, Dictionary<string, bool> memo, bool includeRare)
    {
        if (memo.TryGetValue(id, out var known)) return known;
        memo[id] = false; // cycles
        var state = State;
        bool ok = false;
        foreach (var e in lk.Index.SourcesOf(id))
        {
            if (lk.Locations.UnavailableReason(e.SourceType, e.SourceId) is not null) continue;
            if (!includeRare && e.Chance is { } ch && ch < 0.001) continue;
            var src = Data.Get(e.SourceType, e.SourceId);
            switch (e.SourceType)
            {
                case "Enemy":
                    ok = lk.Locations.AreasOf(e.SourceId).Any(a => a.Type != "Dungeon" && Unlocked(state, a));
                    break;
                case "Dungeon" or "CombatArea":
                    ok = src is not null && Unlocked(state, src);
                    break;
                case "Item":
                    // Opened from a chest (or similar): the chest must be reachable or owned.
                    ok = depth > 0 && (Bank?.GetValueOrDefault(e.SourceId) > 0 || Reachable(e.SourceId, depth - 1, memo, includeRare));
                    break;
                default:
                    if (Calc?.Rate(e.SourceType, e.SourceId) is { } rate) ok = rate.Unlocked;
                    else ok = src is not null && RequirementsMet(state, src);
                    break;
            }
            if (ok) break;
        }
        memo[id] = ok;
        return ok;
    }

    private static bool RequirementsMet(Melvor.Core.Progress.PlayerState? state, GameObject o)
    {
        if (state is null) return true;
        foreach (var k in new[] { "UnlockRequirements", "Requirements", "BuyRequirements", "PurchaseRequirements" })
            if (o.Json.TryGetProperty(k, out var r) && r.ValueKind == JsonValueKind.Array && state.AllMet(r) == false) return false;
        return true;
    }
}
