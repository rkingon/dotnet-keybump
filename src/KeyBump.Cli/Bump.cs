using System.Globalization;

namespace KeyBump;

internal enum Bump
{
    Patch,
    Minor,
    Major,
}

/// <summary>The next version from the last release and the largest bump, as npm's semver increments it.</summary>
internal static class Versioning
{
    public static bool TryParseBump(string text, out Bump bump)
    {
        bump = text switch { "patch" => Bump.Patch, "minor" => Bump.Minor, "major" => Bump.Major, _ => (Bump)(-1) };
        return Enum.IsDefined(bump);
    }

    public static string Name(Bump bump) => bump.ToString().ToLowerInvariant();

    /// <summary>SemVer 2.0 precedence: cores by number, then a prerelease below its core, identifier by identifier.</summary>
    public static int Compare(string a, string b)
    {
        static (int[] Core, string[] Pre) Parse(string version)
        {
            var dash = version.IndexOf('-', StringComparison.Ordinal);
            var core = (dash < 0 ? version : version[..dash]).Split('.').Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
            return (core, dash < 0 ? [] : version[(dash + 1)..].Split('.'));
        }

        var (x, y) = (Parse(a), Parse(b));
        for (var i = 0; i < 3; i++)
        {
            if (x.Core[i] != y.Core[i])
            {
                return x.Core[i].CompareTo(y.Core[i]);
            }
        }

        if (x.Pre.Length == 0 || y.Pre.Length == 0)
        {
            return y.Pre.Length.CompareTo(x.Pre.Length);
        }

        for (var i = 0; i < Math.Min(x.Pre.Length, y.Pre.Length); i++)
        {
            var (p, q) = (x.Pre[i], y.Pre[i]);
            var (pn, qn) = (long.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var pv), long.TryParse(q, NumberStyles.None, CultureInfo.InvariantCulture, out var qv));
            var order = (pn, qn) switch
            {
                (true, true) => pv.CompareTo(qv),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(p, q),
            };
            if (order != 0)
            {
                return order;
            }
        }

        return x.Pre.Length.CompareTo(y.Pre.Length);
    }

    /// <summary>
    /// The bump that moves the version: below 1.0, SemVer's initial development, a major one moves like a minor, so
    /// 1.0.0 comes only when it's named.
    /// </summary>
    public static Bump Effective(string last, Bump bump, bool initialDevelopment) =>
        initialDevelopment && bump == Bump.Major && last.StartsWith("0.", StringComparison.Ordinal) ? Bump.Minor : bump;

    public static string Next(string last, Bump bump, string? pre)
    {
        var dash = last.IndexOf('-', StringComparison.Ordinal);
        var core = dash < 0 ? last : last[..dash];
        var prerelease = dash < 0 ? null : last[(dash + 1)..];
        var parts = core.Split('.').Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
        var (major, minor, patch) = (parts[0], parts[1], parts[2]);

        // A prerelease is on its way to its core: a bump it already covers releases that core (1.0.0-rc.1 + minor = 1.0.0).
        var target = bump switch
        {
            Bump.Major when prerelease is not null && minor == 0 && patch == 0 => core,
            Bump.Major => $"{major + 1}.0.0",
            Bump.Minor when prerelease is not null && patch == 0 => core,
            Bump.Minor => $"{major}.{minor + 1}.0",
            _ when prerelease is not null => core,
            _ => $"{major}.{minor}.{patch + 1}",
        };

        if (pre is null)
        {
            return target;
        }

        // Still on the same prerelease line: its last number moves (2.0.0-alpha.3 → 2.0.0-alpha.4).
        if (target == core && prerelease is not null && prerelease.Split('.')[0] == pre)
        {
            var identifiers = prerelease.Split('.');
            var lastNumber = identifiers.Length > 1 && int.TryParse(identifiers[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : (int?)null;
            return lastNumber is { } number
                ? $"{core}-{string.Join('.', identifiers[..^1])}.{number + 1}"
                : $"{core}-{prerelease}.1";
        }

        return $"{target}-{pre}.1";
    }
}
