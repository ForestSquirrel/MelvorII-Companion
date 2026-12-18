using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Melvor.Core.Cache;
using Melvor.Core.Extraction;
using Melvor.Host;
using Melvor.Host.Updates;
using Photino.NET;

namespace Melvor.Linux;

/// <summary>
/// Linux app: the same local host as the Windows exe, shown in a WebKitGTK window (Photino), or in the default browser
/// when WebKitGTK 4.1 isn't installed (or with --browser).
/// </summary>
internal static class Program
{
    private const string Title = "MelvorII Companion";

    /// <summary>Show the UI in the default browser instead of the app's own window.</summary>
    private const string BrowserFlag = "--browser";

    private static int Main(string[] args)
    {
        if (args.Contains("--remove-menu-entry"))
        {
            DesktopEntry.Remove();
            Console.WriteLine($"Removed {DesktopEntry.EntryPath} and its icon.");
            return 0;
        }

        // Inside an AppImage, ProcessPath is in its read-only mount; APPIMAGE is the .AppImage file itself.
        string? appImage = Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } a ? a : null;
        string self = appImage ?? Environment.ProcessPath ?? throw new InvalidOperationException("The app's own path is unknown.");
        string exeDir = Path.GetDirectoryName(self) ?? AppContext.BaseDirectory;
        bool portable = args.Contains("--portable") || File.Exists(Path.Combine(exeDir, "portable.txt"));
        string cacheRoot = GameCache.DefaultRoot(portable, exeDir);
        // App menu entry and icon (also the taskbar icon on Wayland); portable mode writes nothing outside its folder.
        if (!portable) DesktopEntry.Install(self);

        // The player's folders (settings.json) first, else Steam (native, Flatpak, Snap); no game folder found starts
        // the setup mode.
        var paths = new GamePaths(new SettingsFile(ToolHost.DefaultSettingsPath(cacheRoot)),
            () => GameLocator.FindGameDir(), GameLocator.DefaultUserDataSteamDir());

