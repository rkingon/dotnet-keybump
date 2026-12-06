namespace KeyBump.Tests;

public sealed class PackagesTests : IDisposable
{
    private readonly TempRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task Packable_projects_in_solution_order_by_their_package_id()
    {
        // Nothing packs unless its project says so.
        _repo.Write("Directory.Build.props", "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework><IsPackable>false</IsPackable></PropertyGroup></Project>")
            .Write("src/Zed/Zed.csproj", Project("<IsPackable>true</IsPackable>"))
            .Write("src/Alpha/Alpha.csproj", Project("<IsPackable>true</IsPackable><PackageId>Alpha.Renamed</PackageId>"))
            .Write("tests/Alpha.Tests/Alpha.Tests.csproj", Project(""))
            .Write("Demo.slnx", """
                <Solution>
                  <Folder Name="/src/">
                    <Project Path="src/Zed/Zed.csproj" />
                    <Project Path="src/Alpha/Alpha.csproj" />
                  </Folder>
                  <Folder Name="/tests/">
                    <Project Path="tests/Alpha.Tests/Alpha.Tests.csproj" />
                  </Folder>
                </Solution>
                """);
        Directory.CreateDirectory(_repo.Path("src/Zed/deeper"));

        var result = await TempRepo.RunInAsync(_repo.Path("src/Zed/deeper"), "packages");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("Zed\nAlpha.Renamed\n", result.Output.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task A_multi_target_project_is_found_like_any_other()
    {
        _repo.Write("Directory.Build.props", "<Project />")
            .Write("src/Acme/Acme.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFrameworks>net10.0;netstandard2.0</TargetFrameworks></PropertyGroup></Project>""")
            .Write("Acme.slnx", """<Solution><Project Path="src/Acme/Acme.csproj" /></Solution>""");

        var result = await _repo.RunAsync("packages");

        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Equal("Acme\n", result.Output.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task Two_solutions_need_one_named()
    {
        _repo.Write("A.slnx", "<Solution />").Write("B.sln", "");
        var result = await _repo.RunAsync("packages");
        Assert.Equal(2, result.ExitCode);
        Assert.Contains("More than one solution", result.Error, StringComparison.Ordinal);
    }

    private static string Project(string properties) => $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup>{properties}</PropertyGroup></Project>";
}
