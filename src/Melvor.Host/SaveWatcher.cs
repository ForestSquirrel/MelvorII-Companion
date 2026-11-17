using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// Polls the newest save's modification time and re-reads it on change (read-only).
/// Polling, not FileSystemWatcher, so it also works across WSL's /mnt/c during development.
/// </summary>
public sealed class SaveWatcher : IDisposable
{
    private readonly Func<string?> _findSave;
    private readonly Timer _timer;
    private DateTime _lastWrite;
    private string? _lastPath;
    private int _busy;

    public SaveFile? Current { get; private set; }
    public Dictionary<string, long> Bank { get; private set; } = [];
    public DateTime? ReadAtUtc { get; private set; }
    public string? Error { get; private set; }
    public bool Reading => _busy != 0;
    public event Action? Changed;

    public SaveWatcher(Func<string?> findSave, TimeSpan interval)
    {
        _findSave = findSave;
        _timer = new Timer(_ => Poll(), null, TimeSpan.Zero, interval);
    }

    public void Poll()
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0) return;
        try
        {
            string? path = _findSave();
            if (path is null) return;
            var write = File.GetLastWriteTimeUtc(path);
            if (path == _lastPath && write == _lastWrite) return;
            var save = SaveFile.Load(path);
            Bank = save.ReadBank();
            Current = save;
            (_lastPath, _lastWrite, ReadAtUtc, Error) = (path, write, DateTime.UtcNow, null);
            Changed?.Invoke();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or EndOfStreamException or KeyNotFoundException)
        {
            // Keep the last good read; report the problem in the status.
            Error = e.Message;
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    public void Dispose() => _timer.Dispose();
}
