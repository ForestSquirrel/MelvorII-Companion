// SPDX-License-Identifier: MIT
using System.Buffers.Text;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Melvor.Host;

/// <summary>A ZIP attachment with a single compact JWE (RFC 7516). Its plaintext is the reviewed ZIP.</summary>
internal static class DiagnosticArchive
{
    internal const int Limit = 16 * 1024 * 1024;
    private static readonly HashSet<string> Names =
        ["environment.json", "performance.json", "request.json", "result.json", "errors.log", "plans.json", "save.bin", "report.md"];

    internal static RSA Recipient()
    {
        using var pem = new StreamReader(typeof(DiagnosticArchive).Assembly.GetManifestResourceStream("Melvor.Host.diagnostics.pub.pem")!);
        var key = RSA.Create();
        key.ImportFromPem(pem.ReadToEnd());
        return key;
    }

    private static string Header(RSA key) => Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new
    {
        alg = "RSA-OAEP-256", enc = "A256GCM", cty = "application/zip", typ = "melvor-diagnostics-v1",
        kid = Base64Url.EncodeToString(SHA256.HashData(key.ExportSubjectPublicKeyInfo()))
    }));

    internal static byte[] Seal(Dictionary<string, byte[]> files, RSA recipient)
    {
        if (files.Count == 0 || !Names.IsSupersetOf(files.Keys) || files.Values.Sum(x => x.LongLength) > Limit)
            throw new InvalidDataException("Choose up to 16 MiB of diagnostic files.");
        byte[] zip = Pack(files, CompressionLevel.Fastest);
        string header = Header(recipient);
        byte[] key = RandomNumberGenerator.GetBytes(32);
        try
        {
            byte[] iv = RandomNumberGenerator.GetBytes(12), tag = new byte[16], ciphertext = new byte[zip.Length];
            using var aes = new AesGcm(key, tag.Length);
            aes.Encrypt(iv, zip, ciphertext, tag, Encoding.ASCII.GetBytes(header));
            var wrapped = recipient.Encrypt(key, RSAEncryptionPadding.OaepSHA256);
            var jwe = string.Join('.', header, Base64Url.EncodeToString(wrapped), Base64Url.EncodeToString(iv),
                Base64Url.EncodeToString(ciphertext), Base64Url.EncodeToString(tag));
            return Pack(new() { ["report.jwe"] = Encoding.ASCII.GetBytes(jwe) }, CompressionLevel.NoCompression);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    internal static Dictionary<string, byte[]> Open(Stream input, RSA recipient)
    {
        if (input.Length > Limit * 2) throw new InvalidDataException("Oversized attachment.");
        var outer = Unpack(input, ["report.jwe"], Limit * 2);
        var parts = Encoding.ASCII.GetString(outer["report.jwe"]).Split('.', 6);
        if (parts.Length != 5 || parts[0] != Header(recipient))
            throw new InvalidDataException("Unsupported format or wrong recipient key.");
        var key = recipient.Decrypt(Base64Url.DecodeFromChars(parts[1]), RSAEncryptionPadding.OaepSHA256);
        try
        {
            if (key.Length != 32) throw new InvalidDataException("Invalid content key.");
            var ciphertext = Base64Url.DecodeFromChars(parts[3]);
            var zip = new byte[ciphertext.Length];
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(Base64Url.DecodeFromChars(parts[2]), ciphertext, Base64Url.DecodeFromChars(parts[4]),
                zip, Encoding.ASCII.GetBytes(parts[0]));
            return Unpack(new MemoryStream(zip), Names, Limit);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static byte[] Pack(Dictionary<string, byte[]> files, CompressionLevel level)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, bytes) in files)
            {
                using var entry = zip.CreateEntry(name, level).Open();
                entry.Write(bytes);
            }
        return stream.ToArray();
    }

    // Anyone can encrypt to the public key. Never extract paths or trust a declared entry length.
    private static Dictionary<string, byte[]> Unpack(Stream stream, HashSet<string> allowed, int remaining)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count == 0 || zip.Entries.Count > allowed.Count) throw new InvalidDataException();
        var files = new Dictionary<string, byte[]>();
        foreach (var entry in zip.Entries)
        {
            if (!allowed.Contains(entry.FullName) || files.ContainsKey(entry.FullName) || entry.Length > remaining)
                throw new InvalidDataException("Unexpected file or size.");
            remaining -= (int)entry.Length;
            var bytes = new byte[entry.Length];
            using var content = entry.Open();
            content.ReadExactly(bytes);
            if (content.ReadByte() != -1) throw new InvalidDataException("Invalid file length.");
            files.Add(entry.FullName, bytes);
        }
        return files;
    }
}
