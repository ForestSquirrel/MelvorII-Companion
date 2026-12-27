// SPDX-License-Identifier: MIT
using System.Text.Json;

namespace Melvor.Host;

/// <summary>
/// Per-user tool settings (settings.json next to the cache folder, not inside it: the cache is
/// replaced wholesale on every rebuild).
/// </summary>
public sealed class ToolSettings
{
    public string? SelectedSaveId { get; set; }
    /// <summary>The player's own game folder (Settings → Game &amp; save folders); null: found automatically.</summary>
    public string? GameDir { get; set; }
    /// <summary>The player's own save folder; null: the game's default user-data folder.</summary>
    public string? SaveDir { get; set; }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static ToolSettings Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<ToolSettings>(File.ReadAllText(path)) ?? new() : new();
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return new();
        }
    }

    /// <summary>Atomic write: temp file + replace, so a crash never leaves half a settings file.</summary>
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>
/// One settings.json shared by everything that writes to it (save choice, folders), so one writer never saves a
/// stale copy over another's change.
/// </summary>
public sealed class SettingsFile(string path)
{
    private readonly Lock _lock = new();
    private readonly ToolSettings _settings = ToolSettings.Load(path);

    public string Path { get; } = path;

    public T Read<T>(Func<ToolSettings, T> read)
    {
        lock (_lock) return read(_settings);
    }

    public void Update(Action<ToolSettings> change)
    {
        lock (_lock)
        {
            change(_settings);
            _settings.Save(Path);
        }
    }
}
