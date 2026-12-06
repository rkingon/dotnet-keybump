using System.Text.Json;

namespace KeyBump;

/// <summary>
/// The repository's own dotnet tool manifest (never one a parent directory holds) and the exact KeyBump version it pins,
/// held to what dotnet tool restore needs of it, since the check workflow restores it.
/// </summary>
internal sealed record ToolManifest(string Path, string? Pin)
{
    private static readonly string[] Locations = [".config/dotnet-tools.json", "dotnet-tools.json"];

    public static ToolManifest? Find(string root) =>
        Locations.FirstOrDefault(l => File.Exists(System.IO.Path.Combine(root, l))) is { } path ? new ToolManifest(path, Read(root, path)) : null;

    private static string? Read(string root, string path)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(File.ReadAllText(System.IO.Path.Combine(root, path)));
        }
        catch (JsonException ex)
        {
            throw new KeyBumpException($"{path} isn't valid JSON: {ex.Message}", ex);
        }

        using (document)
        {
            var manifest = document.RootElement;
            if (manifest.ValueKind != JsonValueKind.Object
                || !manifest.TryGetProperty("version", out var format) || format.ValueKind != JsonValueKind.Number
                || !manifest.TryGetProperty("tools", out var tools) || tools.ValueKind != JsonValueKind.Object)
            {
                throw new KeyBumpException($"{path} isn't a tool manifest dotnet can restore: it needs a numeric \"version\" and a \"tools\" object.");
            }

            // What dotnet tool restore reads of every tool: an exact version and string commands.
            foreach (var tool in tools.EnumerateObject())
            {
                if (tool.Value.ValueKind != JsonValueKind.Object
                    || !tool.Value.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.String || version.GetString() is not { Length: > 0 }
                    || !tool.Value.TryGetProperty("commands", out var commands) || commands.ValueKind != JsonValueKind.Array || commands.GetArrayLength() == 0
                    || commands.EnumerateArray().Any(c => c.ValueKind != JsonValueKind.String))
                {
                    throw new KeyBumpException($"{path}: {tool.Name} isn't a tool dotnet can restore (a version, and its commands as strings).");
                }
            }

            var entries = tools.EnumerateObject().Where(t => t.Name.Equals("keybump", StringComparison.OrdinalIgnoreCase)).ToList();
            if (entries.Count == 0)
            {
                return null;
            }

            var entry = entries.Count == 1 ? entries[0].Value : throw new KeyBumpException($"{path} pins KeyBump {entries.Count} times.");
            return entry.GetProperty("version").GetString() is { } exact && Changelog.IsVersion(exact) && entry.GetProperty("commands").EnumerateArray().Any(c => c.GetString() == "keybump")
                ? exact
                : throw new KeyBumpException($"{path} pins KeyBump in a way dotnet can't restore (one exact version, the keybump command): pin it with dotnet tool install --local KeyBump --version <version>.");
        }
    }
}
