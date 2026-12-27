// SPDX-License-Identifier: MIT
using Melvor.Core.Extraction;

namespace Melvor.Host;

/// <summary>
/// Where the game and its saves are: the player's own folders from settings.json when set, else what was found
/// automatically. The save folder takes effect at once (the save list reads it on every poll); a new game folder
/// needs a restart, since the game data is loaded once at startup.
/// </summary>
public sealed class GamePaths
{
    private readonly Lazy<string?> _detected;

    /// <param name="detectGameDir">Automatic game folder search (Steam libraries); run at most once.</param>
    /// <param name="defaultSaveDir">The game's own user-data folder for saves.</param>
    public GamePaths(SettingsFile settings, Func<string?> detectGameDir, string defaultSaveDir)
    {
        Settings = settings;
        _detected = new Lazy<string?>(detectGameDir);
        DefaultSaveDir = defaultSaveDir;
    }

    public SettingsFile Settings { get; }
    public string DefaultSaveDir { get; }

    /// <summary>The player's game folder, as saved (maybe no longer valid).</summary>
    public string? CustomGameDir => Settings.Read(s => s.GameDir);
    public string? CustomSaveDir => Settings.Read(s => s.SaveDir);

    /// <summary>Found automatically; null when the search came up empty.</summary>
    public string? DetectedGameDir => _detected.Value;

    /// <summary>The player's folder when it still holds the game, else the automatic one; null when neither.</summary>
    public string? GameDir => GameLocator.IsGameDir(CustomGameDir) ? CustomGameDir : DetectedGameDir;

    public string SaveDir => CustomSaveDir ?? DefaultSaveDir;

    public IReadOnlyList<FileInfo> ListSaves() => GameLocator.FindSaves(SaveDir);

    /// <summary>Why no game folder is in use, for the setup screen; null when there is one.</summary>
    public string? GameDirProblem()
    {
        if (GameDir is not null) return null;
        return CustomGameDir is { } custom
            ? $"{GameExtractor.BinaryName} is no longer in the game folder you set ({custom}), and the game wasn't found in your Steam libraries."
            : "Melvor Idle 2 wasn't found in your Steam libraries.";
    }

    /// <summary>
    /// Saves the player's folders; null or blank means "automatic". Returns an error to show (and changes nothing)
    /// when a folder doesn't work.
    /// </summary>
    public string? Set(string? gameDir, string? saveDir)
    {
        string? game = null;
        if (!string.IsNullOrWhiteSpace(gameDir))
        {
            game = GameLocator.NormalizeGameDir(gameDir);
            if (game is null) return $"{GameExtractor.BinaryName} was not found in {gameDir.Trim()}.";
        }
        string? saves = null;
        if (!string.IsNullOrWhiteSpace(saveDir))
        {
            saves = Path.TrimEndingDirectorySeparator(saveDir.Trim().Trim('"'));
            if (!Directory.Exists(saves)) return $"The folder {saves} doesn't exist.";
            saves = Path.GetFullPath(saves);
        }
        Settings.Update(s =>
        {
            s.GameDir = game;
            s.SaveDir = saves;
        });
        return null;
    }
}
