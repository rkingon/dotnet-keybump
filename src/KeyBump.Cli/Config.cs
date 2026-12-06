using System.Text.Json;

namespace KeyBump;

internal sealed record Config(string Changelog, string? Solution, IReadOnlyList<string> Sections, IReadOnlyList<string>? Packages, IReadOnlyList<string> Watch)
{
    public const string PackagesSection = "@packages";
    public const string Upgrading = "Upgrading";

    public static readonly Config Default = new("CHANGELOG.md", null, [Upgrading, PackagesSection, "Docs", "Decisions"], null, ["src/**"]);

    public static Config Load(string root)
    {
        var path = Path.Combine(root, ChangeFile.Directory, "config.json");
        if (!File.Exists(path))
        {
            return Default;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException ex)
        {
            throw new KeyBumpException($".keybump/config.json: {ex.Message}", ex);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new KeyBumpException(".keybump/config.json: expected an object.");
            }

            var config = Default;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                config = property.Name switch
                {
                    "changelog" => config with { Changelog = String(property) },
                    "solution" => config with { Solution = String(property) },
                    "sections" => config with { Sections = Strings(property) },
                    "packages" => config with { Packages = Strings(property) },
                    "watch" => config with { Watch = Strings(property) },
                    _ => throw new KeyBumpException($".keybump/config.json: unknown key \"{property.Name}\"; known: changelog, solution, sections, packages, watch."),
                };
            }

            if (!config.Sections.Contains(PackagesSection, StringComparer.Ordinal) && config.Packages is not null)
            {
                throw new KeyBumpException($".keybump/config.json: \"packages\" is set but \"sections\" has no \"{PackagesSection}\" to put them.");
            }

            var duplicate = config.Sections.GroupBy(s => s, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
            return duplicate is null ? config : throw new KeyBumpException($".keybump/config.json: \"{duplicate.Key}\" is in \"sections\" twice.");
        }
    }

    private static string String(JsonProperty property) =>
        property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() is { Length: > 0 } value
            ? value
            : throw new KeyBumpException($".keybump/config.json: \"{property.Name}\" must be a non-empty string.");

    private static string[] Strings(JsonProperty property) =>
        property.Value.ValueKind == JsonValueKind.Array
        && property.Value.EnumerateArray().ToArray() is var items
        && items.All(i => i.ValueKind == JsonValueKind.String && i.GetString() is { Length: > 0 })
            ? [.. items.Select(i => i.GetString()!)]
            : throw new KeyBumpException($".keybump/config.json: \"{property.Name}\" must be an array of non-empty strings.");
}
