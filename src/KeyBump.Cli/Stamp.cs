namespace KeyBump;

internal static class Stamp
{
    /// <summary>Each file a stamp rule changes, with its text once the version is in.</summary>
    public static async Task<List<(string Path, string Text)>> PlanAsync(string root, IReadOnlyList<StampRule> rules, string version)
    {
        if (rules.Count == 0)
        {
            return [];
        }

        // What git tracks or would: an ignored build output is never stamped.
        var files = (await Shell.RunAsync("git", ["ls-files", "-co", "--exclude-standard", "-z"], root).ConfigureAwait(false))
            .Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var stamped = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            var globs = rule.Files.Select(Glob.Compile).ToList();
            var with = rule.With.Replace("{version}", version, StringComparison.Ordinal);
            foreach (var file in files.Where(f => globs.Any(g => g.IsMatch(f))))
            {
                var path = Path.Combine(root, file);
                if (!stamped.TryGetValue(file, out var text))
                {
                    if (!File.Exists(path))
                    {
                        continue;
                    }

                    text = await File.ReadAllTextAsync(path).ConfigureAwait(false);
                }

                if (text.Contains(rule.Replace, StringComparison.Ordinal))
                {
                    stamped[file] = text.Replace(rule.Replace, with, StringComparison.Ordinal);
                }
            }
        }

        return [.. stamped.Select(s => (s.Key, s.Value)).OrderBy(s => s.Key, StringComparer.Ordinal)];
    }
}
