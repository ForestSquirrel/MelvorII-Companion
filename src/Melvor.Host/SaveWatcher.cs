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
    private int _failures;

    /// <summary>Consecutive failed reads of the same save before the error is reported (the game rewrites it constantly).</summary>
    public const int FailuresBeforeError = 3;

    public SaveFile? Current { get; private set; }
    public Dictionary<string, long> Bank { get; private set; } = [];
    /// <summary>Items the game counts as found (bank statistic BankItemFound &gt; 0).</summary>
    public HashSet<string> Found { get; private set; } = [];
    public DateTime? ReadAtUtc { get; private set; }
    public string? Error { get; private set; }
    public bool Reading => _busy != 0;
    public event Action? Changed;

    public SaveWatcher(Func<string?> findSave, TimeSpan interval)
    {
        _findSave = findSave;
        _timer = new Timer(_ => Poll(), null, TimeSpan.Zero, interval);
    }

    /// <summary>Path of the save currently loaded (null when none).</summary>
    public string? LoadedPath => _lastPath;

    public void Poll()
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0) return;
        string? path = null;
        try
        {
            path = _findSave();
            if (path is null)
            {
                if (_lastPath is not null || Current is not null)
                {
                    (Current, Bank, Found, ReadAtUtc, Error, _lastPath) = (null, [], [], null, null, null);
                    Changed?.Invoke();
                }
                return;
            }
            var write = File.GetLastWriteTimeUtc(path);
            if (path == _lastPath && write == _lastWrite) return;
            var save = SaveFile.Load(path);
            var bank = save.ReadBank();
            var found = save.ReadFoundItems();
            (Bank, Found, Current) = (bank, found, save);
            (_lastPath, _lastWrite, ReadAtUtc, Error, _failures) = (path, write, DateTime.UtcNow, null, 0);
            Changed?.Invoke();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or EndOfStreamException or KeyNotFoundException)
        {
            if (path == _lastPath && Current is not null && ++_failures < FailuresBeforeError)
                return; // transient (mid-replace): keep the last good read silently, retry next poll
            Error = e.Message;
            if (path != _lastPath)
            {
                // Switched to a save we can't read: never keep showing the previous character.
                (Current, Bank, Found, ReadAtUtc, _lastPath) = (null, [], [], null, path);
                _lastWrite = default;
                Changed?.Invoke();
            }
            // Same save: keep the last good read (the game may be mid-write); retried next poll.
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    public void Dispose() => _timer.Dispose();
}
