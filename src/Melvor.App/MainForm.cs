using Microsoft.Web.WebView2.WinForms;

namespace Melvor.App;

/// <summary>Main window: a WebView2 showing the React UI served by the local host.</summary>
internal sealed class MainForm : Form
{
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly Uri _start;

    public MainForm(Uri start)
    {
        _start = start;
        Text = "MelvorII Companion";
        // Window and taskbar icon (the exe icon itself comes from ApplicationIcon).
        using (var icon = typeof(MainForm).Assembly.GetManifestResourceStream("app.ico"))
            if (icon is not null) Icon = new Icon(icon);
        ClientSize = new Size(1440, 900);
        MinimumSize = new Size(1280, 720);
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(_web);
        Load += async (_, _) =>
        {
            // User data (cookies, cache) for the WebView lives next to our cache, not next to the exe.
            var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(
                userDataFolder: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MelvorIICompanion", "webview"));
            await _web.EnsureCoreWebView2Async(env);
            // Keep navigation inside the tool; external links open in the default browser.
            _web.CoreWebView2.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                OpenExternal(e.Uri);
            };
            _web.CoreWebView2.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith(_start.GetLeftPart(UriPartial.Authority), StringComparison.Ordinal))
                {
                    e.Cancel = true;
                    OpenExternal(e.Uri);
                }
            };
            _web.Source = _start;
        };
    }

    private static void OpenExternal(string uri)
    {
        if (Uri.TryCreate(uri, UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http"))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.ToString()) { UseShellExecute = true });
    }
}
