using System.Net;
using System.Text;
using Melvor.Host.Updates;
using Xunit;

namespace Melvor.Core.Tests;

public class UpdateTests
{
    private const string Sha = "c227ca70903f195e7dc084e59fe841012081af14b1be00a5b548c0c29bc1b7e7";

    [Theory]
    [InlineData("v0.1.0", 0, 1, 0, null)]
    [InlineData("1.2.3", 1, 2, 3, null)]
    [InlineData("1.2", 1, 2, 0, null)]
    [InlineData("v2.0.0-beta.1", 2, 0, 0, "beta.1")]
    [InlineData("0.2.0+abc123", 0, 2, 0, null)]
    [InlineData("0.0.0-dev+abc123", 0, 0, 0, "dev")]
    public void ParsesTags(string tag, int major, int minor, int patch, string? pre)
    {
        Assert.Equal(new AppVersion(major, minor, patch, pre), AppVersion.Parse(tag));
    }

    [Theory]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("1.2.3.4")]
    [InlineData("1.x")]
    [InlineData("1.2.3-")]
    public void RejectsNonVersions(string tag) => Assert.Null(AppVersion.Parse(tag));

    [Theory]
    [InlineData("0.1.0", "0.2.0")]
    [InlineData("0.9.0", "0.10.0")]
    [InlineData("1.0.0-beta", "1.0.0")]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.10")]
    [InlineData("1.0.0-alpha", "1.0.0-beta")]
    [InlineData("1.0.0-1", "1.0.0-alpha")]
    public void OrdersVersions(string older, string newer)
    {
        Assert.True(AppVersion.Parse(older)!.CompareTo(AppVersion.Parse(newer)) < 0);
        Assert.True(AppVersion.Parse(newer)!.CompareTo(AppVersion.Parse(older)) > 0);
    }

    [Fact]
    public void DevBuildsAreDev()
    {
        Assert.True(AppVersion.Parse("0.0.0-dev")!.IsDev);
        Assert.False(AppVersion.Parse("0.1.0")!.IsDev);
    }

    private static string Release(string tag, string? digest = "sha256:" + Sha, string asset = UpdateChecker.AssetName,
        string? url = null) => $$"""
        {
          "tag_name": "{{tag}}",
          "html_url": "https://github.com/{{UpdateChecker.Repo}}/releases/tag/{{tag}}",
          "body": "## What's Changed\n* Things",
          "published_at": "2026-12-02T22:01:24Z",
          "assets": [{
            "name": "{{asset}}",
            "size": 65696641,
            {{(digest is null ? "" : $"\"digest\": \"{digest}\",")}}
            "browser_download_url": "{{url ?? $"{UpdateChecker.DownloadPrefix}{tag}/{asset}"}}"
          }]
        }
        """;

    private sealed class FakeGitHub(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Assert.Equal($"/repos/{UpdateChecker.Repo}/releases/latest", request.RequestUri!.AbsolutePath);
            return Task.FromResult(respond());
        }
    }

    private static (UpdateChecker, FakeGitHub) Checker(string? current, string json, bool canInstall = true,
        HttpStatusCode status = HttpStatusCode.OK, Func<DateTimeOffset>? now = null)
    {
        var fake = new FakeGitHub(() => new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        var http = new HttpClient(fake) { BaseAddress = new Uri("https://api.github.com/") };
        return (new UpdateChecker(http, current, canInstall, now), fake);
    }

    [Fact]
    public async Task NewerReleaseCanBeInstalled()
    {
        var (c, _) = Checker("0.1.0", Release("v0.2.0"));
        var info = await c.CheckAsync(force: false);
        Assert.True(info.Enabled);
        Assert.True(info.Available);
        Assert.True(info.CanAutoUpdate);
        Assert.Equal("0.2.0", info.Latest);
        Assert.Null(info.Error);
        Assert.Equal(new UpdatePlan("0.2.0", $"{UpdateChecker.DownloadPrefix}v0.2.0/{UpdateChecker.AssetName}", Sha, 65696641), c.Pending);
    }

    [Fact]
    public async Task SameOrOlderReleaseIsNotAnUpdate()
    {
        var (c, _) = Checker("0.2.0", Release("v0.2.0"));
        var info = await c.CheckAsync(false);
        Assert.False(info.Available);
        Assert.False(info.CanAutoUpdate);
        Assert.Null(c.Pending);
        (c, _) = Checker("0.3.0", Release("v0.2.0"));
        Assert.False((await c.CheckAsync(false)).Available);
    }

    [Fact]
    public async Task NoDigestMeansReleasesPageOnly()
    {
        var (c, _) = Checker("0.1.0", Release("v0.2.0", digest: null));
        var info = await c.CheckAsync(false);
        Assert.True(info.Available);
        Assert.False(info.CanAutoUpdate);
        Assert.Null(c.Pending);
    }

    [Fact]
    public async Task DownloadsOnlyFromThisRepo()
    {
        var (c, _) = Checker("0.1.0", Release("v0.2.0", url: "https://example.com/MelvorIICompanion.exe"));
        Assert.False((await c.CheckAsync(false)).CanAutoUpdate);
        Assert.Null(c.Pending);
    }

    [Fact]
    public async Task HostsThatCantInstallOnlyLink()
    {
        var (c, _) = Checker("0.1.0", Release("v0.2.0"), canInstall: false);
        var info = await c.CheckAsync(false);
        Assert.True(info.Available);
        Assert.False(info.CanAutoUpdate);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0.0.0-dev")]
    public async Task DevBuildsNeverAskGitHub(string? current)
    {
        var (c, fake) = Checker(current, Release("v0.2.0"));
        var info = await c.CheckAsync(true);
        Assert.False(info.Enabled);
        Assert.False(info.Available);
        Assert.Equal(0, fake.Calls);
    }

    [Fact]
    public async Task CachesUntilForcedOrStale()
    {
        var now = DateTimeOffset.Parse("2026-12-04T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var (c, fake) = Checker("0.1.0", Release("v0.2.0"), now: () => now);
        await c.CheckAsync(false);
        await c.CheckAsync(false);
        Assert.Equal(1, fake.Calls);
        await c.CheckAsync(true);
        Assert.Equal(2, fake.Calls);
        now += TimeSpan.FromHours(7);
        await c.CheckAsync(false);
        Assert.Equal(3, fake.Calls);
    }

    [Fact]
    public async Task RateLimitIsReportedNotThrown()
    {
        var (c, _) = Checker("0.1.0", "{}", status: HttpStatusCode.Forbidden);
        var info = await c.CheckAsync(false);
        Assert.False(info.Available);
        Assert.Contains("rate limit", info.Error);
    }

    [Fact]
    public async Task NoReleaseYetIsNotAnError()
    {
        var (c, _) = Checker("0.1.0", "{}", status: HttpStatusCode.NotFound);
        var info = await c.CheckAsync(false);
        Assert.False(info.Available);
        Assert.Null(info.Error);
    }

    // ---- installer (file swap) ----

    private static string TempDir()
    {
        string d = Path.Combine(Path.GetTempPath(), "melvor-update-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void SwapKeepsTheOldExe()
    {
        string dir = TempDir();
        try
        {
            string exe = Path.Combine(dir, "App.exe");
            File.WriteAllText(exe, "old");
            File.WriteAllText(UpdateInstaller.NewPath(exe), "new");
            UpdateInstaller.Swap(exe);
            Assert.Equal("new", File.ReadAllText(exe));
            Assert.Equal("old", File.ReadAllText(UpdateInstaller.OldPath(exe)));
            Assert.False(File.Exists(UpdateInstaller.NewPath(exe)));

            UpdateInstaller.CleanupAfterStart(exe, []);
            Assert.False(File.Exists(UpdateInstaller.OldPath(exe)));
            Assert.Equal("new", File.ReadAllText(exe));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void RollbackRestoresTheOldExe()
    {
        string dir = TempDir();
        try
        {
            string exe = Path.Combine(dir, "App.exe");
            File.WriteAllText(exe, "old");
            File.WriteAllText(UpdateInstaller.NewPath(exe), "new");
            UpdateInstaller.Swap(exe);
            UpdateInstaller.Rollback(exe); // e.g. the new exe would not start
            Assert.Equal("old", File.ReadAllText(exe));
            Assert.False(File.Exists(UpdateInstaller.OldPath(exe)));

            // Failed before the swap: only the download goes away.
            File.WriteAllText(UpdateInstaller.NewPath(exe), "bad");
            UpdateInstaller.Rollback(exe);
            Assert.Equal("old", File.ReadAllText(exe));
            Assert.False(File.Exists(UpdateInstaller.NewPath(exe)));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void SwapWithoutDownloadLeavesExeAlone()
    {
        string dir = TempDir();
        try
        {
            string exe = Path.Combine(dir, "App.exe");
            File.WriteAllText(exe, "old");
            Assert.Throws<FileNotFoundException>(() => UpdateInstaller.Swap(exe));
            Assert.Equal("old", File.ReadAllText(exe));
            Assert.False(File.Exists(UpdateInstaller.OldPath(exe)));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task DownloadsAndVerifies()
    {
        string dir = TempDir();
        try
        {
            byte[] payload = Encoding.UTF8.GetBytes(new string('x', 200_000));
            string sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload));
            var http = new HttpClient(new FakeDownload(payload));
            string dest = Path.Combine(dir, "App.exe.new");
            long last = 0;
            await UpdateInstaller.DownloadAsync(http, "https://example.test/App.exe", dest, (done, total) =>
            {
                Assert.True(done >= last);
                Assert.Equal(payload.Length, total);
                last = done;
            });
            Assert.Equal(payload.Length, last);
            Assert.True(UpdateInstaller.Verify(dest, sha));
            Assert.True(UpdateInstaller.Verify(dest, sha.ToUpperInvariant()));
            Assert.False(UpdateInstaller.Verify(dest, Sha));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private sealed class FakeDownload(byte[] payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) });
    }
}
