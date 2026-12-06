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

        var solution = Solution(root, config);
        var projects = Projects(solution);
        return projects.Count == 0 ? [] : await EvaluateAsync(root, projects, configuration, version).ConfigureAwait(false);
    }

    /// <summary>The solution a release packs, relative to its tree: config's, else the root's only one. Never outside the tree.</summary>
    /// <remarks>Spelled so a command line can't read it as a switch.</remarks>
    public static string SolutionOf(string root, Config config) => Path.GetRelativePath(root, Solution(root, config)).Replace('\\', '/') is var relative && relative.StartsWith('-')
        ? "./" + relative
        : relative;

    private static string Solution(string root, Config config)
    {
        root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        string path;
        if (config.Solution is { } configured)
        {
            path = Path.GetFullPath(Path.Combine(root, configured));
            if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new KeyBumpException($".keybump/config.json: solution \"{configured}\" is outside the repository.");
            }

            if (!File.Exists(path))
            {
                throw new KeyBumpException($".keybump/config.json: solution \"{configured}\" doesn't exist.");
            }
        }
        else
        {
            var found = Directory.EnumerateFiles(root, "*.slnx").Concat(Directory.EnumerateFiles(root, "*.sln")).ToList();
            path = found.Count switch
            {
                1 => found[0],
                0 => throw new KeyBumpException("No *.slnx or *.sln at the repository's root: set \"solution\" (or \"packages\") in .keybump/config.json."),
                _ => throw new KeyBumpException($"More than one solution at the root ({string.Join(", ", found.Select(Path.GetFileName))}): set \"solution\" in .keybump/config.json."),
            };
        }

        // A link could reach outside the release's commit, and build what it doesn't hold.
        for (var step = path; step.Length > root.Length; step = Path.GetDirectoryName(step)!)
        {
            if (new FileInfo(step).LinkTarget is not null)
            {
                throw new KeyBumpException($"The solution {Path.GetRelativePath(root, path)} is reached through a symbolic link ({Path.GetRelativePath(root, step)}): name it where it is.");
            }
        }

        return path;
    }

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

    private static string Escape(string value) => value
        .Replace("%", "%25", StringComparison.Ordinal)
        .Replace("$", "%24", StringComparison.Ordinal)
        .Replace("@", "%40", StringComparison.Ordinal)
        .Replace(";", "%3B", StringComparison.Ordinal)
        .Replace("'", "%27", StringComparison.Ordinal);

    [GeneratedRegex("""^Project\("[^"]*"\)\s*=\s*"[^"]*",\s*"([^"]+\.[a-z]+proj)"\s*,""", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex SlnProject();
}
