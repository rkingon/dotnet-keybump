using System.Text.Json;

namespace KeyBump;

/// <summary>
/// The repository's own dotnet tool manifest (never one a parent directory holds) and the exact KeyBump version it pins.
/// The actions' installer reads it to the same contract.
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
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("tools", out var tools)
                || tools.ValueKind != JsonValueKind.Object)
            {
                throw new KeyBumpException($"{path} isn't a tool manifest: it needs a \"tools\" object.");
            }

            var entries = tools.EnumerateObject().Where(t => t.Name.Equals("keybump", StringComparison.OrdinalIgnoreCase)).ToList();
            if (entries.Count == 0)
            {
                return null;
            }

            // What dotnet tool restore needs of a pin: one entry, an exact version, and the keybump command.
            var entry = entries.Count == 1 ? entries[0].Value : throw new KeyBumpException($"{path} pins KeyBump {entries.Count} times.");
            return entry.ValueKind == JsonValueKind.Object
                && entry.TryGetProperty("version", out var version)
                && version.ValueKind == JsonValueKind.String
                && version.GetString() is { } exact
                && Changelog.IsVersion(exact)
                && entry.TryGetProperty("commands", out var commands)
                && commands.ValueKind == JsonValueKind.Array
                && commands.EnumerateArray().Any(c => c.ValueKind == JsonValueKind.String && c.GetString() == "keybump")
                    ? exact
                    : throw new KeyBumpException($"{path} pins KeyBump in a way dotnet can't restore (one exact version, the keybump command): pin it with dotnet tool install --local KeyBump --version <version>.");
        }
    }
}
