// SPDX-License-Identifier: MIT
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Melvor.Host;

/// <summary>A user's help text file (help.&lt;lang&gt;.json): where it was found and its entries, as written.</summary>
public sealed record HelpOverrideDto(string Path, JsonElement Entries);

/// <summary>
/// The Help mode's text is built into the UI (ui/src/help/&lt;lang&gt;.json); a help.&lt;lang&gt;.json in one of
/// <paramref name="dirs"/> (the settings folder, then the exe's folder) overrides or adds entries without a rebuild.
/// Read on every request, so an edit shows the next time Help is opened. Comments and trailing commas are allowed.
/// </summary>
internal sealed partial class HelpOverrides(IReadOnlyList<string> dirs)
{
    [GeneratedRegex("^[a-z]{2,3}(-[a-z0-9]{2,8})?$", RegexOptions.IgnoreCase)]
    private static partial Regex Language();

    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>The override for <paramref name="lang"/>, or null when there is none.</summary>
    /// <exception cref="ArgumentException">Not a language code.</exception>
    /// <exception cref="InvalidDataException">The file isn't a JSON object.</exception>
    public HelpOverrideDto? Find(string lang)
    {
        if (!Language().IsMatch(lang)) throw new ArgumentException($"Not a language code: {lang}");
        foreach (var dir in dirs)
        {
            string path = System.IO.Path.Combine(dir, $"help.{lang.ToLowerInvariant()}.json");
            if (!File.Exists(path)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path), Lenient);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException($"{path}: expected an object of help entries.");
                return new HelpOverrideDto(path, doc.RootElement.Clone());
            }
            catch (JsonException e)
            {
                throw new InvalidDataException($"{path}: {e.Message}", e);
            }
        }
        return null;
    }
}
