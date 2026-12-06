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

            var entry = tools.EnumerateObject().FirstOrDefault(t => t.Name.Equals("keybump", StringComparison.OrdinalIgnoreCase));
            if (entry.Value.ValueKind == JsonValueKind.Undefined)
            {
                return null;
            }

            return entry.Value.ValueKind == JsonValueKind.Object
                && entry.Value.TryGetProperty("version", out var version)
                && version.ValueKind == JsonValueKind.String
                && version.GetString() is { } exact
                && Changelog.IsVersion(exact)
                    ? exact
                    : throw new KeyBumpException($"{path} pins KeyBump to something that isn't one exact version: pin it with dotnet tool install --local KeyBump --version <version>.");
        }
    }
}
