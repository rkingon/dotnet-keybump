using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace KeyBump;

/// <summary>Each package's own id and version, read from its nuspec: what a push would actually publish.</summary>
internal static class PackedVersions
{
    public static IReadOnlyList<(string File, string Id, string Version)> Read(string directory)
    {
        if (!Directory.Exists(directory))
        {
            throw new KeyBumpException($"{directory} doesn't exist.");
        }

        var packages = new List<(string, string, string)>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.nupkg").Order(StringComparer.Ordinal))
        {
            try
            {
                using var archive = ZipFile.OpenRead(path);
                var nuspec = archive.Entries.SingleOrDefault(e => !e.FullName.Contains('/', StringComparison.Ordinal) && e.Name.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase))
                    ?? throw new KeyBumpException($"{Path.GetFileName(path)} has no nuspec.");
                using var stream = nuspec.Open();
                var metadata = XDocument.Load(stream).Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata");
                string? Field(string name) => metadata?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();
                packages.Add((Path.GetFileName(path), Field("id") ?? throw new KeyBumpException($"{Path.GetFileName(path)}'s nuspec has no id."),
                    Field("version") ?? throw new KeyBumpException($"{Path.GetFileName(path)}'s nuspec has no version.")));
            }
            catch (Exception ex) when (ex is InvalidDataException or XmlException or IOException)
            {
                throw new KeyBumpException($"{Path.GetFileName(path)} isn't a readable package: {ex.Message}", ex);
            }
        }

        return packages;
    }
}
