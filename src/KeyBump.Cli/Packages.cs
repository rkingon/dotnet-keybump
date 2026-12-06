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
    public static string SolutionOf(string root, Config config) => Path.GetRelativePath(root, Solution(root, config)).Replace('\\', '/');

    private static string Solution(string root, Config config)
    {
        if (config.Solution is { } configured)
        {
            var path = Path.GetFullPath(Path.Combine(root, configured));
            if (!path.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new KeyBumpException($".keybump/config.json: solution \"{configured}\" is outside the repository.");
            }

            return File.Exists(path) ? path : throw new KeyBumpException($".keybump/config.json: solution \"{configured}\" doesn't exist.");
        }

        var found = Directory.EnumerateFiles(root, "*.slnx").Concat(Directory.EnumerateFiles(root, "*.sln")).ToList();
        return found.Count switch
        {
            1 => found[0],
            0 => throw new KeyBumpException("No *.slnx or *.sln at the repository's root: set \"solution\" (or \"packages\") in .keybump/config.json."),
            _ => throw new KeyBumpException($"More than one solution at the root ({string.Join(", ", found.Select(Path.GetFileName))}): set \"solution\" in .keybump/config.json."),
        };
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

    // One MSBuild process evaluates every project: a probe target is imported into each through
    // CustomAfterMicrosoftCommonTargets, so nothing in the repository changes and no restore is needed.
    private static async Task<IReadOnlyList<string>> EvaluateAsync(string root, List<string> projects, string? configuration, string? version)
    {
        var probe = Directory.CreateTempSubdirectory("keybump-");
        try
        {
            var targets = Path.Combine(probe.FullName, "probe.targets");
            new XDocument(new XElement("Project",
                new XElement("Target", new XAttribute("Name", "_KeyBumpProbe"), new XAttribute("Returns", "@(_KeyBumpProbe)"),
                    new XElement("ItemGroup",
                        new XElement("_KeyBumpProbe",
                            new XAttribute("Include", "$(MSBuildProjectFullPath)"),
                            new XAttribute("IsPackable", "$(IsPackable)"),
                            new XAttribute("PackageId", "$(PackageId)")))))).Save(targets);

            var proj = Path.Combine(probe.FullName, "probe.proj");
            new XDocument(new XElement("Project",
                new XElement("ItemGroup", projects.Select(p => new XElement("_KeyBumpProject", new XAttribute("Include", Escape(p))))),
                new XElement("Target", new XAttribute("Name", "Probe"), new XAttribute("Returns", "@(_KeyBumpResult)"),
                    new XElement("MSBuild",
                        new XAttribute("Projects", "@(_KeyBumpProject)"),
                        new XAttribute("Targets", "_KeyBumpProbe"),
                        new XAttribute("BuildInParallel", "true"),
                        new XAttribute("Properties", $"CustomAfterMicrosoftCommonTargets={Escape(targets)};CustomAfterMicrosoftCommonCrossTargetingTargets={Escape(targets)}"
                            + (configuration is null ? "" : $";Configuration={Escape(configuration)}") + (version is null ? "" : $";Version={Escape(version)}")),
                        new XElement("Output", new XAttribute("TaskParameter", "TargetOutputs"), new XAttribute("ItemName", "_KeyBumpResult")))))).Save(proj);

            // Run from the root so its global.json picks the SDK.
            var output = await Shell.RunAsync("dotnet", ["msbuild", proj, "-t:Probe", "-m", "-nologo", "-getTargetResult:Probe"], root).ConfigureAwait(false);
            using var result = JsonDocument.Parse(output);
            return [.. result.RootElement.GetProperty("TargetResults").GetProperty("Probe").GetProperty("Items").EnumerateArray()
                .Where(i => string.Equals(i.GetProperty("IsPackable").GetString(), "true", StringComparison.OrdinalIgnoreCase))
                .Select(i => i.GetProperty("PackageId").GetString()!)
                .Distinct(StringComparer.Ordinal)];
        }
        catch (JsonException ex)
        {
            throw new KeyBumpException($"Couldn't read MSBuild's evaluation of the solution's projects: {ex.Message}", ex);
        }
        finally
        {
            probe.Delete(recursive: true);
        }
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
