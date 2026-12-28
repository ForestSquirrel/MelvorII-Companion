// SPDX-License-Identifier: MIT
using System.Text.Json;

namespace Melvor.Core.Data;

/// <summary>One object from a data package's "Objects" section (or an EntityConfig entry).</summary>
public sealed record GameObject(string Id, string Type, JsonElement Json)
{
    /// <summary>DisplayName as a string, or the "Singular" form of a plural name object.</summary>
    public string? DisplayName => Json.TryGetProperty("DisplayName", out var n) ? n.ValueKind switch
    {
        JsonValueKind.String => n.GetString(),
        JsonValueKind.Object when n.TryGetProperty("Singular", out var s) && s.ValueKind == JsonValueKind.String => s.GetString(),
        _ => null,
    } : null;

    /// <summary>"Assets/Items/Foo.png" (res:// stripped) from Icon, Media or Sprite.</summary>
    public string? Icon
    {
        get
        {
            foreach (var key in IconKeys)
                if (Json.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { } s)
                    return s.StartsWith("res://", StringComparison.Ordinal) ? s["res://".Length..] : s;
            return null;
        }
    }

    private static readonly string[] IconKeys = ["Icon", "Media", "Sprite"];
}

/// <summary>
/// All loaded data packages. Ids are normalised to "Namespace:Id": objects store their own Id without
/// the namespace, while references always carry it. Ids are unique within a type but can repeat across
/// types (e.g. a skill's EntityPage and its EntityConfig both use "MelvorBase:Smithing").
/// </summary>
public sealed class GameData : IDisposable
{
    public const string EntityConfigType = "EntityConfig";

    private readonly HashSet<string> _shopListed = new(StringComparer.Ordinal);

    /// <summary>Old tools still have ShopPurchase objects but the shop only offers configured purchases.</summary>
    public bool IsUnsold(string id) => _shopListed.Count > 0 && !_shopListed.Contains(id);

    private readonly List<JsonDocument> _docs = [];
    private readonly Dictionary<string, List<GameObject>> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<GameObject>> _byType = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Type, string Id), GameObject> _byTypeId = [];

    public IReadOnlyList<string> Namespaces { get; private set; } = [];
    /// <summary>Root element of each loaded package (modifier description templates live there).</summary>
    public IEnumerable<JsonElement> PackageRoots => _docs.Select(d => d.RootElement);
    public IEnumerable<GameObject> AllObjects => _byType.Values.SelectMany(l => l);
    public IReadOnlyCollection<string> Types => _byType.Keys;

    public static GameData LoadDirectory(string dataDir)
    {
        var files = Directory.GetFiles(dataDir, "*.json").OrderBy(f => f, StringComparer.Ordinal).ToList();
        if (files.Count == 0) throw new FileNotFoundException($"No data packages in {dataDir}.");
        var gd = new GameData();
        foreach (var f in files) gd.AddPackage(File.ReadAllBytes(f));
        return gd;
    }

    public void AddPackage(byte[] utf8Json)
    {
        var doc = JsonDocument.Parse(utf8Json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        _docs.Add(doc);
        var root = doc.RootElement;
        string ns = root.GetProperty("Namespace").GetString() ?? throw new InvalidDataException("Package without Namespace.");
        Namespaces = [.. Namespaces, ns];

        if (root.TryGetProperty("Objects", out var objects))
        {
            foreach (var typeProp in objects.EnumerateObject())
            {
                if (typeProp.Value.ValueKind != JsonValueKind.Array) continue;
                foreach (var o in typeProp.Value.EnumerateArray())
                {
                    if (!o.TryGetProperty("Id", out var idEl) || idEl.GetString() is not { } id) continue;
                    Add(new GameObject(Qualify(ns, id), typeProp.Name, o));
                }
            }
        }
        if (root.TryGetProperty("EntityConfig", out var ec) && ec.ValueKind == JsonValueKind.Object)
            foreach (var p in ec.EnumerateObject())
                Add(new GameObject(Qualify(ns, p.Name), EntityConfigType, p.Value));
    }

    public static string Qualify(string ns, string id) => id.Contains(':') ? id : $"{ns}:{id}";

    private void Add(GameObject o)
    {
        if (!_byTypeId.TryAdd((o.Type, o.Id), o))
            throw new InvalidDataException($"Duplicate {o.Type} id {o.Id}.");
        if (o.Type == EntityConfigType && o.Json.TryGetProperty("Purchases", out var purchases)
            && purchases.ValueKind == JsonValueKind.Array)
            foreach (var entry in purchases.EnumerateArray())
                if (entry.TryGetProperty("Id", out var id) && id.GetString() is { } key) _shopListed.Add(key);
        Bucket(_byId, o.Id).Add(o);
        Bucket(_byType, o.Type).Add(o);
    }

    private static List<GameObject> Bucket(Dictionary<string, List<GameObject>> d, string key)
    {
        if (!d.TryGetValue(key, out var l)) d[key] = l = [];
        return l;
    }

    public bool IsObjectId(string id) => _byId.ContainsKey(id);
    public IReadOnlyList<GameObject> ById(string id) => _byId.TryGetValue(id, out var l) ? l : [];
    public IReadOnlyList<GameObject> OfType(string type) => _byType.TryGetValue(type, out var l) ? l : [];
    public GameObject? Get(string type, string id) => _byTypeId.GetValueOrDefault((type, id));

    public void Dispose()
    {
        foreach (var d in _docs) d.Dispose();
    }
}
