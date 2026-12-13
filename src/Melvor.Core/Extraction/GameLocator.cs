using System.Text.RegularExpressions;

namespace Melvor.Core.Extraction;

/// <summary>Finds the Melvor Idle 2 install and save folders.</summary>
public static partial class GameLocator
{
    public const string InstallFolderName = "Melvor Idle 2";

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"")]
    private static partial Regex VdfPathRegex();

    /// <summary>Library roots listed in Steam's libraryfolders.vdf (Windows).</summary>
    public static IEnumerable<string> SteamLibraries(string steamRoot)
    {
        yield return steamRoot;
        string vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        string text;
        try { text = File.Exists(vdf) ? File.ReadAllText(vdf) : ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { text = ""; }
        foreach (Match m in VdfPathRegex().Matches(text))
            yield return m.Groups[1].Value.Replace(@"\\", @"\");
    }

    public static string? FindGameDir(string? steamRoot = null) =>
        FindGameDir(steamRoot is null ? CandidateSteamRoots() : [steamRoot]);

    /// <summary>
    /// The install in the first Steam library (of every root's libraryfolders.vdf) that has the game, or in a
    /// "SteamLibrary"/"Steam" folder at the root of a fixed drive (Steam not in Program Files, a moved library).
    /// </summary>
    public static string? FindGameDir(IEnumerable<string?> steamRoots)
    {
        var libraries = steamRoots.OfType<string>().Where(Directory.Exists).SelectMany(r => SteamLibraries(r))
            .Concat(DriveSteamFolders());
        foreach (string lib in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string dir = Path.Combine(lib, "steamapps", "common", InstallFolderName);
            if (IsGameDir(dir)) return dir;
        }
        return null;
    }

    /// <summary>Steam in Program Files (x86) / Program Files.</summary>
    public static IEnumerable<string> CandidateSteamRoots() =>
        new[] { "ProgramFiles(x86)", "ProgramFiles" }
            .Select(Environment.GetEnvironmentVariable).OfType<string>()
            .Select(pf => Path.Combine(pf, "Steam"));

    /// <summary>X:\SteamLibrary, X:\Steam, X:\Games\Steam(Library) on every fixed drive.</summary>
    private static IEnumerable<string> DriveSteamFolders()
    {
        if (!OperatingSystem.IsWindows()) yield break;
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); }
        catch (IOException) { yield break; }
        foreach (var d in drives)
        {
            if (d.DriveType != DriveType.Fixed) continue;
            foreach (string sub in new[] { "SteamLibrary", "Steam", Path.Combine("Games", "SteamLibrary"), Path.Combine("Games", "Steam") })
                yield return Path.Combine(d.RootDirectory.FullName, sub);
        }
    }

    /// <summary>A folder holding the game's exe.</summary>
    public static bool IsGameDir(string? dir) =>
        !string.IsNullOrWhiteSpace(dir) && File.Exists(Path.Combine(dir, GameExtractor.ExeName));

    /// <summary>
    /// What the player typed or picked as the game folder: the folder itself, or the exe in it. Null when neither
    /// holds the game.
    /// </summary>
    public static string? NormalizeGameDir(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        string p = input.Trim().Trim('"');
        if (File.Exists(p) && string.Equals(Path.GetFileName(p), GameExtractor.ExeName, StringComparison.OrdinalIgnoreCase))
            p = Path.GetDirectoryName(p)!;
        p = Path.TrimEndingDirectorySeparator(p);
        return IsGameDir(p) ? Path.GetFullPath(p) : null;
    }

    /// <summary>%APPDATA%\Games By Malcs\Melvor Idle 2\steam (per-SteamID folders below it).</summary>
    public static string DefaultUserDataSteamDir(string? appData = null)
    {
        appData ??= Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "Games By Malcs", "Melvor Idle 2", "steam");
    }

    /// <summary>
    /// All save_*.sav files, newest first. Never touches data/jwt.dat. <paramref name="dir"/> may be the user-data
    /// "steam" folder (per-SteamID folders below it, the default), a SteamID folder, a "saves" folder, or the
    /// "Melvor Idle 2" user folder above "steam": only those fixed levels are looked at, never a deep search
    /// (this runs on every save poll).
    /// </summary>
    public static IReadOnlyList<FileInfo> FindSaves(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return [];
        try
        {
            var folders = new List<string> { dir, Path.Combine(dir, "saves") };
            foreach (string parent in new[] { dir, Path.Combine(dir, "steam") })
                if (Directory.Exists(parent))
                    folders.AddRange(Directory.EnumerateDirectories(parent).Select(d => Path.Combine(d, "saves")));
            return folders
                .Where(Directory.Exists)
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .SelectMany(d => new DirectoryInfo(d).EnumerateFiles("save_*.sav"))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
