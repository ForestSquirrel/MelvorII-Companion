// SPDX-License-Identifier: MIT
using System.IO.Compression;
using System.Text;

namespace Melvor.Core.Saves;

/// <summary>Save header (SaveHeader.ReadFrom in the game).</summary>
public sealed record SaveHeader(
    Guid Uuid, string CharacterName, string Gamemode, DateTime Timestamp,
    string ActiveEntityName, string ActiveEntityIcon, string ActiveActionName, string ActiveActionIcon,
    int TotalLevel, long GP, long SlayerCoins, bool IsDemo)
{
    /// <summary>
    /// <see cref="Timestamp"/> in UTC (the game writes a local time; one without a kind is taken as UTC): the base of
    /// every timer's due time the readers give, so they compare with the world model's clock.
    /// </summary>
    public DateTime UtcTimestamp => Timestamp.Kind switch
    {
        DateTimeKind.Utc => Timestamp,
        DateTimeKind.Local => Timestamp.ToUniversalTime(),
        _ => DateTime.SpecifyKind(Timestamp, DateTimeKind.Utc),
    };
}

/// <summary>
/// A decoded save. Layout (Game.WriteTo / GameEntity.WriteTo):
/// int32 version, header, int32 entityCount, { string entityId, region { int32 componentCount,
/// { string componentId, region { … } } } }, then global state (actions, RNG, …) which we ignore.
/// A region is int32 length + bytes, so unknown entities/components are skipped safely.
/// Read-only: the tool never writes saves.
/// </summary>
public sealed class SaveFile
{
    /// <summary>SaveVersion.Alpha0_11_0: header gains IsDemo.</summary>
    public const int VersionAlpha0_11_0 = 24;
    /// <summary>SaveVersion.Localization: header gains entity/action name+icon strings.</summary>
    public const int VersionLocalization = 9;
    public const int VersionAlpha0_4_4 = 1;
    public const int VersionAlpha0_4_5 = 2;
    public const int VersionAlpha0_5_0 = 4;
    public const int VersionAlpha0_8_0 = 13;
    public const int VersionAlpha0_9_0 = 16;
    /// <summary>SaveVersion.Alpha0_11_7: bank tabs gain an optional icon item.</summary>
    public const int VersionAlpha0_11_7 = 32;
    /// <summary>
    /// Newest version this reader was checked against (game 0.11.9-alpha.6, SaveVersion.Alpha0_11_9). 33 and 34
    /// only append fields after the ones we read (FINDINGS.md section 8).
    /// </summary>
    public const int NewestKnownVersion = 34;

    // Keep the original payload with this read. Reopening its path after a calculation could get a later autosave.
    private byte[]? _compressed;
    public ReadOnlyMemory<byte> CompressedSnapshot() => _compressed;

    public int Version { get; }
    public SaveHeader Header { get; }
    /// <summary>entityId → componentId → raw region bytes.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, byte[]>> Entities { get; }

    private SaveFile(int version, SaveHeader header, Dictionary<string, IReadOnlyDictionary<string, byte[]>> entities)
    {
        Version = version;
        Header = header;
        Entities = entities;
    }

    /// <summary>Loads a .sav file, or a text file containing an export string (base64 of the .sav).</summary>
    public static SaveFile Load(string path)
    {
        byte[] compressed = MaybeBase64(ReadShared(path));
        var save = Parse(Decompress(compressed));
        save._compressed = compressed;
        return save;
    }

