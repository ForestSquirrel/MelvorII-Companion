using Melvor.Core.Data;
using Melvor.Core.Extraction;
using Melvor.Core.Index;
using Melvor.Host;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Melvor.Core.Tests;

/// <summary>Locates the local game-data cache (env MELVOR_CACHE, else repo-root cache/).</summary>
public static class TestEnv
{
    public static string? CacheDir { get; } = FindCache();

    private static string? FindCache()
    {
        string? env = Environment.GetEnvironmentVariable("MELVOR_CACHE");
        if (env is not null) return Directory.Exists(Path.Combine(env, "data")) ? env : null;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string c = Path.Combine(dir.FullName, "cache");
            if (Directory.Exists(Path.Combine(c, "data")) && File.Exists(Path.Combine(dir.FullName, "Melvor.slnx")))
                return c;
        }
        return null;
    }

    public static string? NewestSave { get; } =
        Environment.GetEnvironmentVariable("MELVOR_SAVE")
        ?? GameLocator.FindSaves(GameLocator.DefaultUserDataSteamDir()).FirstOrDefault()?.FullName
        ?? FindWslSave();

    /// <summary>
    /// Wait for a complete first read. The watcher's immediate timer may already own Poll, or the
    /// game may be replacing the file. Only retry loading, never a test or its assertions.
    /// </summary>
    internal static SaveWatcher Watch()
    {
        var watcher = new SaveWatcher(() => NewestSave, TimeSpan.FromHours(1));
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            watcher.Poll();
            if (watcher.Current is not null) return watcher;
            Thread.Sleep(25);
        } while (timeout.Elapsed < TimeSpan.FromSeconds(5));
        watcher.Dispose();
        throw new InvalidOperationException("The live save could not be loaded within 5 seconds. " + watcher.Error);
    }

    /// <summary>
    /// The newest save's history, oldest first (read-only): the files in <c>MELVOR_SAVE_HISTORY</c> (by name), else the
    /// game's backups of the same save (<c>save_backups/&lt;uuid&gt;_&lt;n&gt;.bak</c>, by n) then the save itself.
    /// </summary>
    public static IReadOnlyList<string> SaveHistory
    {
        get
        {
            if (Environment.GetEnvironmentVariable("MELVOR_SAVE_HISTORY") is { Length: > 0 } dir)
                return Directory.GetFiles(dir).Where(f => f.EndsWith(".sav", StringComparison.Ordinal) || f.EndsWith(".bak", StringComparison.Ordinal))
                    .Order(StringComparer.Ordinal).ToList();
            if (NewestSave is not { } save) return [];
            string uuid = Path.GetFileNameWithoutExtension(save)["save_".Length..];
            string backups = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(save)!)!, "save_backups");
            var list = Directory.Exists(backups)
                ? Directory.GetFiles(backups, uuid + "_*.bak")
                    .OrderBy(f => int.TryParse(Path.GetFileNameWithoutExtension(f)[(uuid.Length + 1)..], out var n) ? n : -1).ToList()
                : [];
            list.Add(save);
            return list;
        }
    }

    private static string? FindWslSave()
    {
        if (!Directory.Exists("/mnt/c/Users")) return null;
        return Directory.EnumerateDirectories("/mnt/c/Users")
            .Select(u => GameLocator.DefaultUserDataSteamDir(Path.Combine(u, "AppData", "Roaming")))
            .SelectMany(GameLocator.FindSaves)
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault()?.FullName;
    }

    private static readonly Lazy<GameData> s_data = new(() => GameData.LoadDirectory(Path.Combine(CacheDir!, "data")));
    private static readonly Lazy<ReverseIndex> s_index = new(() => ReverseIndex.Build(s_data.Value));
    public static GameData Data => s_data.Value;
    public static ReverseIndex Index => s_index.Value;
}

/// <summary>Fact that needs the extracted game data; skipped when no cache exists (e.g. CI).</summary>
public sealed class GameDataFactAttribute : FactAttribute
{
    public GameDataFactAttribute()
    {
        if (TestEnv.CacheDir is null)
            Skip = "No game-data cache (run melvor-cli extract or set MELVOR_CACHE).";
    }
}

/// <summary>Fact that needs a real save file; skipped when none is found.</summary>
[TraitDiscoverer("Melvor.Core.Tests.SaveFactTraitDiscoverer", "Melvor.Core.Tests")]
[AttributeUsage(AttributeTargets.Method)]
public sealed class SaveFactAttribute : FactAttribute, ITraitAttribute
{
    public SaveFactAttribute()
    {
        if (TestEnv.CacheDir is null || TestEnv.NewestSave is null)
            Skip = "No save file or no game-data cache (set MELVOR_SAVE / MELVOR_CACHE).";
    }
}

public sealed class SaveFactTraitDiscoverer : ITraitDiscoverer
{
    public IEnumerable<KeyValuePair<string, string>> GetTraits(IAttributeInfo traitAttribute)
    {
        yield return new("Category", "SaveFact");
    }
}
