using System.IO.Compression;

namespace KeyBump.Tests;

public sealed class VerifyPackagesTests : IDisposable
{
    private readonly TempRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    private void Package(string file, string id, string version)
    {
        using var zip = ZipFile.Open(_repo.Path($"out/{file}"), ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry($"{id}.nuspec").Open());
        writer.Write($"""<?xml version="1.0"?><package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd"><metadata><id>{id}</id><version>{version}</version></metadata></package>""");
    }

    [Fact]
    public async Task Every_package_is_the_release_or_none_is_pushed()
    {
        Directory.CreateDirectory(_repo.Path("out"));
        Package("Acme.1.2.0.nupkg", "Acme", "1.2.0");
        Package("Acme.Http.1.2.0.nupkg", "Acme.Http", "1.2.0");
        File.WriteAllText(_repo.Path("out/Acme.1.2.0.snupkg"), "symbols aren't read");

        var ok = await _repo.RunAsync("verify-packages", "out", "--version", "1.2.0");
        Assert.Equal(0, ok.ExitCode);
        Assert.Equal("Acme 1.2.0\nAcme.Http 1.2.0\n", ok.Output.ReplaceLineEndings("\n"));

        Package("Other.9.9.9.nupkg", "Other", "9.9.9");
        var wrong = await _repo.RunAsync("verify-packages", "out", "--version", "1.2.0");
        Assert.Equal(1, wrong.ExitCode);
        Assert.Contains("Other.9.9.9.nupkg is Other 9.9.9, not 1.2.0", wrong.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_or_something_unreadable_fails()
    {
        Directory.CreateDirectory(_repo.Path("out"));
        Assert.Equal(1, (await _repo.RunAsync("verify-packages", "out", "--version", "1.2.0")).ExitCode);

        File.WriteAllText(_repo.Path("out/Acme.1.2.0.nupkg"), "not a zip");
        var unreadable = await _repo.RunAsync("verify-packages", "out", "--version", "1.2.0");
        Assert.Equal(2, unreadable.ExitCode);
        Assert.Contains("isn't a readable package", unreadable.Error, StringComparison.Ordinal);
    }
}
