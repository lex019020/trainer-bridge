using System.Text.Json;
using System.Text.Json.Nodes;

namespace TrainerBridge.Core.Setup;

/// <summary>
/// Writes settings into config.json the way it is meant to be kept: only the keys that differ from the defaults.
/// Every other key in the file stays as it was (comments are lost: the file is rewritten).
/// </summary>
public static class ConfigFile
{
    static readonly JsonDocumentOptions Read = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>
    /// The new text of config.json: each given key is set, or removed when its value is the default (so a later change
    /// of the default reaches it). Key names are BridgeConfig's property names.
    /// </summary>
    public static string Update(string? existing, IReadOnlyDictionary<string, object?> values)
    {
        var root = string.IsNullOrWhiteSpace(existing) ? new JsonObject() : JsonNode.Parse(existing, documentOptions: Read) as JsonObject
            ?? throw new JsonException("config.json is not a JSON object");
        var defaults = JsonSerializer.SerializeToNode(new BridgeConfig(), BridgeConfig.Json)!.AsObject();
        foreach (var (key, value) in values)
        {
            if (!defaults.TryGetPropertyValue(key, out var def)) throw new ArgumentException($"no setting {key}", nameof(values));
            var node = JsonSerializer.SerializeToNode(value, BridgeConfig.Json);
            if (JsonNode.DeepEquals(node, def)) root.Remove(key);
            else root[key] = node;
        }
        return root.ToJsonString(BridgeConfig.Json);
    }

    /// <summary>Does <paramref name="cfg"/> have this value for the setting already (compared as JSON)?</summary>
    public static bool Same(BridgeConfig cfg, string key, object? value)
    {
        var prop = typeof(BridgeConfig).GetProperty(key);
        if (prop is null) return false;
        return JsonNode.DeepEquals(JsonSerializer.SerializeToNode(prop.GetValue(cfg), BridgeConfig.Json),
                                   JsonSerializer.SerializeToNode(value, BridgeConfig.Json));
    }

    /// <summary>Updates the file (created when missing); the old one is replaced in one step.</summary>
    public static void Save(string path, IReadOnlyDictionary<string, object?> values)
    {
        string? existing = File.Exists(path) ? File.ReadAllText(path) : null;
        string text = Update(existing, values);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }
}
