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
    public async Task A_projects_own_imports_still_name_its_package()
    {
        // The project's own after-targets set its id: discovery must evaluate it as pack does, imports and all.
        _repo.Write("Directory.Build.props", """
                <Project><PropertyGroup>
                  <CustomAfterMicrosoftCommonTargets>$(MSBuildThisFileDirectory)after.targets</CustomAfterMicrosoftCommonTargets>
                  <CustomAfterMicrosoftCommonCrossTargetingTargets>$(MSBuildThisFileDirectory)after.targets</CustomAfterMicrosoftCommonCrossTargetingTargets>
                </PropertyGroup></Project>
                """)
            .Write("after.targets", "<Project><PropertyGroup><PackageId>Acme.Distribution</PackageId></PropertyGroup></Project>")
            .Write("src/Acme/Acme.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFrameworks>net10.0;netstandard2.0</TargetFrameworks></PropertyGroup></Project>""")
            .Write("Acme.slnx", """<Solution><Project Path="src/Acme/Acme.csproj" /></Solution>""");

        var result = await _repo.RunAsync("packages");

        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Equal("Acme.Distribution\n", result.Output.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task A_solution_reached_through_a_link_is_refused()
    {
        var outside = Directory.CreateTempSubdirectory("keybump-outside-").FullName;
        File.WriteAllText(Path.Combine(outside, "External.slnx"), "<Solution />");
        Directory.CreateSymbolicLink(Path.Combine(_repo.Root, "linked"), outside);
        _repo.Write(".keybump/config.json", """{ "solution": "linked/External.slnx" }""");

        var result = await _repo.RunAsync("packages");

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("through a symbolic link (linked)", result.Error, StringComparison.Ordinal);
        Directory.Delete(outside, recursive: true);
    }

    [Theory]
    [InlineData("../Acme.slnx")]
    [InlineData("./Acme.slnx")]
    [InlineData("build/../Acme.slnx")]
    [InlineData("/tmp/Acme.slnx")]
    [InlineData("build\\Acme.slnx")]
    [InlineData("build//Acme.slnx")]
    public async Task A_solution_is_named_from_the_root_as_it_is(string solution)
    {
        _repo.Write("Acme.slnx", "<Solution />").Write("build/Acme.slnx", "<Solution />").Write(".keybump/config.json", $$"""{ "solution": {{System.Text.Json.JsonSerializer.Serialize(solution)}} }""");

        var result = await _repo.RunAsync("packages");

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("named from its root, with / and no . or ..", result.Error, StringComparison.Ordinal);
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
