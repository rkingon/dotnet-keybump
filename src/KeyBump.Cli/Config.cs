using System.Text.Json;

namespace KeyBump;

/// <summary>A literal written before its version is known, swapped for it at release in the files it names.</summary>
internal sealed record StampRule(IReadOnlyList<string> Files, string Replace, string With);

/// <summary>Releases past the newest <see cref="Keep"/> move to <c>&lt;Directory&gt;/&lt;version&gt;.md</c>.</summary>
internal sealed record ArchiveRule(int Keep, string Directory);

internal sealed record Config(
    string Changelog,
    string? Solution,
    IReadOnlyList<string> Sections,
    IReadOnlyList<string>? Packages,
    IReadOnlyList<string> Watch,
    IReadOnlyList<StampRule> Stamp,
    ArchiveRule? Archive,
    bool InitialDevelopment,
    string? Pre)
{
    public const string PackagesSection = "@packages";
    public const string Upgrading = "Upgrading";

    public static readonly Config Default = new("CHANGELOG.md", null, [Upgrading, PackagesSection, "Docs", "Decisions"], null, ["src/**"], [], null, InitialDevelopment: true, Pre: null);

    public static Config Load(string root)
    {
        var path = Path.Combine(root, ChangeFile.Directory, "config.json");
        return File.Exists(path) ? Parse(File.ReadAllText(path)) : Default;
    }

    /// <summary>The config a commit holds, so a decision made from it is that commit's.</summary>
    public static async Task<Config> AtAsync(string root, string commit) =>
        await Git.ShowAsync(root, commit, $"{ChangeFile.Directory}/config.json").ConfigureAwait(false) is { } text ? Parse(text) : Default;

    public static Config Parse(string text)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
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
                    "stamp" => config with { Stamp = Stamps(property) },
                    "archive" => config with { Archive = ArchiveOf(property) },
                    "initialDevelopment" => config with { InitialDevelopment = Boolean(property) },
                    "pre" => config with { Pre = String(property) },
                    _ => throw new KeyBumpException($".keybump/config.json: unknown key \"{property.Name}\"; known: changelog, solution, sections, packages, watch, stamp, archive, initialDevelopment, pre."),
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

    private static StampRule[] Stamps(JsonProperty property) =>
        property.Value.ValueKind == JsonValueKind.Array
            ? [.. property.Value.EnumerateArray().Select(rule =>
            {
                var fields = Fields(rule, "stamp", "files", "replace", "with");
                var with = String(fields["with"], "stamp's with");
                return with.Contains("{version}", StringComparison.Ordinal)
                    ? new StampRule(Strings(fields["files"], "stamp's files"), String(fields["replace"], "stamp's replace"), with)
                    : throw new KeyBumpException(".keybump/config.json: a stamp's \"with\" needs {version}, where the release's version goes.");
            })]
            : throw new KeyBumpException(".keybump/config.json: \"stamp\" must be an array of { files, replace, with }.");

    private static ArchiveRule ArchiveOf(JsonProperty property)
    {
        var fields = Fields(property.Value, "archive", "keep", "directory");
        return fields["keep"].ValueKind == JsonValueKind.Number && fields["keep"].TryGetInt32(out var keep) && keep >= 1
            ? new ArchiveRule(keep, String(fields["directory"], "archive's directory").TrimEnd('/'))
            : throw new KeyBumpException(".keybump/config.json: archive's \"keep\" must be a whole number, at least 1.");
    }

    private static Dictionary<string, JsonElement> Fields(JsonElement element, string name, params string[] required)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new KeyBumpException($".keybump/config.json: \"{name}\" must be an object with {string.Join(", ", required)}.");
        }

        var fields = element.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
        var unknown = fields.Keys.FirstOrDefault(k => !required.Contains(k, StringComparer.Ordinal));
        var missing = required.FirstOrDefault(k => !fields.ContainsKey(k));
        return unknown is not null ? throw new KeyBumpException($".keybump/config.json: {name} has an unknown key \"{unknown}\".")
            : missing is not null ? throw new KeyBumpException($".keybump/config.json: {name} needs \"{missing}\".")
            : fields;
    }

    private static string String(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : throw new KeyBumpException($".keybump/config.json: {name} must be a non-empty string.");

    private static string[] Strings(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Array
        && value.EnumerateArray().ToArray() is var items
        && items.All(i => i.ValueKind == JsonValueKind.String && i.GetString() is { Length: > 0 })
            ? [.. items.Select(i => i.GetString()!)]
            : throw new KeyBumpException($".keybump/config.json: {name} must be an array of non-empty strings.");

    private static bool Boolean(JsonProperty property) =>
        property.Value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new KeyBumpException($".keybump/config.json: \"{property.Name}\" must be true or false."),
        };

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
