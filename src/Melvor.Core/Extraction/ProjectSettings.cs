// SPDX-License-Identifier: MIT
using System.Text;

namespace Melvor.Core.Extraction;

/// <summary>
/// Parses Godot's binary project settings (project.binary, "ECFG"). Only string values are decoded;
/// other variant types are skipped.
/// </summary>
public sealed class ProjectSettings
{
    private const int VariantString = 4;

    public IReadOnlyDictionary<string, string> Strings { get; }

    private ProjectSettings(Dictionary<string, string> strings) => Strings = strings;

    public string? Get(string key) => Strings.GetValueOrDefault(key);

    /// <summary>"0.11.6-alpha.1" from application/config/version + subversion.</summary>
    public string GameVersion
    {
        get
        {
            string v = Get("application/config/version") ?? "unknown";
            string? sub = Get("application/config/subversion");
            return string.IsNullOrEmpty(sub) ? v : $"{v}-{sub}";
        }
    }

    public static ProjectSettings Parse(byte[] data)
    {
        using var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8);
        if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "ECFG")
            throw new InvalidDataException("project.binary does not start with ECFG.");
        int count = r.ReadInt32();
        var strings = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            int keyLen = r.ReadInt32();
            string key = Encoding.UTF8.GetString(r.ReadBytes(keyLen));
            int valueLen = r.ReadInt32();
            byte[] value = r.ReadBytes(valueLen);
            if (valueLen >= 8 && BitConverter.ToInt32(value, 0) == VariantString)
            {
                int strLen = BitConverter.ToInt32(value, 4);
                if (8 + strLen <= value.Length)
                    strings[key] = Encoding.UTF8.GetString(value, 8, strLen);
            }
        }
        return new ProjectSettings(strings);
    }
}
