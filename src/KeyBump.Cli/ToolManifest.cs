using System.Text.Json;
using System.Text.RegularExpressions;

namespace KeyBump;

/// <summary>
/// The repository's own dotnet tool manifest (never one a parent directory holds) and the exact KeyBump version it pins,
/// held to what dotnet tool restore needs of it, since the check workflow restores it.
/// </summary>
internal sealed partial record ToolManifest(string Path, string? Pin)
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
            // What dotnet tool restore reads: format 1, an isRoot flag, and each tool's NuGet version, string commands, and
            // optional rollForward flag.
            var manifest = document.RootElement;
            if (manifest.ValueKind != JsonValueKind.Object
                || !manifest.TryGetProperty("version", out var format) || format.ValueKind != JsonValueKind.Number || !format.TryGetInt32(out var number) || number != 1
                || !manifest.TryGetProperty("isRoot", out var isRoot) || isRoot.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                || !manifest.TryGetProperty("tools", out var tools) || tools.ValueKind != JsonValueKind.Object)
            {
                throw new KeyBumpException($"{path} isn't a tool manifest dotnet can restore: \"version\": 1, \"isRoot\" true or false, and a \"tools\" object.");
            }

            foreach (var tool in tools.EnumerateObject())
            {
                if (tool.Value.ValueKind != JsonValueKind.Object
                    || !tool.Value.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.String || !NuGetVersion().IsMatch(version.GetString()!)
                    || !tool.Value.TryGetProperty("commands", out var commands) || commands.ValueKind != JsonValueKind.Array || commands.GetArrayLength() == 0
                    || commands.EnumerateArray().Any(c => c.ValueKind != JsonValueKind.String)
                    || (tool.Value.TryGetProperty("rollForward", out var rollForward) && rollForward.ValueKind is not (JsonValueKind.True or JsonValueKind.False)))
                {
                    throw new KeyBumpException($"{path}: {tool.Name} isn't a tool dotnet can restore (a NuGet version, and its commands as strings).");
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

    // A NuGet version as restore parses one: two to four numbers, then an optional prerelease and metadata.
    [GeneratedRegex(@"\A[0-9]+(\.[0-9]+){1,3}(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?(\+[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?\z")]
    private static partial Regex NuGetVersion();
}
