using System.Net;
using System.Net.Sockets;
using Melvor.Core.Cache;
using Melvor.Core.Extraction;
using Melvor.Host;
using Melvor.Host.Updates;
using Microsoft.Extensions.FileProviders;
using Microsoft.Web.WebView2.Core;

namespace Melvor.App;

internal static class Program
{
    private const string WebView2Download = "https://developer.microsoft.com/microsoft-edge/webview2/";

    [STAThread]
    private static int Main(string[] args)
    {
        // The updater copy (see Updater): a console window, no UI, no game data.
        if (args.Contains(Updater.Flag)) return Updater.Run(args);

        ApplicationConfiguration.Initialize();

        // WebView2 ships with Windows 11 and comes with Edge updates on Windows 10; explain if missing.
        try
        {
            CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show($"MelvorII Companion needs the Microsoft Edge WebView2 Runtime.\n\nInstall it from:\n{WebView2Download}",
                "WebView2 Runtime missing", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        string exeDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        bool portable = args.Contains("--portable") || File.Exists(Path.Combine(exeDir, "portable.txt"));
        string cacheRoot = GameCache.DefaultRoot(portable, exeDir);

        // The player's folders (settings.json) first, else Steam. No game folder found starts the app in its setup
        // mode, which asks for the folders.
        var paths = new GamePaths(new SettingsFile(ToolHost.DefaultSettingsPath(cacheRoot)),
            () => GameLocator.FindGameDir(SteamRoots()), GameLocator.DefaultUserDataSteamDir());

        // Just updated or restarted: the previous process is exiting, but give its port a moment so the UI keeps its
        // origin (and with it localStorage: theme, settings).
        bool relaunched = args.Contains(Updater.AfterUpdateFlag) || args.Contains(RestartFlag);
        int port = AppPort(relaunched ? TimeSpan.FromSeconds(5) : TimeSpan.Zero);
        string appVersion = AppVersion.Of(typeof(Program).Assembly);
        MainForm? form = null;
        var relaunchArgs = args.Where(a => a == "--portable").ToList();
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
                Restart = () => Restart(relaunchArgs, () => form),
                PickFolder = (kind, start) => PickFolder(form, kind, start),
                UiFiles = EmbeddedUi(),
                AppVersion = appVersion,
                StartUpdate = plan => Updater.Launch(plan, appVersion, relaunchArgs, () =>
                    // Let the API answer the request before the window (and the host with it) goes away.
                    form?.BeginInvoke(async () =>
                    {
                        await Task.Delay(400);
                        form.Close();
                    })),
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Unreadable game data starts the setup mode; this is the host itself failing (settings, cache folder).
            MessageBox.Show($"MelvorII Companion could not start.\n\n{e.Message}", "MelvorII Companion",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 3;
        }
        host.StartAsync().GetAwaiter().GetResult();
        // This exe started fine: drop the previous one kept by an update, and old updater copies.
        if (Environment.ProcessPath is { } self) UpdateInstaller.CleanupAfterStart(self, Updater.Leftovers());
        try
        {
            form = new MainForm(new Uri($"http://127.0.0.1:{port}/"));
            Application.Run(form);
        }
        finally
        {
            host.StopAsync().GetAwaiter().GetResult();
        }
        return 0;
    }

    private static IFileProvider? EmbeddedUi()
    {
        var provider = new ManifestEmbeddedFileProvider(typeof(Program).Assembly, "wwwroot");
        return provider.GetFileInfo("index.html").Exists ? provider : null;
    }

    /// <summary>Passed to the new process by <see cref="Restart"/>: wait for the port like after an update.</summary>
    private const string RestartFlag = "--restart";

    /// <summary>Steam's folder from the registry (any drive), then Program Files.</summary>
    private static IEnumerable<string?> SteamRoots()
    {
        yield return RegistryString(Microsoft.Win32.Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath")?.Replace('/', '\\');
        yield return RegistryString(Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
        yield return RegistryString(Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");
        foreach (string root in GameLocator.CandidateSteamRoots()) yield return root;
    }

    private static string? RegistryString(Microsoft.Win32.RegistryKey hive, string key, string name)
    {
        try
        {
            using var k = hive.OpenSubKey(key);
            return k?.GetValue(name) as string;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>Starts a new copy of the app (it waits for this one's port) and closes this one.</summary>
    private static void Restart(IReadOnlyList<string> relaunchArgs, Func<MainForm?> form)
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("The app's own path is unknown.");
        var psi = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        foreach (var a in relaunchArgs.Append(RestartFlag)) psi.ArgumentList.Add(a);
        System.Diagnostics.Process.Start(psi)?.Dispose();
        // Let the API answer the request before the window (and the host with it) goes away.
        form()?.BeginInvoke(async () =>
        {
            await Task.Delay(400);
            form()?.Close();
        });
    }

    /// <summary>The Windows folder picker, on the window's thread; null when cancelled or there is no window.</summary>
    private static string? PickFolder(MainForm? form, string kind, string? start)
    {
        if (form is null || form.IsDisposed) return null;
        return (string?)form.Invoke(() =>
        {
            using var dlg = new FolderBrowserDialog
            {
                Description = kind == "game"
                    ? $"Select the Melvor Idle 2 install folder (the one containing {GameExtractor.ExeName})"
                    : "Select the Melvor Idle 2 save folder",
                UseDescriptionForTitle = true,
                InitialDirectory = start is not null && Directory.Exists(start) ? start : "",
            };
            return dlg.ShowDialog(form) == DialogResult.OK ? dlg.SelectedPath : null;
        });
    }

    /// <summary>
    /// The same port on every launch when it's free: the page's origin (http://127.0.0.1:port) is what WebView2 keys
    /// its localStorage by, so a new port each launch would forget the theme and every other UI setting.
    /// </summary>
    private const int PreferredPort = 51770;

    private static int AppPort(TimeSpan wait)
    {
        var until = DateTime.UtcNow + wait;
        while (true)
        {
            try
            {
                using var l = new TcpListener(IPAddress.Loopback, PreferredPort);
                l.Start();
                return PreferredPort;
            }
            catch (SocketException)
            {
                if (DateTime.UtcNow >= until) return FreePort();
                Thread.Sleep(250);
            }
        }
    }

    private static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }
}
