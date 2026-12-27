// SPDX-License-Identifier: MIT
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Microsoft.Extensions.FileProviders;

namespace Melvor.Host;

/// <summary>Startup pieces shared by the desktop apps (Windows WebView2, Linux WebKitGTK).</summary>
public static class AppStartup
{
    /// <summary>Passed to the new process by a restart: wait for the port like after an update.</summary>
    public const string RestartFlag = "--restart";

    /// <summary>
    /// The same port on every launch when it's free: the page's origin (http://127.0.0.1:port) is what the webview keys
    /// its localStorage by, so a new port each launch would forget the theme and every other UI setting.
    /// </summary>
    public const int PreferredPort = 51770;

    /// <summary>
    /// <see cref="PreferredPort"/>, waiting up to <paramref name="wait"/> for it (a restarting app's previous process
    /// still holds it); else any free port.
    /// </summary>
    /// <summary>Passed to the new version an update starts: it waits for the old one's port, as on a restart.</summary>
    public const string AfterUpdateFlag = "--after-update";

    public static int AppPort(TimeSpan wait)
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

    /// <summary>The React build embedded in <paramref name="app"/> (src/EmbedUi.targets), or null when it wasn't built.</summary>
    public static IFileProvider? EmbeddedUi(Assembly app)
    {
        var provider = new ManifestEmbeddedFileProvider(app, "wwwroot");
        return provider.GetFileInfo("index.html").Exists ? provider : null;
    }
}
