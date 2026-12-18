using Melvor.Core.Cache;
using Melvor.Core.Extraction;
using Melvor.Host;
using Melvor.Host.Updates;
using Microsoft.Web.WebView2.Core;

namespace Melvor.App;

internal static class Program
{
    private const string WebView2Download = "https://developer.microsoft.com/microsoft-edge/webview2/";

    [STAThread]
    private static int Main(string[] args)
    {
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
        bool relaunched = args.Contains(AppStartup.AfterUpdateFlag) || args.Contains(AppStartup.RestartFlag);
        int port = AppStartup.AppPort(relaunched ? TimeSpan.FromSeconds(5) : TimeSpan.Zero);
        string appVersion = AppVersion.Of(typeof(Program).Assembly);
        MainForm? form = null;
        var relaunchArgs = args.Where(a => a == "--portable").ToList();
        string? exe = Environment.ProcessPath;
        var update = exe is null ? null : new InAppUpdate(exe, () => DownloadClient(appVersion));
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
                Restart = () => Restart(relaunchArgs, () => form),
                PickFolder = (kind, start) => PickFolder(form, kind, start),
                UiFiles = AppStartup.EmbeddedUi(typeof(Program).Assembly),
                AppVersion = appVersion,
                UpdateProgress = update is null ? null : () => update.Progress,
                StartUpdate = update is null ? null : plan => update.Start(plan, () =>
                {
                    updateInstalled = true;
                    // Give the UI a moment to show "Restarting…", then close; Main starts the new version.
                    form?.BeginInvoke(async () =>
                    {
                        await Task.Delay(1500);
                        form.Close();
                    });
                }),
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
        // This exe started fine: drop the previous one kept by an update (retried: the old version runs until it has
        // seen this window), and the updater copies older versions left in %TEMP%.
        if (exe is not null) _ = UpdateInstaller.CleanupAfterStartAsync(exe, UpdaterLeftovers());
        try
        {
            form = new MainForm(new Uri($"http://127.0.0.1:{port}/"));
            Application.Run(form);
        }
        finally
        {
            host.StopAsync().GetAwaiter().GetResult();
        }
        return updateInstalled && exe is not null ? StartUpdated(exe, relaunchArgs) : 0;
    }

    private static HttpClient DownloadClient(string appVersion)
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"MelvorIICompanion/{appVersion}");
        return http;
    }

    /// <summary>
    /// After an update swapped the exe (window closed, host stopped): starts the new version and waits for its
    /// window; puts the old exe back and restarts it if the new one fails first.
    /// </summary>
    private static int StartUpdated(string exe, IReadOnlyList<string> relaunchArgs)
    {
        string? error = UpdateRelaunch.Run(exe, relaunchArgs, p =>
        {
            p.Refresh();
            return !p.HasExited && p.MainWindowHandle != IntPtr.Zero;
        }, StartProcess);
        if (error is null) return 0;
        MessageBox.Show($"The update to the new version failed.\n\n{error}", "MelvorII Companion", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return 1;
    }

    private static System.Diagnostics.Process StartProcess(string file, IEnumerable<string> args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(file)! };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return System.Diagnostics.Process.Start(psi) ?? throw new InvalidOperationException("no process was started");
    }

    /// <summary>Copies of the console updater (versions up to 0.7.0) left in %TEMP% by earlier updates.</summary>
    private static List<string> UpdaterLeftovers()
    {
        try
        {
            return Directory.EnumerateFiles(Path.GetTempPath(), "MelvorIICompanionUpdater*.exe").ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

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
        foreach (var a in relaunchArgs.Append(AppStartup.RestartFlag)) psi.ArgumentList.Add(a);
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
}
