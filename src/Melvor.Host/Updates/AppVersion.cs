// SPDX-License-Identifier: MIT
using System.Reflection;

namespace Melvor.Host.Updates;

/// <summary>
/// A release version as the tags write it: <c>v1.2.3</c>, <c>1.2</c>, <c>1.2.3-beta.1</c>, optionally with a
/// <c>+build</c> suffix (ignored). Ordered like SemVer: a pre-release sorts before its release.
/// </summary>
public sealed record AppVersion(int Major, int Minor, int Patch, string? PreRelease) : IComparable<AppVersion>
{
    /// <summary>Local and CI builds of <c>main</c> carry this pre-release tag; they never look for updates.</summary>
    public const string DevTag = "dev";

    public bool IsDev => PreRelease == DevTag || (Major, Minor, Patch) == (0, 0, 0);

    public static AppVersion? Parse(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        if (s[0] is 'v' or 'V') s = s[1..];
        int plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];
        string? pre = null;
        int dash = s.IndexOf('-');
        if (dash >= 0)
        {
            pre = s[(dash + 1)..];
            s = s[..dash];
            if (pre.Length == 0) return null;
        }
        var parts = s.Split('.');
        if (parts.Length is < 1 or > 3) return null;
        var n = new int[3];
        for (int i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out n[i]))
                return null;
        return new AppVersion(n[0], n[1], n[2], pre);
    }

    /// <summary>The running app's version, from its informational version (stamped from the release tag).</summary>
    public static string Of(Assembly assembly)
    {
        string v = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                   ?? assembly.GetName().Version?.ToString(3) ?? "0.0.0-" + DevTag;
        int plus = v.IndexOf('+');
        return plus >= 0 ? v[..plus] : v;
    }

    public int CompareTo(AppVersion? other)
    {
        if (other is null) return 1;
        int c = (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));
        if (c != 0) return c;
        if (PreRelease == other.PreRelease) return 0;
        if (PreRelease is null) return 1;
        if (other.PreRelease is null) return -1;
        var a = PreRelease.Split('.');
        var b = other.PreRelease.Split('.');
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            bool an = int.TryParse(a[i], out int ai), bn = int.TryParse(b[i], out int bi);
            c = an && bn ? ai.CompareTo(bi)
                : an ? -1
                : bn ? 1
                : string.CompareOrdinal(a[i], b[i]);
            if (c != 0) return c;
        }
        return a.Length.CompareTo(b.Length);
    }

    public override string ToString() => $"{Major}.{Minor}.{Patch}" + (PreRelease is null ? "" : "-" + PreRelease);
}
