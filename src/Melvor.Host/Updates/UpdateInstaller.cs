// SPDX-License-Identifier: MIT
using System.Security.Cryptography;

namespace Melvor.Host.Updates;

/// <summary>
/// The file side of an update, with no UI or process handling (<see cref="InAppUpdate"/>, <see cref="UpdateRelaunch"/>):
/// download to <c>&lt;exe&gt;.new</c>, verify its SHA-256, then swap it in, keeping the old exe as <c>&lt;exe&gt;.old</c>
/// until the new one has started once. Windows lets a running exe be renamed, never overwritten.
/// </summary>
public static class UpdateInstaller
{
    public static string NewPath(string exe) => exe + ".new";
    public static string OldPath(string exe) => exe + ".old";

    /// <summary>Downloads <paramref name="url"/> to <paramref name="dest"/>, reporting (bytes so far, total or 0).</summary>
    public static async Task DownloadAsync(HttpClient http, string url, string dest, Action<long, long>? progress, CancellationToken ct = default)
    {
        using var res = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        res.EnsureSuccessStatusCode();
        long total = res.Content.Headers.ContentLength ?? 0;
        await using var src = await res.Content.ReadAsStreamAsync(ct);
        await using var dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
        var buf = new byte[1 << 16];
        long done = 0;
        int n;
        while ((n = await src.ReadAsync(buf, ct)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n), ct);
            done += n;
            progress?.Invoke(done, total);
        }
        progress?.Invoke(done, total);
    }

    public static string Sha256Of(string path)
    {
        using var f = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(f));
    }

    public static bool Verify(string path, string expectedSha256) =>
        string.Equals(Sha256Of(path), expectedSha256, StringComparison.OrdinalIgnoreCase);

    /// <summary>exe → exe.old, exe.new → exe. On failure the original exe is put back and the error rethrown.</summary>
    public static void Swap(string exe)
    {
        string @new = NewPath(exe), old = OldPath(exe);
        if (!File.Exists(@new)) throw new FileNotFoundException("The downloaded update is missing.", @new);
        if (File.Exists(old)) File.Delete(old);
        File.Move(exe, old);
        try
        {
            File.Move(@new, exe);
        }
        catch
        {
            File.Move(old, exe);
            throw;
        }
    }

    /// <summary>
    /// Puts the previous exe back after a failed swap or a new exe that would not start, and drops a leftover
    /// download. Safe to call at any step: it only moves files that are there.
    /// </summary>
    public static void Rollback(string exe)
    {
        string @new = NewPath(exe), old = OldPath(exe);
        if (File.Exists(old))
        {
            if (File.Exists(exe)) File.Delete(exe);
            File.Move(old, exe);
        }
        if (File.Exists(@new)) File.Delete(@new);
    }

    /// <summary>Whether the updater can write next to the exe (not, say, under Program Files without admin rights).</summary>
    public static bool CanWriteNextTo(string exe)
    {
        try
        {
            string probe = Path.Combine(Path.GetDirectoryName(exe)!, $".update-probe-{Guid.NewGuid():N}");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// <see cref="CleanupAfterStart"/>, tried again for a while: on Windows the old version can't be deleted while it
    /// still runs, and it runs until it has seen this one's window. Removing .old is also how the Linux app tells the
    /// old version it is up.
    /// </summary>
    public static async Task CleanupAfterStartAsync(string exe, IReadOnlyList<string> leftovers, CancellationToken ct = default)
    {
        for (int attempt = 0; attempt < 24; attempt++)
        {
            CleanupAfterStart(exe, leftovers);
            if (!leftovers.Prepend(OldPath(exe)).Any(File.Exists)) return;
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }
    }

    /// <summary>
    /// Once the app has started, the exe kept by the last update is no longer needed. Best effort: a file still in
    /// use stays until the next start.
    /// </summary>
    public static void CleanupAfterStart(string exe, IEnumerable<string> leftovers)
    {
        foreach (var f in leftovers.Prepend(OldPath(exe)))
            try
            {
                if (File.Exists(f)) File.Delete(f);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // In use (the updater may still be counting down): next start.
            }
    }
}
