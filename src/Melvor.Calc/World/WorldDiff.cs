// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections.Immutable;

namespace Melvor.Calc.World;

public enum ChangeKind
{
    /// <summary>The key is new in the later snapshot.</summary>
    Added,
    /// <summary>The key is gone from the later snapshot.</summary>
    Removed,
    /// <summary>The value differs.</summary>
    Changed,
    /// <summary>A known-unknown's range narrowed: information, not a change (EVENT_WORLD_MODEL §4.1).</summary>
    Narrowed,
}

/// <summary>
/// One property that differs between two snapshots: its section (<c>xp</c>, <c>bank</c>, <c>guild</c>, …), its key
/// in that section (empty for a single-value section), and both values as canonical text (null when absent).
/// </summary>
public sealed record WorldChange(string Section, string Key, ChangeKind Kind, string? Before, string? After)
{
    public override string ToString() => $"{Section}/{Key}: {Before ?? "∅"} → {After ?? "∅"} ({Kind})";
}

/// <summary>
/// The properties that differ between two snapshots, in section order then key order. Values are compared by
/// canonical text (<see cref="Canon"/>), so differences below 12 significant digits are not changes. Sections the
/// two snapshots share (the same instance, as after <c>with</c> on another section) are skipped without a look.
/// The time is not compared.
/// </summary>
public static class WorldDiff
{
    public static IReadOnlyList<WorldChange> Diff(WorldSnapshot before, WorldSnapshot after)
    {
        var v = new DiffVisitor();
        WorldSnapshot.Visit(before, after, v);
        return v.Changes;
    }

    /// <summary>Only real changes: <see cref="ChangeKind.Narrowed"/> left out.</summary>
    public static IReadOnlyList<WorldChange> Changes(WorldSnapshot before, WorldSnapshot after) =>
        Diff(before, after).Where(c => c.Kind != ChangeKind.Narrowed).ToList();

    private sealed class DiffVisitor : ISectionVisitor
    {
        public List<WorldChange> Changes { get; } = [];

        public void Map<T>(string name, ImmutableSortedDictionary<string, T> a, ImmutableSortedDictionary<string, T> b)
        {
            if (ReferenceEquals(a, b)) return;
            // Both maps are sorted by the same ordinal comparer: walk them together.
            using var ea = a.GetEnumerator();
            using var eb = b.GetEnumerator();
            bool hasA = ea.MoveNext(), hasB = eb.MoveNext();
            while (hasA || hasB)
            {
                int cmp = !hasA ? 1 : !hasB ? -1 : string.CompareOrdinal(ea.Current.Key, eb.Current.Key);
                if (cmp < 0)
                {
                    Changes.Add(new WorldChange(name, ea.Current.Key, ChangeKind.Removed, Canon.Of(ea.Current.Value), null));
                    hasA = ea.MoveNext();
                }
                else if (cmp > 0)
                {
                    Changes.Add(new WorldChange(name, eb.Current.Key, ChangeKind.Added, null, Canon.Of(eb.Current.Value)));
                    hasB = eb.MoveNext();
                }
                else
                {
                    Compare(name, ea.Current.Key, ea.Current.Value, eb.Current.Value);
                    hasA = ea.MoveNext();
                    hasB = eb.MoveNext();
                }
            }
        }

        public void Set(string name, ImmutableSortedSet<string> a, ImmutableSortedSet<string> b)
        {
            if (ReferenceEquals(a, b)) return;
            foreach (var k in a.Except(b)) Changes.Add(new WorldChange(name, k, ChangeKind.Removed, "true", null));
            foreach (var k in b.Except(a)) Changes.Add(new WorldChange(name, k, ChangeKind.Added, null, "true"));
        }

        public void Value<T>(string name, T a, T b) => Compare(name, "", a, b);

        private void Compare<T>(string name, string key, T a, T b)
        {
            // Equal by the type's own equality is always equal (records compare members; lists by reference, so a
            // false here can still be equal: the canonical text decides).
            if (EqualityComparer<T>.Default.Equals(a, b)) return;
            string ca = Canon.Of(a), cb = Canon.Of(b);
            if (ca == cb) return;
            var kind = a is null ? ChangeKind.Added : b is null ? ChangeKind.Removed
                : b is IKnownUnknown k && k.Narrows(a) ? ChangeKind.Narrowed : ChangeKind.Changed;
            Changes.Add(new WorldChange(name, key, kind, a is null ? null : ca, b is null ? null : cb));
        }
    }
}
