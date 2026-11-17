using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// Which save the tool syncs with. Never guesses between several characters:
/// remembered choice if it still exists → the only save if there is exactly one → none (UI asks).
/// </summary>
public sealed class SaveSelection
{
    private readonly Func<IReadOnlyList<FileInfo>> _listFiles;
    private readonly string _settingsPath;
    private readonly ToolSettings _settings;
    private readonly Lock _lock = new();

    public SaveSelection(Func<IReadOnlyList<FileInfo>> listFiles, string settingsPath)
    {
        _listFiles = listFiles;
        _settingsPath = settingsPath;
        _settings = ToolSettings.Load(settingsPath);

        var files = listFiles();
        if (_settings.SelectedSaveId is { } id && files.Any(f => SaveCatalog.IdFromPath(f.FullName) == id))
            SelectedId = id;
        else if (files.Count == 1)
            Select(SaveCatalog.IdFromPath(files[0].FullName));
    }

    public string? SelectedId { get; private set; }

    public IReadOnlyList<SaveInfo> List() => SaveCatalog.Describe(_listFiles());

    /// <summary>Path of the selected save, or null if none is selected or it was deleted.</summary>
    public string? SelectedPath()
    {
        string? id = SelectedId;
        return id is null ? null : _listFiles().FirstOrDefault(f => SaveCatalog.IdFromPath(f.FullName) == id)?.FullName;
    }

    /// <returns>False if no save with that id exists.</returns>
    public bool Select(string id)
    {
        if (!_listFiles().Any(f => SaveCatalog.IdFromPath(f.FullName) == id)) return false;
        lock (_lock)
        {
            SelectedId = id;
            _settings.SelectedSaveId = id;
            _settings.Save(_settingsPath);
        }
        return true;
    }
}
