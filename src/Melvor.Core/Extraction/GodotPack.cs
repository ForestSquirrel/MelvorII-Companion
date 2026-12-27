// SPDX-License-Identifier: MIT
using System.Text;

namespace Melvor.Core.Extraction;

/// <summary>
/// Reads the Godot pack embedded in the game binary: a PE section named "pck" in Melvor2.exe (Windows), or
/// appended to MelvorIdle2.x86_64 (Linux, located by its trailer). Format 4, Godot 4.x. See FINDINGS.md section 2.
/// </summary>
public sealed class GodotPack : IDisposable
{
    public sealed record Entry(string Path, long Offset, long Size, uint Flags)
    {
        public bool IsEncrypted => (Flags & 1) != 0;
    }

    private readonly FileStream _stream;
    private readonly Dictionary<string, Entry> _entries;

    public int FormatVersion { get; }
    public string GodotVersion { get; }
    public IReadOnlyDictionary<string, Entry> Entries => _entries;

    private GodotPack(FileStream stream, int format, string godotVersion, Dictionary<string, Entry> entries)
    {
        _stream = stream;
        FormatVersion = format;
        GodotVersion = godotVersion;
        _entries = entries;
    }

    public static GodotPack OpenEmbedded(string exePath)
    {
        var stream = File.OpenRead(exePath);
        try
        {
            long baseOffset = FindPckSection(stream);
            return Open(stream, baseOffset);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static long FindPckSection(FileStream stream)
    {
        var head = new byte[4096];
        stream.Position = 0;
        int read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        if (read < 2 || head[0] != 'M' || head[1] != 'Z')
            return FindAppendedPck(stream);
        if (read < head.Length)
            throw new InvalidDataException("Not a PE file (truncated headers).");
        int pe = BitConverter.ToInt32(head, 0x3C);
        if (Encoding.ASCII.GetString(head, pe, 4) != "PE\0\0")
            throw new InvalidDataException("Not a PE file (missing PE signature).");
        int sectionCount = BitConverter.ToUInt16(head, pe + 6);
        int optionalHeaderSize = BitConverter.ToUInt16(head, pe + 20);
        int table = pe + 24 + optionalHeaderSize;
        for (int i = 0; i < sectionCount; i++)
        {
            int o = table + 40 * i;
            string name = Encoding.ASCII.GetString(head, o, 8).TrimEnd('\0');
            if (name == "pck")
                return BitConverter.ToUInt32(head, o + 20); // PointerToRawData
        }
        throw new InvalidDataException("No embedded 'pck' section in the exe (the game may ship a separate .pck now).");
    }

    /// <summary>
    /// A pack appended to a non-PE binary (the Linux ELF export). Godot ends the file with the pack size (int64) and
    /// "GDPC"; the pack starts at end - 12 - size (as Godot's own loader computes it).
    /// </summary>
    private static long FindAppendedPck(FileStream stream)
    {
        if (stream.Length < 12)
            throw new InvalidDataException("Not a game binary (too short).");
        var tail = new byte[12];
        stream.Position = stream.Length - 12;
        stream.ReadExactly(tail);
        if (Encoding.ASCII.GetString(tail, 8, 4) != "GDPC")
            throw new InvalidDataException("No embedded pack in the game binary (the game may ship a separate .pck now).");
        long start = stream.Length - 12 - BitConverter.ToInt64(tail, 0);
        if (start < 0)
            throw new InvalidDataException("Embedded pack trailer gives an offset before the start of the file.");
        return start;
    }

    private static GodotPack Open(FileStream stream, long baseOffset)
    {
        stream.Position = baseOffset;
        using var r = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "GDPC")
            throw new InvalidDataException("pck section does not start with GDPC.");
        int format = r.ReadInt32();
        if (format != 3 && format != 4)
            throw new InvalidDataException($"Unsupported pack format {format}.");
        string godot = $"{r.ReadInt32()}.{r.ReadInt32()}.{r.ReadInt32()}";
        uint flags = r.ReadUInt32();
        long filesBase = r.ReadInt64();
        long directoryOffset = r.ReadInt64();
        long rel = (flags & 0x2) != 0 ? baseOffset : 0; // PACK_REL_FILEBASE

        stream.Position = rel + directoryOffset;
        int count = r.ReadInt32();
        var entries = new Dictionary<string, Entry>(count, StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            int len = r.ReadInt32();
            string path = Encoding.UTF8.GetString(r.ReadBytes(len)).TrimEnd('\0');
            long offset = r.ReadInt64();
            long size = r.ReadInt64();
            r.ReadBytes(16); // md5
            uint fileFlags = r.ReadUInt32();
            if (path.StartsWith("res://", StringComparison.Ordinal))
                path = path["res://".Length..];
            entries[path] = new Entry(path, rel + filesBase + offset, size, fileFlags);
        }
        return new GodotPack(stream, format, godot, entries);
    }

    public bool Contains(string path) => _entries.ContainsKey(path);

    public byte[] Read(string path)
    {
        if (!_entries.TryGetValue(path, out var e))
            throw new FileNotFoundException($"'{path}' is not in the pack.");
        if (e.IsEncrypted)
            throw new InvalidDataException($"'{path}' is encrypted.");
        var buf = new byte[e.Size];
        lock (_stream)
        {
            _stream.Position = e.Offset;
            _stream.ReadExactly(buf);
        }
        return buf;
    }

    public void Dispose() => _stream.Dispose();
}
