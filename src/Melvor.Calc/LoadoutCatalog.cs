// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Index;
using BetterMap = System.Collections.Generic.Dictionary<string, System.Collections.Generic.Dictionary<string, string[]>>;

namespace Melvor.Calc;

/// <summary>Game-only acceleration data for analytical ranking. No ownership or unlock decisions.</summary>
public sealed class LoadoutCatalog
{
    public static LoadoutCatalog Create(GameData data, ReverseIndex index) => new(data, Build(data), index, false);

    // Bump when changing the meaning of the vectors, independent of game updates.
    private const int Version = 2;
    private readonly BetterMap _better;
    public ReverseIndex References { get; }
    public bool Loaded { get; }
    public int Comparisons => _better.Values.Sum(st => st.Values.Sum(ids => ids.Length));

    // These are derived once per game-data instance. Keep the parsed equipment
    // vectors in memory since modifiers reference the game's live JsonDocument.
    private readonly GameData _data;
    private readonly ConcurrentDictionary<string, PreparedOptimizerPool.ItemInfo?> _equipment = new();
    private readonly HashSet<string>? _spellWeapons;
    private readonly Lazy<ILookup<string, int>> _setsByPiece;

    private LoadoutCatalog(GameData data, BetterMap better, ReverseIndex references, bool loaded)
    {
        (_data, _better, References, Loaded) = (data, better, references, loaded);
        _spellWeapons = SpellWeapons(data);
        _setsByPiece = new(() => CombatMeta.Of(data).SetBonuses
            .SelectMany((set, i) => set.Items.Select(id => (id, i)))
            .ToLookup(x => x.id, x => x.i));
    }

    // Only the intrinsic weapon requirements are shared. Spell unlocks and
    // access to ammunition still depend on the current player.
    private readonly ConcurrentDictionary<string, WeaponOptions> _weapons = new();
    internal WeaponOptions Weapon(PreparedOptimizerPool pool, string? id) =>
        _weapons.GetOrAdd(id ?? CombatFight.DefaultWeapon, static (key, p) => WeaponOptions.Read(p, key), pool);

    internal sealed record WeaponOptions(WeaponFamily Family, IReadOnlyList<string> Stances)
    {
        internal static WeaponOptions Read(PreparedOptimizerPool pool, string? id)
        {
            var item = pool.GetInfo(id ?? CombatFight.DefaultWeapon);
            var weapon = item?.Item.Json.GetProperty("Capabilities").GetProperty("MelvorBase:Weapon");
            var elements = weapon is { } w && w.TryGetProperty("Elements", out var e) && e.ValueKind == JsonValueKind.Array
                ? string.Join(',', e.EnumerateArray().Select(x => x.GetString())) : "";
            var family = new WeaponFamily(item?.RequiredAmmo, item?.AmmoType, string.Join(',', (item?.Occupies ?? []).Order()),
                weapon is { } obj ? ActionCtx.Str(obj, "DamageType") ?? "MelvorBase:Normal" : "MelvorBase:Normal", elements);
            var gear = new Dictionary<string, string>();
            if (id is not null) gear[CombatOptimizer.WeaponSlotId] = id;
            return new(family, CombatFight.Stances(pool.Data, new(gear, null, null, [], null)));
        }
    }

    // Per snapshot, bound a set by the number of slots that could supply a
    // member. Ignore conflicts and copy counts here. The branch still checks
    // distinct pieces, occupied slots and conditional bonuses in game order.
    internal CombatMeta.SetBonusDef[] PossibleSets(OptimizerInput input)
    {
        if (!ReferenceEquals(input.Data, _data)) throw new ArgumentException("Catalog belongs to different game data.");
        var sets = CombatMeta.Of(_data).SetBonuses;
        var index = _setsByPiece.Value;
        var slots = new HashSet<string>?[sets.Length];
        void Include(string slot, string? id)
        {
            if (id is null) return;
            foreach (int i in index[id]) (slots[i] ??= []).Add(slot);
        }
        foreach (var slot in input.Slots)
            foreach (var id in slot.Pool) Include(slot.SlotId, id);
        foreach (var (slot, id) in input.Pinned) Include(slot, id);
        foreach (var (slot, id) in input.Start) Include(slot, id);
        return sets.Where((set, i) => set.Tiers.Any(t => t.ItemCount <= (slots[i]?.Count ?? 0))).ToArray();
    }

    internal PreparedOptimizerPool.ItemInfo? Equipment(GameData data, string id)
    {
        if (!ReferenceEquals(data, _data)) throw new ArgumentException("Catalog belongs to different game data.");
        return _equipment.GetOrAdd(id, static (key, game) => PreparedOptimizerPool.ParseInfo(game, key), data);
    }

