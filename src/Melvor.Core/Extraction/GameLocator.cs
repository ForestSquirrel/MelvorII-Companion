using System.Text.RegularExpressions;

namespace Melvor.Core.Extraction;

/// <summary>Finds the Melvor Idle 2 install and save folders.</summary>
public static partial class GameLocator
{
    public const string InstallFolderName = "Melvor Idle 2";

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"")]
    private static partial Regex VdfPathRegex();

    /// <summary>Library roots listed in Steam's libraryfolders.vdf (Windows).</summary>
    public static IEnumerable<string> SteamLibraries(string? steamRoot = null)
    {
        steamRoot ??= DefaultSteamRoot();
        if (steamRoot is null) yield break;
        yield return steamRoot;
        string vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdf)) yield break;
        foreach (Match m in VdfPathRegex().Matches(File.ReadAllText(vdf)))
            yield return m.Groups[1].Value.Replace(@"\\", @"\");
    }

    private static string? DefaultSteamRoot()
    {
        foreach (var env in new[] { "ProgramFiles(x86)", "ProgramFiles" })
        {
            string? pf = Environment.GetEnvironmentVariable(env);
            if (pf is null) continue;
            string p = Path.Combine(pf, "Steam");
            if (Directory.Exists(p)) return p;
        }
        return null;
    }

    public static string? FindGameDir(string? steamRoot = null)
    {
        foreach (string lib in SteamLibraries(steamRoot).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string dir = Path.Combine(lib, "steamapps", "common", InstallFolderName);
            if (File.Exists(Path.Combine(dir, GameExtractor.ExeName)))
                return dir;
        }
        return null;
    }

    /// <summary>%APPDATA%\Games By Malcs\Melvor Idle 2\steam (per-SteamID folders below it).</summary>
    public static string DefaultUserDataSteamDir(string? appData = null)
    {
        appData ??= Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "Games By Malcs", "Melvor Idle 2", "steam");
    }

    /// <summary>All save_*.sav files, newest first. Never touches data/jwt.dat.</summary>
    public static IReadOnlyList<FileInfo> FindSaves(string userDataSteamDir)
    {
        if (!Directory.Exists(userDataSteamDir)) return [];
        return Directory.EnumerateDirectories(userDataSteamDir)
            .Select(d => Path.Combine(d, "saves"))
            .Where(Directory.Exists)
            .SelectMany(d => new DirectoryInfo(d).EnumerateFiles("save_*.sav"))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ToList();
    }
}
