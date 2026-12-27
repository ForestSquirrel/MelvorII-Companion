// SPDX-License-Identifier: MIT
namespace Melvor.Host.Updates;

/// <summary>
/// An update the running app installs itself (the Linux AppImage), with its progress for the UI: download next to
/// the app as <c>&lt;file&gt;.new</c>, check GitHub's SHA-256, make it executable, then swap it in, keeping the old
/// file as <c>&lt;file&gt;.old</c> until the new version has started. Restarting (and putting the old file back if the
/// new one won't start) is the app's.
/// </summary>
/// <param name="swapInPlace">
/// Swap while the app runs (Linux: the AppImage keeps reading its old file through its mount). False leaves the
/// verified <c>.new</c> for a helper to swap once the app has exited (Windows: a single-file exe loads parts of
/// itself from its path as it goes, so it must not run from a path that changes).
/// </param>
public sealed class InAppUpdate(string target, Func<HttpClient> http, bool swapInPlace = true)
{
    private readonly object _lock = new();
    private UpdateProgressDto _progress = new("idle", 0, 0, null);
    private bool _running;

    public UpdateProgressDto Progress
    {
        get
        {
            lock (_lock) return _progress;
        }
    }

    /// <summary>
    /// Starts installing <paramref name="plan"/> in the background and returns null, or returns why it can't. Once
    /// the new file is in place, <paramref name="installed"/> runs (the app closes and restarts).
    /// </summary>
    public string? Start(UpdatePlan plan, Action installed)
    {
        if (!plan.DownloadUrl.StartsWith(UpdateChecker.DownloadPrefix, StringComparison.Ordinal))
            return $"Refusing to download from outside {UpdateChecker.DownloadPrefix}";
        if (!UpdateInstaller.CanWriteNextTo(target))
            return $"The folder {Path.GetDirectoryName(target)} can't be written to. Download the new version from the releases page instead.";
        lock (_lock)
        {
            if (_running) return "The update is already running.";
            _running = true;
            _progress = new("downloading", 0, plan.Size, null);
        }
        _ = Task.Run(() => RunAsync(plan, installed));
        return null;
    }

    /// <summary>The whole install; the returned task never faults (a failure is the "failed" phase).</summary>
    internal async Task RunAsync(UpdatePlan plan, Action installed)
    {
        string @new = UpdateInstaller.NewPath(target);
        try
        {
            using (var client = http())
                await UpdateInstaller.DownloadAsync(client, plan.DownloadUrl, @new,
                    (done, total) => Set("downloading", done, total > 0 ? total : plan.Size));
            Set("verifying", plan.Size, plan.Size);
            if (!UpdateInstaller.Verify(@new, plan.Sha256))
                throw new IOException("The download does not match GitHub's SHA-256: it was not installed.");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(@new, File.GetUnixFileMode(target)
                    | UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
            if (swapInPlace)
            {
                Set("installing", plan.Size, plan.Size);
                UpdateInstaller.Swap(target);
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException)
        {
            try
            {
                if (File.Exists(@new)) File.Delete(@new);
            }
            catch (Exception e2) when (e2 is IOException or UnauthorizedAccessException)
            {
                // Left for the next attempt to overwrite.
            }
            Fail(e is TaskCanceledException ? "The download timed out." : e.Message);
            return;
        }
        Set("restarting", plan.Size, plan.Size);
        installed();
    }

    private void Set(string phase, long done, long total)
    {
        lock (_lock) _progress = new(phase, done, total, null);
    }

    private void Fail(string error)
    {
        lock (_lock)
        {
            _progress = _progress with { Phase = "failed", Error = error };
            _running = false;
        }
    }
}
