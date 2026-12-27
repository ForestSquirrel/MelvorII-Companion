// SPDX-License-Identifier: MIT
namespace Melvor.Core.Saves;

/// <summary>One save slot on disk. <see cref="Id"/> is the uuid from the file name (save_&lt;uuid&gt;.sav).</summary>
public sealed record SaveInfo(
    string Id,
    string Path,
    DateTime FileModifiedUtc,
    int? Version,
    SaveHeader? Header,
    string? Error);

/// <summary>Lists save files with their headers. Unreadable saves are listed with an error, not dropped.</summary>
public static class SaveCatalog
{
    public static string IdFromPath(string path)
    {
        string name = System.IO.Path.GetFileNameWithoutExtension(path);
        return name.StartsWith("save_", StringComparison.Ordinal) ? name["save_".Length..] : name;
    }

    public static IReadOnlyList<SaveInfo> Describe(IEnumerable<FileInfo> files) => files
        .Select(f =>
        {
            try
            {
                var (version, header) = SaveFile.ReadHeader(f.FullName);
                return new SaveInfo(IdFromPath(f.FullName), f.FullName, f.LastWriteTimeUtc, version, header, null);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException)
            {
                return new SaveInfo(IdFromPath(f.FullName), f.FullName, f.LastWriteTimeUtc, null, null, e.Message);
            }
        })
        .OrderByDescending(s => s.FileModifiedUtc)
        .ToList();
}
