// SPDX-License-Identifier: MIT
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Melvor.Core.Cache;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    [Fact]
    public void Diagnostic_snapshot_is_opt_in_and_stays_with_the_calculation()
    {
        var path = Path.GetTempFileName();
        try
        {
            Guid id = Guid.NewGuid();
            var original = ListSave(66, character: id);
            File.WriteAllBytes(path, original);
            var first = SaveFile.Load(path);
            var history = new PlannerDiagnostics("test", "1.2");
            var request = new WorldPlanRequestDto(Skill: "fletching", TargetLevel: 73, QuickPlan: true);
            var run = history.Begin(first, request, true);
            run.Observe(new("", "searching", 0, 1, 0, 0, false, null, null), null);
            var review = history.Capture(first, new(run.Id, false));
            Assert.Null(review.SavePreview);
            Assert.Null(review.Components);
            Assert.DoesNotContain("save.bin", review.Files.Keys);
            Assert.DoesNotContain(id.ToString(), string.Join("", review.Files.Values));
            Assert.Equal(request, JsonSerializer.Deserialize<WorldPlanRequestDto>(review.Files["request.json"], PlannerDiagnostics.Json));
            run.Fail("Cancelled.");
            File.WriteAllBytes(path, ListSave(75, character: id));
            var later = SaveFile.Load(path);
            var withSave = history.Capture(later, new(run.Id, true));
            Assert.Equal(original, Convert.FromBase64String(withSave.Files["save.bin"]));
            Assert.Contains(id.ToString(), withSave.SavePreview);
            Assert.Contains("Experience", withSave.Components);
            Assert.Contains("running", review.Files["performance.json"]);
            Assert.Contains("cancelled", withSave.Files["performance.json"]);
            Assert.Contains("searching", withSave.Files["performance.json"]);
            Assert.Equal("Cancelled.", withSave.Files["errors.log"]);
            File.WriteAllBytes(path, ListSave(character: Guid.NewGuid()));
            Assert.Throws<InvalidOperationException>(() => history.Capture(SaveFile.Load(path), new(run.Id, true)));
            for (int i = 0; i < 3; i++) history.Begin(later, request, false);
            Assert.Throws<InvalidOperationException>(() => history.Capture(later, new(run.Id, true)));
            Assert.Throws<IOException>(() => SaveFile.Decompress(original, 50));
        }
        finally { File.Delete(path); }
    }

    [GameDataFact]
    public void Diagnostic_replay_uses_the_attached_character_and_requires_both_inputs()
    {
        var cache = new GameCache(TestEnv.CacheDir!);
        var files = new Dictionary<string, byte[]> { ["save.bin"] = ListSave(66) };
        Assert.Throws<InvalidDataException>(() => DiagnosticReplay.Replay(files, cache));
        files["request.json"] = JsonSerializer.SerializeToUtf8Bytes(
            new WorldPlanRequestDto(Skill: "fletching", TargetLevel: 67, QuickPlan: true), PlannerDiagnostics.Json);
        var result = DiagnosticReplay.Replay(files, cache);
        Assert.Equal(66, result.FromLevel);
        Assert.Equal(67, result.TargetLevel);
        Assert.Null(result.TrackingId);
    }

    [Fact]
    public void Diagnostic_archive_encrypts_every_file_and_rejects_changes()
    {
        using var embedded = DiagnosticArchive.Recipient();
        Assert.Equal(3072, embedded.KeySize);
        Assert.ThrowsAny<CryptographicException>(() => embedded.ExportParameters(true));
        using var key = RSA.Create(3072);
        Dictionary<string, byte[]> files = new()
        {
            ["plans.json"] = Encoding.UTF8.GetBytes("private example"),
            ["save.bin"] = ListSave()
        };
        var bytes = DiagnosticArchive.Seal(files, key);
        Assert.False(bytes.SequenceEqual(DiagnosticArchive.Seal(files, key)));
        var opened = DiagnosticReplay.Read(new MemoryStream(bytes), key);
        Assert.Equal(files.Count, opened.Count);
        foreach (var (name, value) in files) Assert.Equal(value, opened[name]);
        Assert.Throws<InvalidDataException>(() => DiagnosticReplay.Read(new MemoryStream(bytes), embedded));
        Assert.Throws<InvalidDataException>(() => DiagnosticArchive.Seal(new() { ["../other"] = [1] }, key));

        using var archive = new ZipArchive(new MemoryStream(bytes));
        var entry = Assert.Single(archive.Entries);
        Assert.Equal("report.jwe", entry.FullName);
        using var reader = new StreamReader(entry.Open());
        var parts = reader.ReadToEnd().Split('.');
        Assert.Equal(5, parts.Length);
        parts[3] = (parts[3][0] == 'A' ? "B" : "A") + parts[3][1..];
        using var modified = new MemoryStream();
        using (var zip = new ZipArchive(modified, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry("report.jwe").Open()))
            writer.Write(string.Join('.', parts));
        Assert.ThrowsAny<CryptographicException>(() => DiagnosticReplay.Read(modified, key));
    }
}
