using System.Text.Json;

namespace Melvor.Host;

/// <summary>
/// Per-user tool settings (settings.json next to the cache folder, not inside it: the cache is
/// replaced wholesale on every rebuild).
/// </summary>
public sealed class ToolSettings
{
    public string? SelectedSaveId { get; set; }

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
