using System.Text.Json;

namespace KeyBump;

/// <summary>What a tree's global.json tells the SDK, read as the SDK reads it: comments and trailing commas allowed, anything but an object ignored.</summary>
internal static class GlobalJson
{
    public const string TestingPlatform = "Microsoft.Testing.Platform";

    /// <summary>Whether it pins an SDK version, which setup-dotnet's global-json-file needs.</summary>
    public static bool PinsSdk(string root) =>
        Read(root) is { } json && json.TryGetProperty("sdk", out var sdk) && sdk.ValueKind == JsonValueKind.Object
            && sdk.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.String;

    /// <summary>dotnet test's runner: Microsoft.Testing.Platform when it names it (in any case, as the SDK matches it), else VSTest.</summary>
    public static string TestRunner(string root) =>
        Read(root) is { } json && json.TryGetProperty("test", out var test) && test.ValueKind == JsonValueKind.Object
            && test.TryGetProperty("runner", out var runner) && runner.ValueKind == JsonValueKind.String
            && string.Equals(runner.GetString(), TestingPlatform, StringComparison.OrdinalIgnoreCase)
            ? TestingPlatform
            : "VSTest";

    private static JsonElement? Read(string root)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "global.json")), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return json.RootElement.ValueKind == JsonValueKind.Object ? json.RootElement.Clone() : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return null;
        }
    }
}
