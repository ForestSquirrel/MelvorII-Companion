// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Melvor.Calc.World;

/// <summary>
/// Canonical text of snapshot values, the basis of <see cref="WorldSnapshot.Hash"/> and <see cref="WorldDiff"/>:
/// map keys sorted (ordinal), set members sorted, record properties sorted by name, numbers at 12 significant
/// digits (so float noise below that does not make two states differ), −0 written as 0.
/// </summary>
public static class Canon
{
    private const string NumberFormat = "G12";

    /// <summary>Section hashes, memoised per section instance: sections are immutable and shared between branches.</summary>
    private static readonly ConditionalWeakTable<object, byte[]> s_hashes = new();

    private static readonly ConcurrentPropertyCache s_props = new();

    public static string Of(object? value)
    {
        var sb = new StringBuilder();
        Write(sb, value);
        return sb.ToString();
    }

    /// <summary>The number as canonical text (12 significant digits, invariant culture).</summary>
    public static string Number(double d) =>
        d == 0 ? "0" : double.IsNaN(d) ? "NaN" : d.ToString(NumberFormat, CultureInfo.InvariantCulture);

    /// <summary>SHA-256 of a value's canonical text; memoised when the value is a reference type.</summary>
    internal static byte[] HashOf(object? value)
    {
        if (value is null || value.GetType().IsValueType || value is string)
            return SHA256.HashData(Encoding.UTF8.GetBytes(Of(value)));
        return s_hashes.GetValue(value, v => SHA256.HashData(Encoding.UTF8.GetBytes(Of(v))));
    }

    private static void Write(StringBuilder sb, object? v)
    {
        switch (v)
        {
            case null: sb.Append("null"); return;
            case string s: sb.Append(JsonSerializer.Serialize(s)); return;
            case bool b: sb.Append(b ? "true" : "false"); return;
            case double d: sb.Append(Number(d)); return;
            case float f: sb.Append(Number(f)); return;
            case decimal m: sb.Append(Number((double)m)); return;
            case int or long or short or byte or uint or ulong or ushort or sbyte:
                sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture)); return;
            case Enum e: sb.Append(Convert.ToInt64(e, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)); return;
            case DateTime dt: sb.Append(dt.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture)); return;
            case IDictionary dict:
            {
                var entries = new List<(string Key, object? Value)>(dict.Count);
                foreach (DictionaryEntry de in dict) entries.Add((Of(de.Key), de.Value));
                entries.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
                sb.Append('{');
                for (int i = 0; i < entries.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(entries[i].Key).Append(':');
                    Write(sb, entries[i].Value);
                }
                sb.Append('}');
                return;
            }
            case ITuple tuple:
            {
                sb.Append('(');
                for (int i = 0; i < tuple.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    Write(sb, tuple[i]);
                }
                sb.Append(')');
                return;
            }
            case IEnumerable seq:
            {
                var items = new List<string>();
                foreach (var item in seq) items.Add(Of(item));
                if (IsSet(v.GetType())) items.Sort(string.CompareOrdinal);
                sb.Append('[').AppendJoin(',', items).Append(']');
                return;
            }
            default:
            {
                sb.Append('{');
                bool first = true;
                foreach (var p in s_props.Get(v.GetType()))
                {
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append(p.Name).Append(':');
                    Write(sb, p.GetValue(v));
                }
                sb.Append('}');
                return;
            }
        }
    }

    private static bool IsSet(Type t) => t.GetInterfaces().Any(i => i.IsGenericType
        && (i.GetGenericTypeDefinition() == typeof(ISet<>) || i.GetGenericTypeDefinition() == typeof(IReadOnlySet<>)));

    /// <summary>Public instance properties of a type, sorted by name, without indexers.</summary>
    private sealed class ConcurrentPropertyCache
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Type, PropertyInfo[]> _cache = new();

        public PropertyInfo[] Get(Type t) => _cache.GetOrAdd(t, static type => type
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0 && p.CanRead)
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .ToArray());
    }
}