        bool relaunched = args.Contains(AppStartup.RestartFlag) || args.Contains(AppStartup.AfterUpdateFlag);
        int port = AppStartup.AppPort(relaunched ? TimeSpan.FromSeconds(5) : TimeSpan.Zero);
        string appVersion = AppVersion.Of(typeof(Program).Assembly);
        var relaunchArgs = args.Where(a => a is "--portable" or BrowserFlag).ToList();
        PhotinoWindow? window = null;
        using var quit = new CancellationTokenSource();
        // Self-update only as an AppImage: one file to replace (a build run any other way links to the releases page).
        var update = appImage is null ? null : new InAppUpdate(appImage, () => DownloadClient(appVersion));
        bool updateInstalled = false;
        Microsoft.AspNetCore.Builder.WebApplication host;
        try
        {
            host = ToolHost.Build(new ToolHostOptions
            {
                GameDir = paths.GameDir,
                CacheRoot = cacheRoot,
                Paths = paths,
                Port = port,
                ListSaves = paths.ListSaves,
                Restart = () => Restart(self, relaunchArgs, window, quit),
                PickFolder = (kind, start) => PickFolder(window, kind, start),
                UiFiles = AppStartup.EmbeddedUi(typeof(Program).Assembly),
                AppVersion = appVersion,
                UpdateAsset = UpdateChecker.LinuxAssetName,
                UpdateProgress = update is null ? null : () => update.Progress,
                StartUpdate = update is null ? null : plan => update.Start(plan, () =>
                {
                    updateInstalled = true;
                    // Give the UI a moment to show "Restarting…", then close; Main starts the new version.
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(1500);
                        if (window is not null) window.Invoke(window.Close);
                        else quit.Cancel();
                    });
                }),
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"{Title} could not start: {e.Message}");
            return 3;
        }
        host.StartAsync().GetAwaiter().GetResult();
        // This AppImage started fine: drop the previous one kept by an update (the watcher below takes that as success).
        if (appImage is not null) UpdateInstaller.CleanupAfterStart(appImage, []);
        var url = new Uri($"http://127.0.0.1:{port}/");
        try
        {
            string? why = args.Contains(BrowserFlag) ? "--browser" : WindowUnavailable();
            if (why is null)
            {
                window = CreateWindow(url, cacheRoot);
                // The GTK loop doesn't end on a signal by itself: close the window (and with it the app) on one.
                var w = window;
                using var signals = new[] { PosixSignal.SIGTERM, PosixSignal.SIGINT, PosixSignal.SIGHUP }
                    .Select(sig => PosixSignalRegistration.Create(sig, ctx => { ctx.Cancel = true; w.Invoke(w.Close); }))
                    .ToList().AsDisposable();
                window.WaitForClose();
            }
            else
            {
                Console.WriteLine($"Showing the UI in your browser ({why}).");
                RunInBrowser(url, quit.Token);
            }
        }
        finally
        {
            host.StopAsync().GetAwaiter().GetResult();
        }
        return updateInstalled && appImage is not null ? StartUpdated(appImage, relaunchArgs) : 0;
    }

    private static HttpClient DownloadClient(string appVersion)
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"MelvorIICompanion/{appVersion}");
        return http;
    }

    /// <summary>
    /// After an update swapped the AppImage (window closed, host stopped so the port is free): starts the new
    /// version and stays until it has started, which it shows by removing the previous AppImage (.old). If it
    /// fails (won't start, or exits with an error first), the previous AppImage is put back and started again.
    /// </summary>
    private static int StartUpdated(string appImage, IReadOnlyList<string> relaunchArgs)
    {
        string old = UpdateInstaller.OldPath(appImage);
        Process started;
        try
        {
            started = StartProcess(appImage, relaunchArgs.Append(AppStartup.AfterUpdateFlag));
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            Console.Error.WriteLine($"The new version would not start: {e.Message}");
            return RestorePrevious(appImage, relaunchArgs);
        }
        using (started)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < TimeSpan.FromSeconds(90))
            {
                if (!File.Exists(old)) return 0;
                // Exit code 0 before removing .old: a launcher that handed off (the AppImage runtime normally stays as
                // the app's process); keep waiting for .old to go.
                if (started.HasExited && started.ExitCode != 0)
                {
                    Console.Error.WriteLine($"The new version closed with exit code {started.ExitCode} before it started.");
                    return RestorePrevious(appImage, relaunchArgs);
                }
                Thread.Sleep(250);
            }
        }
        // Still starting (first start extracts the game data): .old stays until it has, then it removes it itself.
        return 0;
    }

    private static int RestorePrevious(string appImage, IReadOnlyList<string> relaunchArgs)
    {
        try
        {
            UpdateInstaller.Rollback(appImage);
            StartProcess(appImage, relaunchArgs).Dispose();
            Console.Error.WriteLine("Restored and restarted the previous version.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Console.Error.WriteLine($"Could not restore the previous version ({e.Message}): rename {Path.GetFileName(UpdateInstaller.OldPath(appImage))} back to {Path.GetFileName(appImage)}.");
        }
        return 1;
    }

    private static Process StartProcess(string file, IEnumerable<string> args)
    {
        CloseOnExec();
        var psi = new ProcessStartInfo(file) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(file)! };
        foreach (var x in args) psi.ArgumentList.Add(x);
        return Process.Start(psi) ?? throw new InvalidOperationException("no process was started");
    }

    /// <summary>Why the app's own window can't open (no display, or WebKitGTK 4.1 missing), or null when it can.</summary>
    private static string? WindowUnavailable()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))
            && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            return "no display";
        // Loading Photino's native library also loads what it links: WebKitGTK 4.1, GTK 3, libnotify.
        if (!NativeLibrary.TryLoad("Photino.Native", typeof(PhotinoWindow).Assembly, null, out _))
            return "WebKitGTK 4.1 (libwebkit2gtk-4.1) is not installed";
        return null;
    }

    private static PhotinoWindow CreateWindow(Uri url, string cacheRoot)
    {
        // WebKitGTK's DMA-BUF renderer paints a blank, see-through window on many VMs and some GPU drivers; the
        // fallback renderer is plenty for this UI. Set before WebKit starts its processes (they inherit it); a value
        // the player set wins.
        // .NET's SetEnvironmentVariable doesn't reach native code on Unix: libc setenv (overwrite 0 keeps theirs).
        setenv("WEBKIT_DISABLE_DMABUF_RENDERER", "1", 0);
        var w = new PhotinoWindow()
            .SetLogVerbosity(0)
            .SetTitle(Title)
            .SetUseOsDefaultSize(false)
            .SetSize(1440, 900)
            .SetMinSize(1280, 720)
            .Center()
            .Load(url);
        if (WriteIcon(cacheRoot) is { } icon) w.SetIconFile(icon);
        // UI → window, as with WebView2 on Windows (ui/src/data/hostBridge.ts).
        w.RegisterWebMessageReceivedHandler((_, message) => OnWebMessage(w, message));
        return w;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int setenv(string name, string value, int overwrite);

    [DllImport("libc", SetLastError = true)]
    private static extern int fcntl(int fd, int cmd, int arg);

    /// <summary>
    /// Keeps this process's open files out of a copy of the app it starts. The AppImage runtime opens its mount
    /// folder without close-on-exec and the app inherits it: passed on, it keeps the old AppImage mounted (and its
    /// runtime running) for as long as the new copy runs. This process is about to quit, so its own files stay usable.
    /// </summary>
    private static void CloseOnExec()
    {
        const int F_SETFD = 2, FD_CLOEXEC = 1;
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries("/proc/self/fd"))
                if (int.TryParse(Path.GetFileName(entry), System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out int fd) && fd > 2)
                    _ = fcntl(fd, F_SETFD, FD_CLOEXEC);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // No /proc: the copy inherits them, as before.
        }
    }

    /// <summary>The window icon, written next to the cache (Photino takes a file path).</summary>
    private static string? WriteIcon(string cacheRoot)
    {
        try
        {
            using var png = typeof(Program).Assembly.GetManifestResourceStream("app.png");
            if (png is null) return null;
            string path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(cacheRoot))!, "icon.png");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var f = File.Create(path)) png.CopyTo(f);
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary><c>{ "type": "uiScale", "factor": 1.15 }</c> zooms the page; <c>{ "type": "openExternal", "url": … }</c> opens the browser.</summary>
    private static void OnWebMessage(PhotinoWindow w, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type)) return;
            switch (type.GetString())
            {
                case "uiScale" when root.TryGetProperty("factor", out var factor) && factor.TryGetDouble(out double f):
                    w.Zoom = (int)Math.Round(Math.Clamp(f, 0.5, 2.0) * 100);
                    break;
                case "openExternal" when root.TryGetProperty("url", out var u) && u.GetString() is { } link:
                    OpenExternal(link);
                    break;
            }
        }
        catch (JsonException)
        {
            // Not a message for us.
        }
    }

    /// <summary>http(s) links only, in the default browser.</summary>
    private static bool OpenExternal(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || (u.Scheme != "https" && u.Scheme != "http")) return false;
        try
        {
            var psi = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
            psi.ArgumentList.Add(u.ToString());
            Process.Start(psi)?.Dispose();
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false; // no xdg-open
        }
    }

    /// <summary>The GTK folder picker (Photino runs it on the window's thread); null when cancelled or there is no window.</summary>
    private static string? PickFolder(PhotinoWindow? window, string kind, string? start)
    {
        if (window is null) return null;
        string title = kind == "game"
            ? $"Select the Melvor Idle 2 install folder (the one containing {GameExtractor.BinaryName})"
            : "Select the Melvor Idle 2 save folder";
        var picked = window.ShowOpenFolder(title, start is not null && Directory.Exists(start) ? start : null);
        return picked is { Length: > 0 } ? picked[0] : null;
    }

    /// <summary>Starts a new copy of the app (it waits for this one's port) and closes this one.</summary>
    private static void Restart(string self, IReadOnlyList<string> relaunchArgs, PhotinoWindow? window, CancellationTokenSource quit)
    {
        StartProcess(self, relaunchArgs.Append(AppStartup.RestartFlag)).Dispose();
        // Let the API answer the request before the window (and the host with it) goes away.
        _ = Task.Run(async () =>
        {
            await Task.Delay(400);
            if (window is not null) window.Invoke(window.Close);
            else quit.Cancel();
        });
    }

    /// <summary>Opens the UI in the default browser and serves it until Ctrl+C, SIGTERM or a restart.</summary>
    private static void RunInBrowser(Uri url, CancellationToken quit)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(quit);
        using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx => { ctx.Cancel = true; stop.Cancel(); });
        using var sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, ctx => { ctx.Cancel = true; stop.Cancel(); });
        if (!OpenExternal(url.ToString())) Console.WriteLine("Could not open a browser.");
        Console.WriteLine($"{Title} is running at {url} (Ctrl+C to quit).");
        stop.Token.WaitHandle.WaitOne();
    }
}

internal static class DisposableExtensions
{
    /// <summary>Disposes every item together (a using over several registrations).</summary>
    public static IDisposable AsDisposable(this IReadOnlyList<IDisposable> items) => new All(items);

    private sealed class All(IReadOnlyList<IDisposable> items) : IDisposable
    {
        public void Dispose()
        {
            foreach (var d in items) d.Dispose();
        }
    }
}
