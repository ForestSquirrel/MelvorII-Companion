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
        string self = Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } appImage ? appImage
            : Environment.ProcessPath ?? throw new InvalidOperationException("The app's own path is unknown.");
        string exeDir = Path.GetDirectoryName(self) ?? AppContext.BaseDirectory;
        bool portable = args.Contains("--portable") || File.Exists(Path.Combine(exeDir, "portable.txt"));
        string cacheRoot = GameCache.DefaultRoot(portable, exeDir);
        // App menu entry and icon (also the taskbar icon on Wayland); portable mode writes nothing outside its folder.
        if (!portable) DesktopEntry.Install(self);

        // The player's folders (settings.json) first, else Steam (native, Flatpak, Snap); no game folder found starts
        // the setup mode.
        var paths = new GamePaths(new SettingsFile(ToolHost.DefaultSettingsPath(cacheRoot)),
            () => GameLocator.FindGameDir(), GameLocator.DefaultUserDataSteamDir());

        int port = AppStartup.AppPort(args.Contains(AppStartup.RestartFlag) ? TimeSpan.FromSeconds(5) : TimeSpan.Zero);
        string appVersion = AppVersion.Of(typeof(Program).Assembly);
        var relaunchArgs = args.Where(a => a is "--portable" or BrowserFlag).ToList();
        PhotinoWindow? window = null;
        using var quit = new CancellationTokenSource();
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
                // No self-update yet: the UI shows a new version with a link to its release.
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"{Title} could not start: {e.Message}");
            return 3;
        }
        host.StartAsync().GetAwaiter().GetResult();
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
        return 0;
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
        var psi = new ProcessStartInfo(self) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(self)! };
        foreach (var a in relaunchArgs.Append(AppStartup.RestartFlag)) psi.ArgumentList.Add(a);
        Process.Start(psi)?.Dispose();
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
