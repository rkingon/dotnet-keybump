using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace KeyBump;

/// <summary>A package file and the id and version its own nuspec gives: what a push would actually publish.</summary>
internal sealed record Packed(string File, string Id, string Version, bool Symbols)
{
    public static IReadOnlyList<Packed> Read(string directory) =>
        [.. Directory.EnumerateFiles(directory, "*.nupkg", AnyCase).Concat(Directory.EnumerateFiles(directory, "*.snupkg", AnyCase))
            .Order(StringComparer.Ordinal).Select(ReadOne)];

    // Whatever the extension's case, hidden files included, as the plain overload lists them.
    private static readonly EnumerationOptions AnyCase = new() { MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0, IgnoreInaccessible = false };

    private static Packed ReadOne(string path)
    {
        var file = Path.GetFileName(path);

        try
        {
            using var archive = ZipFile.OpenRead(path);
            var nuspecs = archive.Entries.Where(e => !e.FullName.Contains('/', StringComparison.Ordinal) && e.Name.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase)).ToList();
            if (nuspecs.Count != 1)
            {
                throw new KeyBumpException($"{file} has {nuspecs.Count} nuspecs at its root: a package has one.");
            }

            using var stream = nuspecs[0].Open();
            var metadata = XDocument.Load(stream).Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata");
            string Field(string name) => metadata?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() is { Length: > 0 } value
                ? value
                : throw new KeyBumpException($"{file}'s nuspec has no {name}.");
            var (id, version) = (Field("id"), Field("version"));

            // Named by its identity, with or without its version, so a prerelease that ends in ".symbols" is still a package.
            if (string.Equals(file, $"{id}.{version}.symbols.nupkg", StringComparison.OrdinalIgnoreCase) || string.Equals(file, $"{id}.symbols.nupkg", StringComparison.OrdinalIgnoreCase))
            {
                throw new KeyBumpException($"{file} is a legacy symbols package, which nuget.org doesn't take: pack symbols as .snupkg (SymbolPackageFormat snupkg), or none.");
            }

            return new Packed(file, id, version, path.EndsWith(".snupkg", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or IOException)
        {
            throw new KeyBumpException($"{file} isn't a readable package: {ex.Message}", ex);
        }
    }
}
