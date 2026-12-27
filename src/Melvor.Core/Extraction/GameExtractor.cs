// SPDX-License-Identifier: MIT
using System.Text.RegularExpressions;

namespace Melvor.Core.Extraction;

public sealed record ExtractionResult(string GameVersion, string GodotVersion, int DataPackages, int Icons, int IconsSkipped);

/// <summary>
/// Extracts data packages and icons from the game into a cache folder:
///   data/*.json, data/project.binary, icons/&lt;res path with its extension replaced by .webp&gt;
/// (png, svg and jpg sources are all imported by Godot as textures with a lossless WebP inside).
/// </summary>
public static partial class GameExtractor
{
    /// <summary>The Windows exe.</summary>
    public const string ExeName = "Melvor2.exe";
    /// <summary>The native Linux binary (Godot linuxbsd export).</summary>
    public const string LinuxBinaryName = "MelvorIdle2.x86_64";
    /// <summary>Every game binary we can read; both carry the pack embedded.</summary>
    public static readonly IReadOnlyList<string> BinaryNames = [ExeName, LinuxBinaryName];

    /// <summary>The binary a player on this OS has, for messages and file pickers.</summary>
    public static string BinaryName => OperatingSystem.IsWindows() ? ExeName : LinuxBinaryName;

    /// <summary>The game binary in <paramref name="gameDir"/> (this OS's first), or null.</summary>
    public static string? FindBinary(string? gameDir)
    {
        if (string.IsNullOrWhiteSpace(gameDir)) return null;
        var names = OperatingSystem.IsWindows() ? BinaryNames : BinaryNames.Reverse();
        return names.Select(n => Path.Combine(gameDir, n)).FirstOrDefault(File.Exists);
    }

    /// <summary>Whether a file name is one of the game binaries.</summary>
    public static bool IsBinaryName(string? fileName) =>
        BinaryNames.Any(n => string.Equals(n, fileName, StringComparison.OrdinalIgnoreCase));
    public const string DataPackagesDir = "Data/Packages/";

    private static readonly string[] ImageImportExtensions = [".png.import", ".svg.import", ".jpg.import", ".jpeg.import"];

    /// <summary>Cache-relative icon path for a data icon reference ("Assets/Items/Foo.png" → "Assets/Items/Foo.webp").</summary>
    public static string IconCachePath(string resPath) => Path.ChangeExtension(resPath, ".webp");

    [GeneratedRegex("""path(?:\.\w+)?="res://([^"]+\.ctex)"\s*$""", RegexOptions.Multiline)]
    private static partial Regex ImportPathRegex();

    public static ProjectSettings ReadProjectSettings(GodotPack pack) =>
        ProjectSettings.Parse(pack.Read("project.binary"));

    public static ExtractionResult Extract(string gameDir, string outDir, bool icons = true, CancellationToken ct = default)
    {
        string binary = FindBinary(gameDir) ?? throw new FileNotFoundException($"{BinaryName} not found in {gameDir}.");
        using var pack = GodotPack.OpenEmbedded(binary);
        var settings = ReadProjectSettings(pack);

        string dataDir = Path.Combine(outDir, "data");
        Directory.CreateDirectory(dataDir);
        int packages = 0;
        foreach (var e in pack.Entries.Values)
        {
            if (e.Path.StartsWith(DataPackagesDir, StringComparison.Ordinal) && e.Path.EndsWith(".json", StringComparison.Ordinal))
            {
                File.WriteAllBytes(Path.Combine(dataDir, Path.GetFileName(e.Path)), pack.Read(e.Path));
                packages++;
            }
        }
        if (packages == 0)
            throw new InvalidDataException($"No data packages under {DataPackagesDir} in the pack.");
        File.WriteAllBytes(Path.Combine(dataDir, "project.binary"), pack.Read("project.binary"));

        int written = 0, skipped = 0;
        if (icons)
        {
            string iconDir = Path.Combine(outDir, "icons");
            var imports = pack.Entries.Values.Where(e => ImageImportExtensions.Any(x => e.Path.EndsWith(x, StringComparison.Ordinal))).ToList();
            Parallel.ForEach(imports, new ParallelOptions { CancellationToken = ct }, e =>
            {
                string meta = System.Text.Encoding.UTF8.GetString(pack.Read(e.Path));
                var m = ImportPathRegex().Match(meta);
                if (!m.Success || !pack.Contains(m.Groups[1].Value))
                {
                    Interlocked.Increment(ref skipped);
                    return;
                }
                var img = CtexImage.Extract(pack.Read(m.Groups[1].Value));
                if (img is null)
                {
                    Interlocked.Increment(ref skipped);
                    return;
                }
                string source = e.Path[..^".import".Length];
                string rel = Path.ChangeExtension(source, img.Value.Extension);
                string dst = Path.Combine(iconDir, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                using var fs = File.Create(dst);
                fs.Write(img.Value.Data.Span);
                Interlocked.Increment(ref written);
            });
        }
        return new ExtractionResult(settings.GameVersion, pack.GodotVersion, packages, written, skipped);
    }
}
