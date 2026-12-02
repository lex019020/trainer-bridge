using System.Text.Json;

namespace TrainerBridge.Core.Updates;

/// <summary>A published version: its number, page, and the zip with the self-contained exe and its SHA-256.</summary>
public sealed record Release(Version Version, string Tag, string Page, string AssetName, string AssetUrl, long Size, string? Sha256);

/// <summary>
/// Reading GitHub's "latest release" of the repository (its JSON) and telling whether it is newer than this build.
/// Only a release with the Windows zip (<c>TrainerBridge-&lt;version&gt;-win-x64.zip</c>) counts.
/// </summary>
public static class ReleaseCheck
{
    public static string LatestUrl(string repository) => $"https://api.github.com/repos/{repository}/releases/latest";

    /// <summary>The release in GitHub's JSON, or null when it is a draft or prerelease, its tag is no version, or it has no Windows zip.</summary>
    public static Release? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (Bool(root, "draft") || Bool(root, "prerelease")) return null;
            string tag = Str(root, "tag_name") ?? "";
            if (ParseVersion(tag) is not { } version) return null;
            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
            foreach (var a in assets.EnumerateArray())
            {
                string name = Str(a, "name") ?? "";
                if (!name.StartsWith("TrainerBridge-", StringComparison.OrdinalIgnoreCase) || !name.EndsWith("-win-x64.zip", StringComparison.OrdinalIgnoreCase)) continue;
                string? url = Str(a, "browser_download_url");
                if (url is null || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) continue;
                long size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var n) ? n : 0;
                string? digest = Str(a, "digest");
                string? sha = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..].ToLowerInvariant() : null;
                return new Release(version, tag, Str(root, "html_url") ?? "", name, url, size, sha);
            }
            return null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>"v0.3.0", "0.3.0" or "0.3.0+abc123" as a version of three parts; null for anything else.</summary>
    public static Version? ParseVersion(string text)
    {
        var t = text.Trim();
        if (t.StartsWith('v') || t.StartsWith('V')) t = t[1..];
        int cut = t.IndexOfAny(['+', '-', ' ']);
        if (cut >= 0) t = t[..cut];
        if (!Version.TryParse(t, out var v)) return null;
        return new Version(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));
    }

    /// <summary>The release is a later version than <paramref name="current"/> (this build's version text).</summary>
    public static bool IsNewer(Release release, string current) => ParseVersion(current) is { } c && release.Version > c;

    static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
