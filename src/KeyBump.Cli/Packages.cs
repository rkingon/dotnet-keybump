using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace KeyBump;

/// <summary>The solution's packable projects, by their evaluated <c>IsPackable</c> and <c>PackageId</c>, in solution order.</summary>
internal static partial class Packages
{
    /// <param name="configuration">The build configuration to evaluate in, as a pack builds; the projects' default when null.</param>
    /// <param name="version">The version a pack builds with, which a PackageId can name.</param>
    public static async Task<IReadOnlyList<string>> ResolveAsync(string root, Config config, string? configuration = null, string? version = null)
    {
        if (config.Packages is { } packages)
        {
            return packages;
        }

        var projects = Projects(Path.Combine(root, Select(root, config) ?? throw Unselected(root)));
        return projects.Count == 0 ? [] : await EvaluateAsync(root, projects, configuration, version).ConfigureAwait(false);
    }

    /// <summary>
    /// The solution a release packs, as its tree names it from the root (config's, else the root's only one), spelled so a
    /// command line can't read it as a switch.
    /// </summary>
    public static string SolutionOf(string root, Config config) => Spelled(Select(root, config) ?? throw Unselected(root));

    /// <summary>As <see cref="SolutionOf"/>, or null when config lists the packages, names no solution, and the root has no one solution of its own.</summary>
    public static string? SolutionOrNone(string root, Config config) =>
        Select(root, config) is { } selected ? Spelled(selected) : config.Packages is not null ? null : throw Unselected(root);

    private static string Spelled(string relative) => relative.StartsWith('-') ? "./" + relative : relative;

    /// <summary>
    /// The solution's path from the root, exactly as it's named and then built: config's, which names a file inside the
    /// repository with / and no . or .. (so nothing collapses before it's checked), else the root's only one. No part
    /// of it is a link, which could reach outside the release's commit. Null when config names none and the root
    /// hasn't exactly one.
    /// </summary>
    private static string? Select(string root, Config config)
    {
        string relative;
        if (config.Solution is { } configured)
        {
            if (Path.IsPathRooted(configured) || configured.Contains('\\', StringComparison.Ordinal) || configured.Split('/').Any(s => s is "" or "." or ".."))
            {
                throw new KeyBumpException($".keybump/config.json: solution \"{configured}\" isn't a file in the repository named from its root, with / and no . or .. (\"build/Acme.slnx\").");
            }

            relative = configured;
        }
        else if (RootSolutions(root) is [var only])
        {
            relative = only;
        }
        else
        {
            return null;
        }

        var step = root;
        foreach (var part in relative.Split('/'))
        {
            step = Path.Combine(step, part);
            if (new FileInfo(step).LinkTarget is not null)
            {
                throw new KeyBumpException($"The solution {relative} is reached through a symbolic link ({Path.GetRelativePath(root, step)}): name it where it is.");
            }
        }

        return File.Exists(step) ? relative : throw new KeyBumpException($".keybump/config.json: solution \"{relative}\" doesn't exist.");
    }

    private static KeyBumpException Unselected(string root) => RootSolutions(root) switch
    {
        [] => new KeyBumpException("No *.slnx or *.sln at the repository's root: set \"solution\" (or \"packages\") in .keybump/config.json."),
        var found => new KeyBumpException($"More than one solution at the root ({string.Join(", ", found)}): set \"solution\" in .keybump/config.json."),
    };

    private static List<string> RootSolutions(string root) =>
        [.. Directory.EnumerateFiles(root, "*.slnx").Concat(Directory.EnumerateFiles(root, "*.sln")).Select(f => Path.GetFileName(f))];

    private static List<string> Projects(string solution)
    {
        var directory = Path.GetDirectoryName(solution)!;
        IEnumerable<string> paths;
        try
        {
            paths = solution.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)
                ? XDocument.Load(solution).Descendants("Project").Select(p => (string?)p.Attribute("Path")).OfType<string>().ToList()
                : SlnProject().Matches(File.ReadAllText(solution)).Select(m => m.Groups[1].Value).ToList();
        }
        catch (System.Xml.XmlException ex)
        {
            throw new KeyBumpException($"{Path.GetFileName(solution)} isn't valid XML: {ex.Message}", ex);
        }

        return [.. paths.Select(p => Path.GetFullPath(Path.Combine(directory, p.Replace('\\', '/'))))];
    }

    // Each project evaluated as it is (nothing imported into it, so its own customizations stand), outer build for a
    // multi-target one, as pack sees it. Evaluation only: nothing restores or builds.
    private static async Task<IReadOnlyList<string>> EvaluateAsync(string root, List<string> projects, string? configuration, string? version)
    {
        using var slots = new SemaphoreSlim(Environment.ProcessorCount);
        var evaluated = await Task.WhenAll(projects.Select(async project =>
        {
            await slots.WaitAsync().ConfigureAwait(false);
            try
            {
                // Run from the root so its global.json picks the SDK.
                string[] args = ["msbuild", project, "-nologo", "-getProperty:IsPackable", "-getProperty:PackageId",
                    .. configuration is null ? Array.Empty<string>() : [$"-p:Configuration={Escape(configuration)}"],
                    .. version is null ? Array.Empty<string>() : [$"-p:Version={Escape(version)}"]];
                using var result = JsonDocument.Parse(await Shell.RunAsync("dotnet", args, root).ConfigureAwait(false));
                var properties = result.RootElement.GetProperty("Properties");
                return (Packable: string.Equals(properties.GetProperty("IsPackable").GetString(), "true", StringComparison.OrdinalIgnoreCase),
                    Id: properties.GetProperty("PackageId").GetString()!);
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                throw new KeyBumpException($"Couldn't read MSBuild's evaluation of {Path.GetRelativePath(root, project)}: {ex.Message}", ex);
            }
            finally
            {
                slots.Release();
            }
        })).ConfigureAwait(false);

        return [.. evaluated.Where(p => p.Packable).Select(p => p.Id).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>A value MSBuild reads back as written from a -p: argument, or a property list.</summary>
    public static string Escape(string value) => value
        .Replace("%", "%25", StringComparison.Ordinal)
        .Replace("$", "%24", StringComparison.Ordinal)
        .Replace("@", "%40", StringComparison.Ordinal)
        .Replace(";", "%3B", StringComparison.Ordinal)
        .Replace("'", "%27", StringComparison.Ordinal)
        .Replace(",", "%2C", StringComparison.Ordinal)
        .Replace("\"", "%22", StringComparison.Ordinal);

    [GeneratedRegex("""^Project\("[^"]*"\)\s*=\s*"[^"]*",\s*"([^"]+\.[a-z]+proj)"\s*,""", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex SlnProject();
}
