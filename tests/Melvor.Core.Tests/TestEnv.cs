using Melvor.Core.Data;
using Melvor.Core.Extraction;
using Melvor.Core.Index;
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
