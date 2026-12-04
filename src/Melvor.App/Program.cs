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

        string? gameDir = GameLocator.FindGameDir() ?? AskForGameDir();
        if (gameDir is null) return 2;

        // Just updated: the previous process has exited, but give its port a moment so the UI keeps its origin
        // (and with it localStorage: theme, settings).
        int port = AppPort(args.Contains(Updater.AfterUpdateFlag) ? TimeSpan.FromSeconds(5) : TimeSpan.Zero);
        string appVersion = AppVersion.Of(typeof(Program).Assembly);
        MainForm? form = null;
        var relaunchArgs = args.Where(a => a == "--portable").ToList();
        Microsoft.AspNetCore.Builder.WebApplication host;
        try
        {
            host = ToolHost.Build(new ToolHostOptions
            {
                GameDir = gameDir,
                CacheRoot = cacheRoot,
                Port = port,
                ListSaves = () => GameLocator.FindSaves(GameLocator.DefaultUserDataSteamDir()),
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
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            MessageBox.Show($"Could not read game data from\n{gameDir}\n\n{e.Message}", "MelvorII Companion",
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

    private static string? AskForGameDir()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "Select the Melvor Idle 2 install folder (the one containing Melvor2.exe)",
            UseDescriptionForTitle = true,
        };
        while (dlg.ShowDialog() == DialogResult.OK)
        {
            if (File.Exists(Path.Combine(dlg.SelectedPath, GameExtractor.ExeName))) return dlg.SelectedPath;
            MessageBox.Show($"{GameExtractor.ExeName} was not found in that folder.", "MelvorII Companion");
        }
        return null;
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