    /// <summary>The game rewrites the save every few seconds; open with sharing and retry briefly.</summary>
    private static byte[] ReadShared(string path)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var ms = new MemoryStream();
                fs.CopyTo(ms);
                return ms.ToArray();
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(100);
            }
        }
    }

    private static byte[] MaybeBase64(byte[] raw)
    {
        if (raw.Length == 0 || raw.Any(b => b >= 0x80)) return raw;
        string text = Encoding.ASCII.GetString(raw).Trim();
        try { return Convert.FromBase64String(text); }
        catch (FormatException) { return raw; }
    }

    /// <summary>
    /// Raw Brotli without an end-of-stream marker (the game Flushes but never disposes its BrotliStream).
    /// Read until the input runs out and accept what was produced.
    /// </summary>
    public static byte[] Decompress(byte[] compressed, int maxBytes = int.MaxValue)
    {
        using var input = new BrotliStream(new MemoryStream(compressed), CompressionMode.Decompress);
        using var output = new MemoryStream((int)Math.Min(maxBytes, compressed.Length * 12L));
        var buf = new byte[81920];
        try
        {
            int n;
            while ((n = input.Read(buf)) > 0)
            {
                if (output.Length + n > maxBytes) throw new IOException("Save exceeds decompression limit.");
                output.Write(buf, 0, n);
            }
        }
        catch (InvalidDataException) when (output.Length > 0)
        {
            // Truncated final block: everything up to the flush point is already out.
        }
        return output.ToArray();
    }

    /// <summary>
    /// Reads only version + header, decompressing just the first few KB. For listing saves.
    /// </summary>
    public static (int Version, SaveHeader Header) ReadHeader(string path)
    {
        byte[] raw = MaybeBase64(ReadShared(path));
        using var input = new BrotliStream(new MemoryStream(raw), CompressionMode.Decompress);
        using var r = new BinaryReader(input, Encoding.UTF8);
        int version = r.ReadInt32();
        return (version, ReadHeader(r, version));
    }

    public static SaveFile Parse(byte[] data)
    {
        using var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8);
        int version = r.ReadInt32();
        var header = ReadHeader(r, version);
        int entityCount = r.ReadInt32();
        var entities = new Dictionary<string, IReadOnlyDictionary<string, byte[]>>(StringComparer.Ordinal);
        for (int i = 0; i < entityCount; i++)
        {
            string entityId = r.ReadString();
            int length = r.ReadInt32();
            if (length < 0 || length > data.Length - r.BaseStream.Position) throw new InvalidDataException("Invalid entity length.");
            byte[] region = r.ReadBytes(length);
            entities[entityId] = ReadComponents(region, entityId);
        }
        return new SaveFile(version, header, entities);
    }

    private static SaveHeader ReadHeader(BinaryReader r, int version)
    {
        var uuid = new Guid(r.ReadBytes(16));
        string name = r.ReadString();
        string mode = r.ReadString();
        var ts = DateTime.FromBinary(r.ReadInt64());
        string entityName = "", entityIcon = "", actionName = "", actionIcon = "";
        if (version < VersionLocalization)
            r.ReadString();
        else
        {
            entityName = r.ReadString();
            entityIcon = r.ReadString(); // entity icon
            actionName = r.ReadString();
            actionIcon = r.ReadString(); // action icon
        }
        int total = r.ReadInt32();
        long gp = r.ReadInt64();
        long sc = r.ReadInt64();
        bool demo = version >= VersionAlpha0_11_0 && r.ReadBoolean();
        return new SaveHeader(uuid, name, mode, ts, entityName, entityIcon, actionName, actionIcon, total, gp, sc, demo);
    }

    private static Dictionary<string, byte[]> ReadComponents(byte[] region, string entityId)
    {
        using var r = new BinaryReader(new MemoryStream(region), Encoding.UTF8);
        int count = r.ReadInt32();
        var comps = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            string id = r.ReadString();
            int len = r.ReadInt32();
            if (len < 0 || r.BaseStream.Position + len > region.Length)
                throw new InvalidDataException($"Bad region length {len} for {entityId}/{id}.");
            comps[id] = r.ReadBytes(len);
        }
        return comps;
    }

    public bool HasComponent(string entityId, string componentId) =>
        Entities.TryGetValue(entityId, out var c) && c.ContainsKey(componentId);

    public BinaryReader OpenComponent(string entityId, string componentId) =>
        Entities.TryGetValue(entityId, out var c) && c.TryGetValue(componentId, out var bytes)
            ? new BinaryReader(new MemoryStream(bytes), Encoding.UTF8)
            : throw new KeyNotFoundException($"Save has no component {entityId}/{componentId}.");
}
