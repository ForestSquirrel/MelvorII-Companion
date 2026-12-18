using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Melvor.Host;
using Melvor.Host.Updates;

namespace Melvor.App;

/// <summary>
/// Self-update. The app copies its own exe to %TEMP%\MelvorIICompanionUpdater.exe and starts it with
/// <c>--self-update</c>; that copy opens a console window, waits for (or kills) the app, downloads the release
/// next to the app's exe, checks its SHA-256 against GitHub's, swaps it in (the old exe kept as .old) and
/// starts the new version. Any failure puts the old exe back and restarts it.
/// </summary>
internal static class Updater
{
    public const string Flag = "--self-update";
    public const string AfterUpdateFlag = AppStartup.AfterUpdateFlag;
    private const string UpdaterName = "MelvorIICompanionUpdater";
    private const string AppName = "MelvorII Companion";

    /// <summary>Copies of the updater left in %TEMP% by earlier updates.</summary>
    public static IEnumerable<string> Leftovers()
    {
        try
        {
            return Directory.EnumerateFiles(Path.GetTempPath(), UpdaterName + "*.exe").ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// Called by the running app: starts the updater, then (via <paramref name="closeApp"/>) closes the app.
    /// Returns an error message instead when the update can't be done from here.
    /// </summary>
    public static string? Launch(UpdatePlan plan, string currentVersion, IEnumerable<string> relaunchArgs, Action closeApp)
    {
        string? exe = Environment.ProcessPath;
        if (exe is null) return "Could not find the app's own exe.";
        if (!UpdateInstaller.CanWriteNextTo(exe))
            return $"The folder {Path.GetDirectoryName(exe)} can't be written to. Download the new version from the releases page instead.";

        string updater = Path.Combine(Path.GetTempPath(), UpdaterName + ".exe");
        try
        {
            File.Copy(exe, updater, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // An earlier updater still running or locked: use a fresh name.
            updater = Path.Combine(Path.GetTempPath(), $"{UpdaterName}-{Guid.NewGuid():N}.exe");
            try
            {
                File.Copy(exe, updater);
            }
            catch (Exception e2) when (e2 is IOException or UnauthorizedAccessException)
            {
                return $"Could not prepare the updater: {e2.Message}";
            }
        }

        var psi = new ProcessStartInfo(updater) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() };
        foreach (var a in new[]
                 {
                     Flag, "--pid", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                     "--target", exe, "--from", currentVersion, "--version", plan.Version, "--url", plan.DownloadUrl,
                     "--sha256", plan.Sha256, "--size", plan.Size.ToString(System.Globalization.CultureInfo.InvariantCulture),
                 })
            psi.ArgumentList.Add(a);
        psi.ArgumentList.Add("--");
        foreach (var a in relaunchArgs) psi.ArgumentList.Add(a);
        try
        {
            Process.Start(psi)?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
        {
            return $"Could not start the updater: {e.Message}";
        }
        closeApp();
        return null;
    }

    // ---- the updater process ----

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllocConsole();

    private sealed record Args(int Pid, string Target, string From, string Version, string Url, string Sha256, long Size, List<string> Relaunch);

    /// <summary>Entry point of the updater copy (<c>--self-update ...</c>).</summary>
    public static int Run(string[] argv)
    {
        AllocConsole();
        Console.OutputEncoding = Encoding.UTF8;
        Console.Title = $"{AppName} Updater";

        Args a;
        try
        {
            a = ParseArgs(argv);
        }
        catch (ArgumentException e)
        {
            Fail($"Bad updater arguments: {e.Message}");
            return Pause(1);
        }

        Header($"{AppName} updater: {a.From} → {a.Version}");
        Log($"App:    {a.Target}");
        Log($"Source: {a.Url}");
        Console.WriteLine();

        if (!a.Url.StartsWith(UpdateChecker.DownloadPrefix, StringComparison.Ordinal))
        {
            Fail($"Refusing to download from outside {UpdateChecker.DownloadPrefix}");
            return Pause(1);
        }

        // 1. Close the app.
        Step(1, $"Closing {AppName} (pid {a.Pid})");
        try
        {
            CloseApp(a.Pid, a.Target);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Fail($"Could not close the app: {e.Message}");
            Warn("Close it yourself and run the update again.");
            return Pause(1);
        }
        Ok("closed");

        string newExe = UpdateInstaller.NewPath(a.Target);
        try
        {
            // 2. Download.
            Step(2, $"Downloading {UpdateChecker.AssetName} {a.Version}" + (a.Size > 0 ? $" ({Mb(a.Size)})" : ""));
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd($"MelvorIICompanion/{a.From}");
                var bar = new ProgressBar(a.Size);
                UpdateInstaller.DownloadAsync(http, a.Url, newExe, bar.Report).GetAwaiter().GetResult();
                bar.Finish();
            }

            // 3. Verify.
            Step(3, "Verifying SHA-256");
            string got = UpdateInstaller.Sha256Of(newExe);
            Log($"expected {a.Sha256}");
            Log($"got      {got}");
            if (!string.Equals(got, a.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new UpdateFailed("The download does not match GitHub's SHA-256: it was not installed.");
            Ok("match");

            // 4. Swap.
            Step(4, "Installing");
            UpdateInstaller.Swap(a.Target);
            Log($"previous version kept as {Path.GetFileName(UpdateInstaller.OldPath(a.Target))} until the new one starts");
            Ok("installed");
        }
        catch (Exception e) when (e is UpdateFailed or HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException)
        {
            Fail(e is TaskCanceledException ? "The download timed out." : e.Message);
            return RestoreAndRestart(a);
        }

        // 5. Restart.
        Step(5, $"Starting {AppName} {a.Version}");
        Process started;
        try
        {
            started = Start(a.Target, a.Relaunch.Append(AfterUpdateFlag));
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            Fail($"The new version would not start: {e.Message}");
            return RestoreAndRestart(a);
        }
        using (started)
        {
            Log("waiting for its window");
            switch (WaitForWindow(started, TimeSpan.FromSeconds(90)))
            {
                case Startup.Exited:
                    Fail($"The new version closed before its window opened (exit code {started.ExitCode}).");
                    return RestoreAndRestart(a);
                case Startup.Up:
                    Ok("started");
                    RemoveOld(a.Target);
                    break;
                default:
                    Warn($"still starting after 90 s; {Path.GetFileName(UpdateInstaller.OldPath(a.Target))} is kept for now");
                    break;
            }
        }
        Console.WriteLine();
        Header($"Updated to {a.Version}.");
        for (int s = 3; s > 0; s--)
        {
            Console.Write($"\rThis window closes in {s} s… ");
            Thread.Sleep(1000);
        }
        return 0;
    }

    private static int RestoreAndRestart(Args a)
    {
        Console.WriteLine();
        Warn("Restoring the previous version…");
        try
        {
            UpdateInstaller.Rollback(a.Target);
            Ok($"restored {a.From}");
            Start(a.Target, a.Relaunch).Dispose();
            Ok($"{AppName} {a.From} started again");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Fail($"Could not restore it: {e.Message}");
            Warn($"If {Path.GetFileName(a.Target)} is missing, rename {Path.GetFileName(UpdateInstaller.OldPath(a.Target))} back to it.");
        }
        Console.WriteLine();
        Warn($"The update failed. You can download it yourself from {UpdateChecker.ReleasesPage}");
        return Pause(1);
    }

    private static void CloseApp(int pid, string target)
    {
        Process p;
        try
        {
            p = Process.GetProcessById(pid);
        }
        catch (ArgumentException)
        {
            return; // already gone
        }
        using (p)
        {
            // The pid may have been reused by another program once the app exited: only touch our own exe.
            string? path = null;
            try { path = p.MainModule?.FileName; }
            catch (System.ComponentModel.Win32Exception) { }
            if (path is not null && !string.Equals(Path.GetFullPath(path), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                return;
            if (p.WaitForExit(TimeSpan.FromSeconds(10))) return;
            Warn("still running after 10 s, killing it");
            p.Kill(entireProcessTree: true);
            if (!p.WaitForExit(TimeSpan.FromSeconds(10)))
                throw new InvalidOperationException("the process did not exit");
        }
    }

    private static Process Start(string exe, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        foreach (var x in args) psi.ArgumentList.Add(x);
        return Process.Start(psi) ?? throw new InvalidOperationException("no process was started");
    }

    private enum Startup { Up, Exited, TimedOut }

    /// <summary>
    /// The app opens its window only once its host is up (game data loaded), in every version, old ones included:
    /// that is the sign the new exe works and the previous one can go.
    /// </summary>
    private static Startup WaitForWindow(Process p, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < timeout)
        {
            if (p.HasExited) return Startup.Exited;
            p.Refresh();
            if (p.MainWindowHandle != IntPtr.Zero) return Startup.Up;
            Thread.Sleep(250);
        }
        return Startup.TimedOut;
    }

    private static void RemoveOld(string target)
    {
        string old = UpdateInstaller.OldPath(target);
        if (!File.Exists(old)) return;
        try
        {
            File.Delete(old);
            Ok($"removed {Path.GetFileName(old)}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Warn($"could not remove {Path.GetFileName(old)} ({e.Message}); the app removes it on its next start");
        }
    }

    private static Args ParseArgs(string[] argv)
    {
        var d = new Dictionary<string, string>();
        var relaunch = new List<string>();
        for (int i = 0; i < argv.Length; i++)
        {
            if (argv[i] == Flag) continue;
            if (argv[i] == "--")
            {
                relaunch.AddRange(argv[(i + 1)..]);
                break;
            }
            if (!argv[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= argv.Length)
                throw new ArgumentException($"unexpected '{argv[i]}'");
            d[argv[i][2..]] = argv[++i];
        }
        string Get(string k) => d.TryGetValue(k, out var v) ? v : throw new ArgumentException($"--{k} is missing");
        return new Args(int.Parse(Get("pid"), System.Globalization.CultureInfo.InvariantCulture), Get("target"), Get("from"),
            Get("version"), Get("url"), Get("sha256"),
            long.Parse(Get("size"), System.Globalization.CultureInfo.InvariantCulture), relaunch);
    }

    // ---- console output ----

    private static int Pause(int code)
    {
        Console.WriteLine();
        Console.Write("Press any key to close this window.");
        try { Console.ReadKey(intercept: true); }
        catch (InvalidOperationException) { }
        return code;
    }

    private static void Write(ConsoleColor color, string text)
    {
        var prev = Console.ForegroundColor;
        Console.ForegroundColor = color;
        Console.WriteLine(text);
        Console.ForegroundColor = prev;
    }

    private static void Header(string s) => Write(ConsoleColor.Cyan, s);
    private static void Step(int n, string s) => Write(ConsoleColor.White, $"[{n}/5] {s}…");
    private static void Log(string s) => Write(ConsoleColor.DarkGray, "      " + s);
    private static void Ok(string s) => Write(ConsoleColor.Green, "      ✓ " + s);
    private static void Warn(string s) => Write(ConsoleColor.Yellow, "      ! " + s);
    private static void Fail(string s) => Write(ConsoleColor.Red, "      ✗ " + s);

    private static string Mb(long bytes) => $"{bytes / 1048576.0:0.0} MB";

    private sealed class UpdateFailed(string message) : Exception(message);

    /// <summary>A one-line <c>[████░░░░] 45%  28.1 / 62.7 MB  5.2 MB/s</c> bar, redrawn at most 10 times a second.</summary>
    private sealed class ProgressBar(long expected)
    {
        private const int Width = 32;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private long _lastDraw = -1000, _done, _total;

        public void Report(long done, long total)
        {
            (_done, _total) = (done, total);
            if (_clock.ElapsedMilliseconds - _lastDraw < 100) return;
            _lastDraw = _clock.ElapsedMilliseconds;
            Draw(done, total > 0 ? total : expected);
        }

        public void Finish()
        {
            Draw(_done, _total > 0 ? _total : expected);
            Console.WriteLine();
        }

        private void Draw(long done, long total)
        {
            double f = total > 0 ? Math.Clamp((double)done / total, 0, 1) : 0;
            int fill = (int)Math.Round(f * Width);
            double speed = done / Math.Max(_clock.Elapsed.TotalSeconds, 0.001);
            string size = total > 0 ? $"{done / 1048576.0,5:0.0} / {Mb(total)}" : Mb(done);
            Console.Write($"\r      [{new string('█', fill)}{new string('░', Width - fill)}] {f * 100,3:0}%  {size}  {Mb((long)speed)}/s   ");
        }
    }
}