    // Only the worn weapon changes between unlock checks. Weapons not named
    // by any spell have identical results to the empty slot. Keep AllMet's OR
    // semantics and fall back to per-weapon checks for unfamiliar requirements.
    internal bool CheckWeapon(string weapon) => _spellWeapons is null || _spellWeapons.Contains(weapon);

    private static HashSet<string>? SpellWeapons(GameData data)
    {
        var named = new HashSet<string>(StringComparer.Ordinal);
        foreach (var spell in data.OfType("MagicSpell"))
        {
            if (!spell.Json.TryGetProperty("UnlockRequirements", out var req)) continue;
            if (req.ValueKind != JsonValueKind.Array) return null;
            foreach (var condition in req.EnumerateArray())
            {
                if (ActionCtx.Str(condition, "Type") is "MelvorBase:Level" or "MelvorBase:EnemyStatistic") continue;
                if (ActionCtx.Str(condition, "Type") != "MelvorBase:EquipmentItemEquipped" ||
                    !condition.TryGetProperty("Data", out var fields) || ActionCtx.Str(fields, "Item") is not { } id)
                    return null;
                named.Add(id);
            }
        }
        return named;
    }

    public static LoadoutCatalog Open(GameData data, string directory, string path)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in Directory.GetFiles(directory, "*.json").Order(StringComparer.Ordinal))
        {
            using var stream = File.OpenRead(file);
            hash.AppendData(SHA256.HashData(stream));
        }
        byte[] source = hash.GetHashAndReset();
        try
        {
            using var file = File.OpenRead(path);
            using var archive = new BrotliStream(file, CompressionMode.Decompress);
            using var header = new BinaryReader(archive);
            if (header.ReadInt32() == Version && header.ReadBytes(source.Length).SequenceEqual(source))
            {
                int size = header.ReadInt32();
                if (size is > 0 and <= 32 * 1024 * 1024)
                {
                    byte[] digest = header.ReadBytes(32);
                    byte[] bytes = header.ReadBytes(size);
                    if (bytes.Length == size && SHA256.HashData(bytes).SequenceEqual(digest))
                        return Read(data, bytes);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException
            or FormatException or ArgumentException or IndexOutOfRangeException)
        {
            // Previous format, absent or damaged cache. Regenerate from the local game.
        }

        var catalog = new LoadoutCatalog(data, Build(data), ReverseIndex.Build(data), false);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var buffer = new MemoryStream();
            using (var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true))
                catalog.Write(writer);
            var payload = buffer.GetBuffer().AsSpan(0, checked((int)buffer.Length));
            using (var file = File.Create(temp))
            using (var archive = new BrotliStream(file, CompressionLevel.Optimal))
            using (var header = new BinaryWriter(archive))
            {
                header.Write(Version);
                header.Write(source);
                header.Write(payload.Length);
                header.Write(SHA256.HashData(payload));
                header.Write(payload);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
        return catalog;
    }

    // Intern item IDs and paths across both tables. Zero introduces a string and
    // subsequent occurrences use its one-based index. Keep the original edge order.
    private void Write(BinaryWriter writer)
    {
        var strings = new Dictionary<string, int>(StringComparer.Ordinal);
        void Number(int n) => writer.Write7BitEncodedInt(n);
        void Token(string s)
        {
            if (strings.TryGetValue(s, out int id)) { Number(id); return; }
            strings.Add(s, strings.Count + 1);
            Number(0);
            writer.Write(s);
        }
        Number(_better.Count);
        foreach (var (stance, entries) in _better)
        {
            Token(stance);
            Number(entries.Count);
            foreach (var (item, other) in entries)
            {
                Token(item);
                Number(other.Length);
                foreach (var id in other) Token(id);
            }
        }
        Number(References.RawEdges.Count);
        foreach (var e in References.RawEdges)
        {
            Token(e.SourceType);
            Token(e.SourceId);
            Token(e.Path);
            Token(e.TargetId);
            ReadOnlySpan<double?> values = [e.Quantity, e.MinQuantity, e.MaxQuantity, e.Chance,
                e.Weight, e.WeightTotal, e.TableChance];
            byte mask = 0;
            for (int i = 0; i < values.Length; i++)
                if (values[i].HasValue) mask |= (byte)(1 << i);
            writer.Write(mask);
            foreach (var value in values) if (value is double x) writer.Write(x);
        }
        Number(References.TypeTags.Count);
        foreach (var t in References.TypeTags)
        {
            Token(t.SourceType);
            Token(t.Path);
            Token(t.Tag);
        }
    }

    private static LoadoutCatalog Read(GameData data, byte[] payload)
    {
        using var reader = new BinaryReader(new MemoryStream(payload, writable: false));
        var strings = new List<string>();
        int Number()
        {
            int n = reader.Read7BitEncodedInt();
            return n >= 0 && n <= payload.Length ? n : throw new InvalidDataException();
        }
        string Token()
        {
            int id = Number();
            if (id > 0) return strings[id - 1];
            string s = reader.ReadString();
            strings.Add(s);
            return s;
        }

        var better = new BetterMap();
        for (int left = Number(); left > 0; left--)
        {
            var entries = better[Token()] = new Dictionary<string, string[]>();
            for (int n = Number(); n > 0; n--)
            {
                string key = Token();
                var ids = entries[key] = new string[Number()];
                for (int j = 0; j < ids.Length; j++) ids[j] = Token();
            }
        }
        var targets = new Dictionary<string, string[]>();
        var raw = new List<RawEdge>();
        for (int n = Number(); n > 0; n--)
        {
            string type = Token(), id = Token(), path = Token(), target = Token();
            if (!targets.TryGetValue(target, out var types))
                types = targets[target] = data.ById(target).Select(o => o.Type).ToArray();
            int mask = reader.ReadByte();
            double? Value(int bit) => (mask & (1 << bit)) != 0 ? reader.ReadDouble() : null;
            raw.Add(new(type, id, path, target, types, Value(0), Value(1), Value(2), Value(3), Value(4), Value(5), Value(6)));
        }
        var tags = new List<TypeTagUse>();
        for (int n = Number(); n > 0; n--) tags.Add(new(Token(), Token(), Token()));
        if (reader.BaseStream.Position != payload.Length ||
            CombatMeta.Of(data).StanceList.Any(st => !better.ContainsKey(st.Id))) throw new InvalidDataException();
        return new(data, better, ReverseIndex.FromDiscovery(data, raw, tags), true);
    }

    private static BetterMap Build(GameData data)
    {
        var meta = CombatMeta.Of(data);
        var items = new List<(string Id, string Type, Dictionary<string, double> Stats)>();
        foreach (var item in data.OfType("Item"))
        {
            if (meta.AllSetItems.Contains(item.Id) ||
                !item.Json.TryGetProperty("Capabilities", out var caps) || caps.ValueKind != JsonValueKind.Object ||
                caps.TryGetProperty("MelvorBase:Weapon", out _) ||
                !caps.TryGetProperty("MelvorBase:Equipment", out var eq) ||
                ActionCtx.Str(eq, "Type") is not { } type ||
                eq.TryGetProperty("ConsumesOn", out var cost) && cost.ValueKind != JsonValueKind.Null) continue;
            var info = PreparedOptimizerPool.ParseInfo(data, item.Id);
            if (info is { Special: false, HasBonuses: false, AmmoType: null, Occupies.Count: 0 })
                items.Add((item.Id, type, info.Stats));
        }

        var result = new Dictionary<string, Dictionary<string, string[]>>();
        foreach (var stance in meta.StanceList)
        {
            var style = meta.Styles[stance.StyleId];
            var axes = new HashSet<string> { stance.AccuracyStat, style.StrengthBonusStat, style.MaxHitStat,
                style.DamageBonusStat, style.AttackIntervalStat };
            foreach (var damage in meta.DamageTypeIds) axes.Add("PowerRatings:" + damage);
            axes.Remove("");
            // Only direct rate axes matter for this shortlist. Defensive and supply
            // tradeoffs are intentionally left to the regular search and verification.
            bool Faster(Dictionary<string, double> left, Dictionary<string, double> right)
            {
                bool improves = false;
                foreach (var key in axes)
                {
                    double diff = left.GetValueOrDefault(key) - right.GetValueOrDefault(key);
                    if (key == style.AttackIntervalStat) diff = -diff;
                    if (diff < 0) return false;
                    improves |= diff > 0;
                }
                return improves;
            }
            var better = result[stance.Id] = [];
            foreach (var group in items.GroupBy(item => item.Type))
            foreach (var item in group)
            {
                var ids = group.Where(other => Faster(other.Stats, item.Stats)).Select(other => other.Id).ToArray();
                if (ids.Length > 0) better.Add(item.Id, ids);
            }
        }
        return result;
    }

    internal OptimizerInput Reduce(OptimizerInput input)
    {
        var better = _better[input.Stance!];
        OptimizerSlot Trim(OptimizerSlot slot)
        {
            if (input.Pinned.ContainsKey(slot.SlotId) || !CombatOptimizer.IsGearKey(slot.SlotId)) return slot;
            var owned = slot.Pool.ToHashSet();
            // The replacement must still be free if every compatible slot uses a copy.
            bool Spare(string id) => input.Copies is null ||
                input.Copies.GetValueOrDefault(id) >= input.Slots.Count(s => s.Pool.Contains(id));
            return slot with { Pool = slot.Pool.Where(id => !better.TryGetValue(id, out var ids) ||
                !ids.Any(other => owned.Contains(other) && Spare(other))).ToArray() };
        }
        return input with { Slots = input.Slots.Select(Trim).ToArray() };
    }
}
