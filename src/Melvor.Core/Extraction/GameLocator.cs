// SPDX-License-Identifier: MIT
using System.Text.RegularExpressions;

namespace Melvor.Core.Extraction;

/// <summary>Finds the Melvor Idle 2 install and save folders.</summary>
public static partial class GameLocator
{
    public const string InstallFolderName = "Melvor Idle 2";

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"")]
    private static partial Regex VdfPathRegex();

    /// <summary>Flatpak Steam's app id; its sandbox keeps Steam and the game's user data under ~/.var/app/&lt;id&gt;.</summary>
    public const string FlatpakSteamId = "com.valvesoftware.Steam";

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>Library roots listed in Steam's libraryfolders.vdf (Windows escapes backslashes; Linux paths are plain).</summary>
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
        foreach (string lib in libraries.Distinct(PathComparer))
        {
            string dir = Path.Combine(lib, "steamapps", "common", InstallFolderName);
            if (IsGameDir(dir)) return dir;
        }
        return null;
    }

    /// <summary>Windows: Steam in Program Files (x86) / Program Files. Elsewhere: <see cref="LinuxSteamRoots"/>.</summary>
    public static IEnumerable<string> CandidateSteamRoots() =>
        OperatingSystem.IsWindows()
            ? new[] { "ProgramFiles(x86)", "ProgramFiles" }
                .Select(Environment.GetEnvironmentVariable).OfType<string>()
                .Select(pf => Path.Combine(pf, "Steam"))
            : LinuxSteamRoots(Home, Environment.GetEnvironmentVariable("XDG_DATA_HOME"));

    /// <summary>
    /// Where Steam lives on Linux: native ($XDG_DATA_HOME/Steam, the ~/.steam symlinks, Debian/Ubuntu's
    /// ~/.steam/debian-installation), Flatpak (~/.var/app/com.valvesoftware.Steam/...) and Snap.
    /// </summary>
    public static IEnumerable<string> LinuxSteamRoots(string home, string? xdgDataHome = null)
    {
        foreach (string data in DataHomes(home, xdgDataHome)) yield return Path.Combine(data, "Steam");
        yield return Path.Combine(home, ".steam", "steam");
        yield return Path.Combine(home, ".steam", "root");
        yield return Path.Combine(home, ".steam", "debian-installation");
        yield return Path.Combine(home, ".var", "app", FlatpakSteamId, ".local", "share", "Steam");
        yield return Path.Combine(home, ".var", "app", FlatpakSteamId, "data", "Steam");
        yield return Path.Combine(home, "snap", "steam", "common", ".local", "share", "Steam");
    }

    /// <summary>
    /// The XDG data homes the game's Godot user:// can be under: native ($XDG_DATA_HOME, default ~/.local/share),
    /// Flatpak Steam's sandbox, Snap Steam's.
    /// </summary>
    private static IEnumerable<string> DataHomes(string home, string? xdgDataHome)
    {
        if (!string.IsNullOrWhiteSpace(xdgDataHome) && Path.IsPathRooted(xdgDataHome)) yield return xdgDataHome;
        yield return Path.Combine(home, ".local", "share");
        yield return Path.Combine(home, ".var", "app", FlatpakSteamId, ".local", "share");
        yield return Path.Combine(home, "snap", "steam", "common", ".local", "share");
    }

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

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

    /// <summary>A folder holding the game's binary (Windows exe or Linux build).</summary>
    public static bool IsGameDir(string? dir) => GameExtractor.FindBinary(dir) is not null;

    /// <summary>
    /// What the player typed or picked as the game folder: the folder itself, or the exe in it. Null when neither
    /// holds the game.
    /// </summary>
    public static string? NormalizeGameDir(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        string p = input.Trim().Trim('"', '\'');
        if (!OperatingSystem.IsWindows() && (p == "~" || p.StartsWith("~/", StringComparison.Ordinal)))
            p = Home + p[1..];
        if (File.Exists(p) && GameExtractor.IsBinaryName(Path.GetFileName(p)))
            p = Path.GetDirectoryName(p)!;
        p = Path.TrimEndingDirectorySeparator(p);
        return IsGameDir(p) ? Path.GetFullPath(p) : null;
    }

    /// <summary>
    /// The game's "steam" user-data folder (per-SteamID folders below it). Windows: %APPDATA%\Games By Malcs\Melvor
    /// Idle 2\steam. Linux: Godot's user:// is under the XDG data home, not .NET's ApplicationData (~/.config), so it
    /// is the candidate from <see cref="LinuxUserDataSteamDirs"/> with the newest save, else the first that exists,
    /// else the native one. Pass <paramref name="appData"/> to get the Windows layout under that folder.
    /// </summary>
    public static string DefaultUserDataSteamDir(string? appData = null)
    {
        if (appData is not null || OperatingSystem.IsWindows())
            return UserDataSteamDir(appData ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        return PickUserDataSteamDir(LinuxUserDataSteamDirs(Home, Environment.GetEnvironmentVariable("XDG_DATA_HOME")).ToList());
    }

    private static string UserDataSteamDir(string dataHome) => Path.Combine(dataHome, "Games By Malcs", "Melvor Idle 2", "steam");

    /// <summary>The Linux "steam" user-data folders, native first, then Flatpak and Snap Steam's sandboxes.</summary>
    public static IEnumerable<string> LinuxUserDataSteamDirs(string home, string? xdgDataHome = null) =>
        DataHomes(home, xdgDataHome).Select(UserDataSteamDir);

    /// <summary>The candidate holding the newest save, else the first that exists, else the first.</summary>
    public static string PickUserDataSteamDir(IReadOnlyList<string> candidates)
    {
        var withSave = candidates
            .Select(d => (Dir: d, Newest: FindSaves(d).FirstOrDefault()))
            .Where(x => x.Newest is not null)
            .OrderByDescending(x => x.Newest!.LastWriteTimeUtc)
            .FirstOrDefault();
        return withSave.Dir ?? candidates.FirstOrDefault(Directory.Exists) ?? candidates[0];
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
                .Distinct(PathComparer)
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
