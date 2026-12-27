// SPDX-License-Identifier: MIT
using System.Diagnostics;

namespace Melvor.Host.Updates;

/// <summary>
/// The last step of an in-app update, run by the old version once its window is closed and its host stopped (the
/// port is free): start the new version and wait until it is up. If it fails first (won't start, or exits before
/// it is up), the previous file is put back and started again.
/// </summary>
public static class UpdateRelaunch
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(90);

    /// <param name="target">The app's file, already swapped for the new version (the old one is its .old).</param>
    /// <param name="relaunchArgs">The arguments to keep (--portable…); the new version also gets --after-update.</param>
    /// <param name="isUp">Whether the started version is up: its window (Windows), or .old removed (Linux).</param>
    /// <param name="start">Starts a file with arguments.</param>
    /// <returns>Null when the new version is up (or still starting at the timeout: it is then left to it), else what went wrong.</returns>
    public static string? Run(string target, IReadOnlyList<string> relaunchArgs, Func<Process, bool> isUp,
        Func<string, IEnumerable<string>, Process> start, TimeSpan? timeout = null)
    {
        Process started;
        try
        {
            started = start(target, relaunchArgs.Append(AppStartup.AfterUpdateFlag));
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return RestorePrevious(target, relaunchArgs, start, $"The new version would not start: {e.Message}");
        }
        using (started)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < (timeout ?? DefaultTimeout))
            {
                if (isUp(started)) return null;
                if (started.HasExited)
                    return RestorePrevious(target, relaunchArgs, start,
                        $"The new version closed (exit code {started.ExitCode}) before it started.");
                Thread.Sleep(250);
            }
        }
        // Still starting (a first start extracts the game data): .old stays until it is up and removes it.
        return null;
    }

    private static string RestorePrevious(string target, IReadOnlyList<string> relaunchArgs,
        Func<string, IEnumerable<string>, Process> start, string why)
    {
        try
        {
            UpdateInstaller.Rollback(target);
            start(target, relaunchArgs).Dispose();
            return $"{why} The previous version was put back and started again.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
                                      or InvalidOperationException)
        {
            return $"{why} Could not put the previous version back ({e.Message}): rename "
                   + $"{Path.GetFileName(UpdateInstaller.OldPath(target))} back to {Path.GetFileName(target)}.";
        }
    }
}
