using System.Diagnostics;

namespace KeyBump.Tests;

/// <summary>
/// release-pr and publish run as a workflow runs them: this build of keybump, in its own process, in a clone of a real
/// remote (a bare repository). gh is a stub that logs what it was asked; creating a release tags the remote, as GitHub
/// does, so a rerun has to fetch it like a fresh checkout would. Packages are pushed for real, to a folder feed: nothing
/// here reaches the network.
/// </summary>
public sealed class ReleaseCommandTests : IDisposable
{
    private static readonly string Scripts = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../actions/scripts"));

    // A real package: a zip whose nuspec carries the version; it also records the tree it was packed from.
    private const string Pack = """
        echo "$VERSION $(git rev-parse HEAD) $(git status --porcelain | wc -l | tr -d ' ')" >> "$PACK_LOG"
        for id in ${PACK_IDS:-Acme}; do
          (cd "$OUT" && printf '<package><metadata><id>%s</id><version>%s</version><authors>Acme</authors><description>Acme.</description></metadata></package>' "$id" "${PACKED:-$VERSION}" > "$id.nuspec" \
            && zip -q "$id.$VERSION.nupkg" "$id.nuspec" && rm "$id.nuspec")
        done
        """;

    private readonly string _root = Directory.CreateTempSubdirectory("keybump-release-").FullName;
    private readonly string _origin;
    private readonly string _bin;
    private readonly TempRepo _work;

    public ReleaseCommandTests()
    {
        _origin = Path.Combine(_root, "origin.git");
        _bin = Directory.CreateDirectory(Path.Combine(_root, "bin")).FullName;
        var dotnet = RealDotnet();
        Script(_bin, "keybump", $"exec '{dotnet}' '{Path.Combine(AppContext.BaseDirectory, "keybump.dll")}' \"$@\"");
        Script(_bin, "gh", """
            shift
            method="$2"; path="$3"; shift 3
            fields=(); jq=""; paginate=""
            while [ $# -gt 0 ]; do
              case "$1" in -f|-F) fields+=("$2"); shift 2 ;; --jq) jq="$2"; shift 2 ;; --paginate) paginate=1; shift ;; *) shift ;; esac
            done
            short=()
            for f in "${fields[@]}"; do case "$f" in body=*) short+=("body") ;; *) short+=("$f") ;; esac; done
            echo "gh $method $path ${short[*]}" >> "$STUB_LOG"
            case "$method $path" in
              "GET "*/pulls)
                # The API's own JSON, two pages of it, through the caller's --jq: page two only comes with --paginate.
                [ -n "$jq" ] || { echo "gh stub: a list is read through --jq" >&2; exit 1; }
                case " ${fields[*]} " in
                  *" state=closed "*)
                    page1='[{"number":1,"merged_at":null,"head":{"sha":"1111111111111111111111111111111111111111"}}]'
                    page2=$(printf '%s\n' ${GH_MERGED:-} | jq -R 'select(length > 0)' | jq -s 'map({number: 2, merged_at: "2026-01-01T00:00:00Z", head: {sha: .}})') ;;
                  *)
                    # "number base [head]": the head is the branch's tip on origin unless a test names a stale one.
                    for f in "${fields[@]}"; do case "$f" in head=*) branch="${f#head=*:}" ;; esac; done
                    tip=$(git ls-remote origin "refs/heads/$branch" | cut -f1)
                    page1=$(printf '%s\n' "${GH_OPEN:-}" | sed '/^$/d' | while read -r n b h; do
                      jq -n --argjson n "$n" --arg b "$b" --arg h "${h:-$tip}" '{number: $n, head: {sha: $h}, base: {ref: $b}}'; done | jq -s .)
                    page2='[]' ;;
                esac
                jq -r "$jq" <<< "$page1"
                if [ -n "$paginate" ]; then jq -r "$jq" <<< "$page2"; fi ;;
              "POST "*/releases)
                for f in "${fields[@]}"; do case "$f" in tag_name=*) tag="${f#tag_name=}" ;; target_commitish=*) commit="${f#target_commitish=}" ;; esac; done
                git -C '{ORIGIN}' tag "$tag" "$commit" ;;
            esac
            """.Replace("{ORIGIN}", _origin, StringComparison.Ordinal));

        Run(_root, "git", "init", "-q", "--bare", "-b", "main", "origin.git");
        _work = Clone();
        _work.Write(".keybump/config.json", """{ "packages": ["Acme"] }""")
            .Write("CHANGELOG.md", "# Changelog\n\n## 0.1.0 (2026-01-01)\n\nFirst.\n")
            .Commit("0.1.0");
        _work.Git("tag", "v0.1.0");
        _work.Git("push", "-q", "origin", "main", "v0.1.0");
    }

    private string Log => Path.Combine(_root, "stub.log");

    private string[] Logged => File.Exists(Log) ? File.ReadAllLines(Log) : [];

    private string[] Packed => File.Exists(Path.Combine(_root, "pack.log")) ? File.ReadAllLines(Path.Combine(_root, "pack.log")) : [];

    private string Feed => Directory.CreateDirectory(Path.Combine(_root, "feed")).FullName;

    private string[] Pushed => [.. Directory.EnumerateFiles(Feed, "*.nupkg", SearchOption.AllDirectories).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)];

    public void Dispose()
    {
        _work.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task A_release_pr_is_drafted_from_a_shallow_checkout_and_opened()
    {
        Change("a", "minor");
        using var shallow = Clone(depth: 1);

        var result = await KeyBumpAsync(shallow, ["release-pr", "--base", "main"]);

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Contains("## 0.2.0 (", Remote("keybump/release:CHANGELOG.md"), StringComparison.Ordinal);
        Assert.Contains("TODO(keybump)", Remote("keybump/release:CHANGELOG.md"), StringComparison.Ordinal);
        Assert.Contains("\nKeyBump-Release: 0.2.0", Run(_origin, "git", "log", "-1", "--format=%B", "keybump/release").Output, StringComparison.Ordinal);
        Assert.Equal(["gh GET repos/acme/acme/pulls state=open head=acme:keybump/release", "gh POST repos/acme/acme/pulls head=keybump/release base=main title=Release 0.2.0 body"], Logged);
    }

    [Fact]
    public async Task A_rebuild_starts_from_the_base_tip_and_keeps_the_written_summary()
    {
        Change("a", "minor");
        await KeyBumpAsync(_work, ["release-pr", "--base", "main"]);
        Summarize("Written by a person.");

        // A run for an older event: its checkout predates the next change, which the rebuild still takes.
        using var stale = Clone();
        Change("b", "patch");
        File.Delete(Log);

        var result = await KeyBumpAsync(stale, ["release-pr", "--base", "main"], ("GH_OPEN", "7 main"));

        Assert.True(result.ExitCode == 0, result.Output);
        var changelog = Remote("keybump/release:CHANGELOG.md");
        Assert.Contains("\n\nWritten by a person.\n", changelog, StringComparison.Ordinal);
        Assert.Contains("- b", changelog, StringComparison.Ordinal);
        Assert.Contains("gh PATCH repos/acme/acme/pulls/7 base=main title=Release 0.2.0 body", Logged);
    }

    [Fact]
    public async Task A_rebuild_that_loses_its_lease_starts_again_and_keeps_what_was_written_meanwhile()
    {
        Change("a", "minor");
        await KeyBumpAsync(_work, ["release-pr", "--base", "main"]);
        Change("b", "patch");

        // Someone writes the summary after the rebuild read the branch and before it pushes: a hook on the rebuild's
        // own commit, once. The push's lease is then stale, so it reads again.
        Script(Path.Combine(_work.Root, ".git", "hooks"), "post-commit", $"""
            unset GIT_DIR GIT_WORK_TREE GIT_INDEX_FILE GIT_PREFIX
            [ -f '{_root}/raced' ] && exit 0
            touch '{_root}/raced'
            cd '{_root}' && rm -rf racer && git clone -q '{_origin}' racer && cd racer
            git -c user.email=t@e -c user.name=T checkout -q keybump/release
            sed -i.bak 's/^TODO(keybump): what this release is\.$/Written meanwhile./' CHANGELOG.md && rm CHANGELOG.md.bak
            git -c user.email=t@e -c user.name=T commit -q -am summary && git push -q origin keybump/release
            """);

        var result = await KeyBumpAsync(_work, ["release-pr", "--base", "main"], ("GH_OPEN", "7 main"));

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Contains("moved while it was rebuilt; again (1 of 3)", result.Output, StringComparison.Ordinal);
        var changelog = Remote("keybump/release:CHANGELOG.md");
        Assert.Contains("\n\nWritten meanwhile.\n", changelog, StringComparison.Ordinal);
        Assert.Contains("- b", changelog, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_withdrawn_change_closes_its_release_pr_and_deletes_the_branch()
    {
        Change("a", "minor");
        await KeyBumpAsync(_work, ["release-pr", "--base", "main"]);
        _work.Git("checkout", "-q", "main");
        _work.Git("rm", "-q", ".keybump/a.md");
        _work.Commit("revert a");
        _work.Git("push", "-q", "origin", "main");
        File.Delete(Log);

        var result = await KeyBumpAsync(_work, ["release-pr", "--base", "main"], ("GH_OPEN", "7 main"));

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Null(RemoteSha("keybump/release"));
        Assert.Equal(["gh GET repos/acme/acme/pulls state=open head=acme:keybump/release", "gh POST repos/acme/acme/issues/7/comments body", "gh PATCH repos/acme/acme/pulls/7 state=closed"], Logged);
    }

    [Fact]
    public async Task Nothing_pending_and_no_release_pr_does_nothing()
    {
        var result = await KeyBumpAsync(_work, ["release-pr", "--base", "main"]);

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Equal(["gh GET repos/acme/acme/pulls state=open head=acme:keybump/release"], Logged);
        Assert.Null(RemoteSha("keybump/release"));
    }

    [Theory]
    [InlineData("main", "can't be main itself")]
    [InlineData("bad..name", "isn't a branch name")]
    public async Task A_release_branch_that_cant_be_one_is_refused(string branch, string message)
    {
        Change("a", "minor");
        var before = RemoteSha("main");

        var result = await KeyBumpAsync(_work, ["release-pr", "--base", "main", "--branch", branch]);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains(message, result.Output, StringComparison.Ordinal);
        Assert.Equal(before, RemoteSha("main"));
    }

    [Theory]
    [InlineData("backup/keybump/release")]
    [InlineData("backup/refs/heads/keybump/release")]
    public async Task A_branch_whose_name_only_ends_the_same_isnt_the_release_branch(string other)
    {
        Change("a", "minor");
        _work.Git("push", "-q", "origin", $"HEAD:refs/heads/{other}");

        var result = await KeyBumpAsync(_work, ["release-pr", "--base", "main"]);

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Contains("TODO(keybump)", Remote("keybump/release:CHANGELOG.md"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_branch_name_goes_to_github_as_written()
    {
        Change("a", "minor");

        var result = await KeyBumpAsync(_work, ["release-pr", "--base", "main", "--branch", "release+one#2"]);

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Contains("gh GET repos/acme/acme/pulls state=open head=acme:release+one#2", Logged);
    }

    [Fact]
    public async Task Publish_ships_each_release_from_its_own_clean_tree_and_a_rerun_from_a_fresh_checkout_resumes()
    {
        var second = Release("0.2.0");
        var third = Release("0.3.0-rc.1");
        _work.Write("src/later.cs", "later").Commit("later");
        _work.Git("push", "-q", "origin", "main");

        using (var first = Clone())
        {
            var failed = await KeyBumpAsync(first, ["publish", "--source", Feed, "--pack", $"[ \"$VERSION\" != 0.3.0-rc.1 ]\n{Pack}"]);
            Assert.True(failed.ExitCode != 0 && failed.Output.Contains("0.3.0-rc.1's pack failed", StringComparison.Ordinal), failed.Output);
        }

        Assert.Equal([$"gh POST repos/acme/acme/releases tag_name=v0.2.0 target_commitish={second} name=v0.2.0 body prerelease=false"], Logged);
        Assert.Equal(["Acme.0.2.0.nupkg"], Pushed);
        Assert.Equal([$"0.2.0 {second} 0"], Packed);
        File.Delete(Log);

        using var rerun = Clone();
        var result = await KeyBumpAsync(rerun, ["publish", "--source", Feed, "--pack", Pack]);

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Equal([$"gh POST repos/acme/acme/releases tag_name=v0.3.0-rc.1 target_commitish={third} name=v0.3.0-rc.1 body prerelease=true"], Logged);
        Assert.Equal(["Acme.0.2.0.nupkg", "Acme.0.3.0-rc.1.nupkg"], Pushed);

        // Each packed from its own commit, in a clean tree, not from the later commit the runs started on.
        Assert.Equal([$"0.2.0 {second} 0", $"0.3.0-rc.1 {third} 0"], Packed);
    }

    [Fact]
    public async Task A_release_whose_tree_fails_check_isnt_published()
    {
        _work.Write(".keybump/broken.md", "## Nope\n- a\n");
        Release("0.2.0");
        using var clone = Clone();

        var result = await KeyBumpAsync(clone, ["publish", "--source", Feed, "--pack", Pack]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("doesn't pass check", result.Output, StringComparison.Ordinal);
        Assert.Empty(Pushed);
        Assert.Empty(Logged);
        Assert.Empty(Packed);
    }

    [Theory]
    [InlineData("true", "Acme wasn't packed")]
    [InlineData("export PACKED=9.9.9", "is Acme 9.9.9, not 0.2.0")]
    [InlineData("export PACK_IDS=Acme", "Acme.Http wasn't packed")]
    [InlineData("SYMBOLS", "Acme.0.2.0.snupkg is Acme 0.1.0, not 0.2.0")]
    [InlineData("TWO", "has 2 nuspecs at its root")]
    [InlineData("ODD", "Odd.0.2.0.snupkg isn't the symbols of a package beside it")]
    [InlineData("EXTRA", "Extra.0.2.0.nupkg is Extra, which this commit doesn't ship")]
    public async Task A_pack_that_isnt_exactly_this_release_publishes_nothing(string setup, string message)
    {
        _work.Write(".keybump/config.json", """{ "packages": ["Acme", "Acme.Http"] }""");
        Release("0.2.0");
        using var clone = Clone();
        var pack = setup switch
        {
            "true" => "true",
            "SYMBOLS" => $"export PACK_IDS='Acme Acme.Http'\n{Pack}\ncd \"$OUT\" && printf '<package><metadata><id>Acme</id><version>0.1.0</version></metadata></package>' > s.nuspec && zip -q Acme.0.2.0.snupkg s.nuspec",
            "TWO" => $"export PACK_IDS='Acme Acme.Http'\n{Pack}\ncd \"$OUT\" && echo '<package/>' > b.nuspec && zip -q Acme.0.2.0.nupkg b.nuspec",
            "ODD" => $"export PACK_IDS='Acme Acme.Http'\n{Pack}\ncd \"$OUT\" && printf '<package><metadata><id>Acme</id><version>0.2.0</version></metadata></package>' > s.nuspec && zip -q Odd.0.2.0.snupkg s.nuspec",
            "EXTRA" => $"export PACK_IDS='Acme Acme.Http Extra'\n{Pack}",
            _ => $"{setup}\n{Pack}",
        };

        var result = await KeyBumpAsync(clone, ["publish", "--source", Feed, "--pack", setup.StartsWith("export PACKED", StringComparison.Ordinal) ? $"export PACK_IDS='Acme Acme.Http'\n{pack}" : pack]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains(message, result.Output, StringComparison.Ordinal);
        Assert.Empty(Logged);
        Assert.Empty(Pushed);
    }

    [Fact]
    public async Task With_everything_published_publish_does_nothing_and_needs_no_key()
    {
        var result = await KeyBumpAsync(_work, ["publish", "--source", Feed, "--pack", Pack], ("NUGET_API_KEY", ""));

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Empty(Logged);
    }

    [Fact]
    public async Task A_branch_that_isnt_keybumps_is_left_alone()
    {
        _work.Git("push", "-q", "origin", "main:refs/heads/maintenance");

        var withdraw = await KeyBumpAsync(_work, ["release-pr", "--base", "main", "--branch", "maintenance"]);
        Change("a", "minor");
        var draft = await KeyBumpAsync(_work, ["release-pr", "--base", "main", "--branch", "maintenance"]);

        Assert.Equal(2, withdraw.ExitCode);
        Assert.Equal(2, draft.ExitCode);
        Assert.Contains("KeyBump leaves it alone", draft.Output, StringComparison.Ordinal);
        Assert.NotNull(RemoteSha("maintenance"));
        Assert.DoesNotContain("TODO(keybump)", Remote("maintenance:CHANGELOG.md"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_open_release_prs_stop_it_before_anything_is_pushed()
    {
        Change("a", "minor");

        var result = await KeyBumpAsync(_work, ["release-pr", "--base", "main"], ("GH_OPEN", "7 main\n8 main"));

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("2 pull requests are open", result.Output, StringComparison.Ordinal);
        Assert.Null(RemoteSha("keybump/release"));
    }

    [Fact]
    public async Task Nothing_to_ship_or_a_feed_that_could_vanish_publishes_nothing()
    {
        _work.Write(".keybump/config.json", """{ "packages": [] }""");
        Release("0.2.0");
        using var clone = Clone();

        var empty = await KeyBumpAsync(clone, ["publish", "--source", Feed, "--pack", "true"]);
        Assert.Equal(2, empty.ExitCode);
        Assert.Contains("ships no package", empty.Output, StringComparison.Ordinal);

        foreach (var source in new[] { "feed", "nuget.org", Path.Combine(clone.Root, "inside") })
        {
            var result = await KeyBumpAsync(clone, ["publish", "--source", source, "--pack", Pack]);
            Assert.Equal(2, result.ExitCode);
            Assert.Contains("isn't a feed's URL or a folder outside the repository", result.Output, StringComparison.Ordinal);
        }

        Assert.Empty(Logged);
    }

    [Fact]
    public async Task What_ships_is_settled_before_the_pack_can_change_it()
    {
        _work.Write(".keybump/config.json", """{ "sections": ["Docs"] }""")
            .Write("Directory.Build.props", "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework><IsPackable>true</IsPackable></PropertyGroup></Project>")
            .Write("src/Acme/Acme.csproj", """<Project Sdk="Microsoft.NET.Sdk" />""")
            .Write("src/Acme.Http/Acme.Http.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><PackageId>Acme.Http.$(Version)</PackageId></PropertyGroup></Project>""")
            .Write("Acme.slnx", """<Solution><Project Path="src/Acme/Acme.csproj" /><Project Path="src/Acme.Http/Acme.Http.csproj" /></Solution>""");
        Release("0.2.0");
        using var clone = Clone();

        // The pack drops a project from the solution and packs only what's left: what ships was read before it ran.
        var shrinking = await KeyBumpAsync(clone, ["publish", "--source", Feed, "--pack", $"printf '<Solution><Project Path=\"src/Acme/Acme.csproj\" /></Solution>' > Acme.slnx\n{Pack}"]);
        Assert.Equal(2, shrinking.ExitCode);
        Assert.Contains("Acme.Http.0.2.0 wasn't packed", shrinking.Output, StringComparison.Ordinal);

        // The release's version is the one discovery reads, so a PackageId naming it is expected as packed.
        var both = await KeyBumpAsync(clone, ["publish", "--source", Feed, "--pack", Pack], ("PACK_IDS", "Acme Acme.Http.0.2.0"));
        Assert.True(both.ExitCode == 0, both.Output);
    }

    [Fact]
    public async Task Origins_tags_decide_what_is_published()
    {
        Release("0.2.0");
        using var clone = Clone();
        clone.Git("tag", "v0.2.0");

        var plan = await KeyBumpAsync(clone, ["plan", "--base", "main"]);

        Assert.StartsWith("pending=false\nreleases=[{\"version\":\"0.2.0\"", plan.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Plan_without_a_base_reads_head_even_in_github_actions()
    {
        using var lone = new TempRepo();
        lone.Write("CHANGELOG.md", "# Changelog\n\n## 1.0.0 (2026-01-01)\n\nFirst.\n").Commit();

        var plan = await KeyBumpAsync(lone, ["plan"]);

        Assert.True(plan.ExitCode == 0, plan.Output);
        Assert.StartsWith("pending=false\nreleases=[{\"version\":\"1.0.0\"", plan.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Plan_counts_only_change_files_and_answers_an_empty_repository()
    {
        _work.Write(".keybump/folder.md/readme.txt", "a directory, not a change").Commit("folder");
        Assert.StartsWith("pending=false\n", (await KeyBumpAsync(_work, ["plan"], ("GITHUB_ACTIONS", ""))).Output, StringComparison.Ordinal);

        using var empty = new TempRepo();
        var unborn = await KeyBumpAsync(empty, ["plan"], ("GITHUB_ACTIONS", ""));
        Assert.Equal((0, "pending=false\nreleases=[]\n"), (unborn.ExitCode, unborn.Output));
    }

    [Fact]
    public async Task Another_worktree_stays_registered_even_once_it_has_moved()
    {
        // Moved away, the worktree is still registered: a prune would forget it, KeyBump's cleanup doesn't.
        var other = Path.Combine(_root, "other-tree");
        _work.Git("worktree", "add", "-q", "--detach", other, "HEAD");
        Directory.Move(other, other + "-moved");
        Change("a", "minor");

        await KeyBumpAsync(_work, ["release-pr", "--base", "main"]);

        Assert.Contains(other, _work.Git("worktree", "list"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ownership_is_a_parsed_trailer_for_this_base_or_a_pr_into_it()
    {
        // A commit that only quotes the marker, and a release for another base, aren't main's release branch.
        foreach (var message in new[]
        {
            "Notes\n\nKeyBump-Release: 0.2.0\nKeyBump-Base: main\n\nQuoted above, in a paragraph git doesn't read as trailers.",
            "Release 0.2.0\n\nKeyBump-Release: 0.2.0\nKeyBump-Base: stable",
        })
        {
            _work.Git("checkout", "-q", "-B", "side", "main");
            _work.Write("side.txt", message).Commit(message);
            _work.Git("push", "-q", "-f", "origin", "side:refs/heads/keybump/release");
            var result = await KeyBumpAsync(_work, ["release-pr", "--base", "main"]);
            Assert.Equal(2, result.ExitCode);
            Assert.Contains("isn't main's release branch", result.Output, StringComparison.Ordinal);
        }

        var elsewhere = await KeyBumpAsync(_work, ["release-pr", "--base", "main"], ("GH_OPEN", "9 stable"));
        Assert.Contains("#9 is open from keybump/release into stable", elsewhere.Output, StringComparison.Ordinal);
        Assert.NotNull(RemoteSha("keybump/release"));
    }

    [Fact]
    public async Task A_release_merged_from_the_branch_doesnt_stall_the_next()
    {
        Change("a", "minor");
        await KeyBumpAsync(_work, ["release-pr", "--base", "main"]);
        Summarize("Written by a person.");
        var merged = RemoteSha("keybump/release")!;

        // Merged, its pull request closed and the branch kept: the next change drafts over it.
        Change("b", "patch");
        var result = await KeyBumpAsync(_work, ["release-pr", "--base", "main"], ("GH_MERGED", merged));

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Contains("- b", Remote("keybump/release:CHANGELOG.md"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Legacy_symbols_are_refused_with_what_to_do()
    {
        Release("0.2.0");
        using var clone = Clone();

        var result = await KeyBumpAsync(clone, ["publish", "--source", Feed, "--pack", $"{Pack}\ncp \"$OUT/Acme.0.2.0.nupkg\" \"$OUT/Acme.0.2.0.symbols.nupkg\""]);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("legacy symbols package", result.Output, StringComparison.Ordinal);
        Assert.Empty(Pushed);
    }

    [Theory]
    [InlineData("build/Acme.slnx", "build/Acme.slnx")]
    [InlineData("-Acme.slnx", "./-Acme.slnx")]
    [InlineData("build/My \"Product\" Suite.sln", "build/My \"Product\" Suite.sln")]
    public async Task The_pack_is_told_the_solution_its_own_release_has(string configured, string told)
    {
        _work.Write(".keybump/config.json", $$"""{ "packages": ["Acme"], "solution": {{System.Text.Json.JsonSerializer.Serialize(configured)}} }""").Write(configured, "<Solution />");
        Release("0.2.0");
        using var clone = Clone();

        var result = await KeyBumpAsync(clone, ["publish", "--source", Feed, "--pack", $"echo \"solution=$SOLUTION\" >> \"$PACK_LOG\"\n{Pack}"]);

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Equal($"solution={told}", Packed[0]);
    }

    [Fact]
    public async Task A_named_solution_that_isnt_there_stops_even_beside_a_package_list()
    {
        _work.Write(".keybump/config.json", """{ "packages": ["Acme"], "solution": "missing.slnx" }""");
        Release("0.2.0");
        using var clone = Clone();

        var result = await KeyBumpAsync(clone, ["publish", "--source", Feed, "--pack", Pack]);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("solution \"missing.slnx\" doesn't exist", result.Output, StringComparison.Ordinal);
        Assert.Empty(Pushed);
    }

    [Fact]
    public async Task An_open_pr_vouches_only_for_the_tip_it_describes()
    {
        Change("a", "minor");
        await KeyBumpAsync(_work, ["release-pr", "--base", "main"]);
        var read = RemoteSha("keybump/release")!;
        Summarize("Not KeyBump's commit.");
        var now = RemoteSha("keybump/release");

        // The pull request still describes the bot's commit; the branch has a person's on it.
        var result = await KeyBumpAsync(_work, ["release-pr", "--base", "main"], ("GH_OPEN", $"7 main {read}"));

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("kept moving", result.Output, StringComparison.Ordinal);
        Assert.Equal(now, RemoteSha("keybump/release"));
    }

    [Fact]
    public async Task A_prerelease_that_ends_in_symbols_is_still_a_package()
    {
        Release("0.2.0-beta.symbols");
        using var clone = Clone();

        var result = await KeyBumpAsync(clone, ["publish", "--source", Feed, "--pack", Pack]);

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Equal(["Acme.0.2.0-beta.symbols.nupkg"], Pushed);
    }

    [Fact]
    public async Task A_feed_path_with_dot_segments_is_refused()
    {
        Release("0.2.0");
        using var clone = Clone();

        var result = await KeyBumpAsync(clone, ["publish", "--source", Path.Combine(_root, "elsewhere", "..", "feed"), "--pack", Pack]);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("isn't a feed's URL or a folder outside the repository", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_local_tag_at_odds_with_origins_doesnt_stop_a_plan()
    {
        Release("0.2.0");
        using var clone = Clone();
        clone.Git("tag", "-f", "v0.1.0", "HEAD");

        var plan = await KeyBumpAsync(clone, ["plan", "--base", "main"]);

        Assert.True(plan.ExitCode == 0, plan.Output);
        Assert.Contains("\"version\":\"0.2.0\"", plan.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_gitlink_is_a_submodule_with_or_without_its_file()
    {
        // Committed as a gitlink alone, as a submodule added without its .gitmodules would be.
        Release("0.2.0");
        _work.Git("update-index", "--add", "--cacheinfo", $"160000,{_work.Git("rev-parse", "HEAD").Trim()},vendored");
        _work.Git("commit", "-q", "--amend", "--no-edit");
        _work.Git("push", "-q", "-f", "origin", "main");
        using var clone = Clone();

        var result = await KeyBumpAsync(clone, ["publish", "--source", Feed, "--pack", Pack]);

        Assert.Contains("has submodules", result.Output, StringComparison.Ordinal);
        Assert.Empty(Pushed);
    }

    [Fact]
    public async Task A_checkout_that_fails_leaves_no_worktree_behind()
    {
        Change("a", "minor");
        Script(Path.Combine(_work.Root, ".git", "hooks"), "post-checkout", "unset GIT_DIR GIT_WORK_TREE GIT_INDEX_FILE\n[ \"$(git rev-parse --show-toplevel)\" != '" + _work.Root + "' ] && exit 1\nexit 0");

        var result = await KeyBumpAsync(_work, ["release-pr", "--base", "main"]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Single(_work.Git("worktree", "list", "--porcelain").Split('\n'), l => l.StartsWith("worktree ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_feed_in_a_repository_nested_in_this_one_is_still_inside_it()
    {
        Release("0.2.0");
        using var clone = Clone();
        clone.Git("init", "-q", Path.Combine(clone.Root, "nested"));

        var result = await KeyBumpAsync(clone, ["publish", "--source", Path.Combine(clone.Root, "nested", "feed"), "--pack", Pack]);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("isn't a feed's URL or a folder outside the repository", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stale_open_pr_never_decides_between_updating_and_opening()
    {
        Change("a", "minor");
        await KeyBumpAsync(_work, ["release-pr", "--base", "main"]);
        var read = RemoteSha("keybump/release");
        Change("b", "patch");
        File.Delete(Log);

        // The branch's tip is KeyBump's own release commit; the open pull request describes some other commit.
        var result = await KeyBumpAsync(_work, ["release-pr", "--base", "main"], ("GH_OPEN", $"7 main {new string('0', 40)}"));

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("kept moving", result.Output, StringComparison.Ordinal);
        Assert.Equal(read, RemoteSha("keybump/release"));
        Assert.DoesNotContain(Logged, l => l.StartsWith("gh POST", StringComparison.Ordinal) || l.StartsWith("gh PATCH", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Credentials_reach_neither_the_projects_evaluation_nor_the_pack()
    {
        // A project that would name its package after them, were they in its environment.
        _work.Write(".keybump/config.json", "{}")
            .Write("Acme.slnx", """<Solution><Project Path="src/Acme/Acme.csproj" /></Solution>""")
            .Write("src/Acme/Acme.csproj", """
                <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework>
                <PackageId>Acme$(GH_TOKEN)$(NUGET_API_KEY)$(ACTIONS_ID_TOKEN_REQUEST_TOKEN)</PackageId></PropertyGroup></Project>
                """);
        Release("0.2.0");
        using var clone = Clone();

        var result = await KeyBumpAsync(clone, ["publish", "--source", Feed, "--pack", $"{{ env | grep -c sentinel || true; }} >> \"$PACK_LOG\"\n{Pack}"],
            ("GH_TOKEN", "sentinel-gh"), ("NUGET_API_KEY", "sentinel-key"), ("ACTIONS_ID_TOKEN_REQUEST_TOKEN", "sentinel-oidc"));

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Equal("0", Packed[0]);
        Assert.Equal(["Acme.0.2.0.nupkg"], Pushed);
    }

    [Fact]
    public async Task Each_release_is_packed_with_its_own_test_runner()
    {
        _work.Write("global.json", """{ "test": { "runner": "VSTest" } }""");
        Release("0.2.0");
        _work.Write("global.json", """{ "test": { "runner": "microsoft.testing.platform" } }""");
        Release("0.3.0");
        using var clone = Clone();

        var result = await KeyBumpAsync(clone, ["publish", "--source", Feed, "--pack", $"echo \"runner=$TEST_RUNNER\" >> \"$PACK_LOG\"\n{Pack}"]);

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Equal(["runner=VSTest", "runner=Microsoft.Testing.Platform"], Packed.Where(l => l.StartsWith("runner=", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task The_default_pack_builds_the_configuration_as_named()
    {
        // A comma would split an unencoded -p: value in two; the solution declares the configuration, as any must.
        const string configuration = "Release,CI";
        _work.Write(".keybump/config.json", "{}")
            .Write("Acme.slnx", """<Solution><Configurations><BuildType Name="Release,CI" /></Configurations><Project Path="src/Acme/Acme.csproj" /></Solution>""")
            .Write("src/Acme/Acme.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        Release("0.2.0");
        using var clone = Clone();

        var result = await KeyBumpAsync(clone, ["publish", "--source", Feed, "--configuration", configuration]);

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Equal(["Acme.0.2.0.nupkg"], Pushed);
    }

    [Fact]
    public async Task A_linked_root_solution_stops_publish_even_beside_a_package_list()
    {
        var outside = Path.Combine(_root, "outside.slnx");
        File.WriteAllText(outside, "<Solution />");
        File.CreateSymbolicLink(Path.Combine(_work.Root, "Acme.slnx"), outside);
        Release("0.2.0");
        using var clone = Clone();

        var result = await KeyBumpAsync(clone, ["publish", "--source", Feed, "--pack", Pack]);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("through a symbolic link (Acme.slnx)", result.Output, StringComparison.Ordinal);
        Assert.Empty(Pushed);
    }

    [Theory]
    [InlineData("mv \"$OUT/Acme.0.2.0.nupkg\" \"$OUT/Acme.nupkg\"", 0)]
    [InlineData("mv \"$OUT/Acme.0.2.0.nupkg\" \"$OUT/.Acme.0.2.0.nupkg\"", 0)]
    [InlineData("mv \"$OUT/Acme.0.2.0.nupkg\" \"$OUT/Acme.0.2.0.NUPKG\"", 0)]
    [InlineData("mv \"$OUT/Acme.0.2.0.nupkg\" \"$OUT/Acme.symbols.nupkg\"", 2)]
    [InlineData("cp \"$OUT/Acme.0.2.0.nupkg\" \"$OUT/Acme.0.2.0.Symbols.NUPKG\"", 2)]
    public async Task Packages_are_told_apart_by_their_own_identity(string after, int exitCode)
    {
        Release("0.2.0");
        using var clone = Clone();

        var result = await KeyBumpAsync(clone, ["publish", "--source", Feed, "--pack", $"{Pack}\n{after}"]);

        Assert.True(result.ExitCode == exitCode, result.Output);
        if (exitCode == 2)
        {
            Assert.Contains("legacy symbols package", result.Output, StringComparison.Ordinal);
            Assert.Empty(Pushed);
        }
    }

    [Fact]
    public async Task A_repository_whose_folder_ends_in_a_space_is_read_where_it_is()
    {
        Release("0.2.0");
        var folder = Path.Combine(_root, "acme ");
        Run(_root, "git", "clone", "-q", _origin, folder);

        var plan = await KeyBumpAsync(folder, ["plan", "--base", "main"]);

        Assert.True(plan.ExitCode == 0, plan.Output);
        Assert.Contains("\"version\":\"0.2.0\"", plan.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Neither_command_touches_the_callers_checkout_or_takes_what_it_ignores()
    {
        Change("a", "minor");
        _work.Write(".gitignore", ".keybump/cache.md\n").Commit("ignore");
        _work.Git("push", "-q", "origin", "main");
        Release("0.2.0");
        _work.Write("CHANGELOG.md", "an edit in progress\n").Write("notes.txt", "untracked").Write(".keybump/cache.md", "## Acme\n- ignored, never released\n");

        Assert.True((await KeyBumpAsync(_work, ["release-pr", "--base", "main"])).ExitCode == 0);
        var published = await KeyBumpAsync(_work, ["publish", "--source", Feed, "--pack", Pack]);

        Assert.True(published.ExitCode == 0, published.Output);
        Assert.Equal(["Acme.0.2.0.nupkg"], Pushed);
        Assert.Equal("an edit in progress\n", _work.Read("CHANGELOG.md"));
        Assert.Equal("untracked", _work.Read("notes.txt"));
        Assert.True(_work.Exists(".keybump/cache.md"));
        Assert.DoesNotContain("ignored, never released", Remote("keybump/release:CHANGELOG.md"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Outside_github_actions_neither_command_runs()
    {
        foreach (var command in new[] { "release-pr", "publish" })
        {
            var result = await KeyBumpAsync(_work, [command, "--base", "main"], ("GITHUB_ACTIONS", ""));
            Assert.Equal(2, result.ExitCode);
            Assert.Contains("run in GitHub Actions", result.Output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_run_for_an_old_event_decides_from_the_base_tip()
    {
        // 1.0.0 predates KeyBump and was never tagged; 1.1.0 is published. Only the tip knows 1.1.0 is the boundary.
        _work.Write("CHANGELOG.md", "# Changelog\n\n## 1.0.0 (2026-01-01)\n\nOld.\n").Commit("1.0.0");
        _work.Git("push", "-q", "origin", "main");
        using var stale = Clone();
        _work.Write("CHANGELOG.md", "# Changelog\n\n## 1.1.0 (2026-01-02)\n\nNew.\n\n## 1.0.0 (2026-01-01)\n\nOld.\n").Commit("1.1.0");
        _work.Git("tag", "v1.1.0");
        _work.Git("push", "-q", "origin", "main", "v1.1.0");

        var plan = await KeyBumpAsync(stale, ["plan", "--base", "main"]);
        var published = await KeyBumpAsync(stale, ["publish", "--source", Feed, "--pack", Pack]);

        Assert.Equal("pending=false\nreleases=[]\n", plan.Output);
        Assert.Contains("every release is published", published.Output, StringComparison.Ordinal);
        Assert.Empty(Pushed);
    }

    [Fact]
    public async Task What_ships_is_what_the_pack_configuration_makes_packable()
    {
        _work.Write(".keybump/config.json", """{ "sections": ["Docs"] }""")
            .Write("Directory.Build.props", "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework><IsPackable>false</IsPackable></PropertyGroup></Project>")
            .Write("src/Acme/Acme.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><IsPackable>true</IsPackable></PropertyGroup></Project>""")
            .Write("src/Acme.Release/Acme.Release.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><IsPackable Condition="'$(Configuration)' == 'Release'">true</IsPackable></PropertyGroup></Project>""")
            .Write("Acme.slnx", """<Solution><Project Path="src/Acme/Acme.csproj" /><Project Path="src/Acme.Release/Acme.Release.csproj" /></Solution>""");
        Release("0.2.0");
        using var clone = Clone();

        var result = await KeyBumpAsync(clone, ["publish", "--source", Feed, "--pack", Pack]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("Acme.Release wasn't packed", result.Output, StringComparison.Ordinal);
        Assert.Empty(Pushed);
    }

    [Fact]
    public async Task Symbols_are_pushed_on_their_own_beside_their_package()
    {
        Release("0.2.0");
        using var clone = Clone();
        var pack = $"{Pack}\ncd \"$OUT\" && printf '<package><metadata><id>Acme</id><version>0.2.0</version><authors>A</authors><description>A.</description></metadata></package>' > s.nuspec && zip -q Acme.0.2.0.snupkg s.nuspec";

        var result = await KeyBumpAsync(clone, ["publish", "--source", Feed, "--pack", pack]);

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Equal(["keybump: pushing Acme.0.2.0.nupkg", "keybump: pushing Acme.0.2.0.snupkg"],
            result.Output.Split('\n').Where(l => l.StartsWith("keybump: pushing ", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_lease_lost_after_git_read_the_remote_is_still_a_moved_branch()
    {
        Change("a", "minor");
        await KeyBumpAsync(_work, ["release-pr", "--base", "main"]);
        Change("b", "patch");

        // The branch moves inside the push, after git read the remote: git says "cannot lock ref", not "stale info".
        Script(Path.Combine(_work.Root, ".git", "hooks"), "pre-push", $"""
            unset GIT_DIR GIT_WORK_TREE GIT_INDEX_FILE GIT_PREFIX
            [ -f '{_root}/raced' ] && exit 0
            touch '{_root}/raced'
            cd '{_root}' && rm -rf racer && git clone -q '{_origin}' racer && cd racer
            git -c user.email=t@e -c user.name=T checkout -q keybump/release
            sed -i.bak 's/^TODO(keybump): what this release is\.$/Written meanwhile./' CHANGELOG.md && rm CHANGELOG.md.bak
            git -c user.email=t@e -c user.name=T commit -q -am summary && git push -q origin keybump/release
            """);

        var result = await KeyBumpAsync(_work, ["release-pr", "--base", "main"], ("GH_OPEN", "7 main"));

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Contains("moved while it was rebuilt; again (1 of 3)", result.Output, StringComparison.Ordinal);
        Assert.Contains("\n\nWritten meanwhile.\n", Remote("keybump/release:CHANGELOG.md"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("main", "not 'main'")]
    [InlineData("v0.4.0-01", "not 'v0.4.0-01'")]
    [InlineData("v1.2.3/maintenance", "not 'v1.2.3/maintenance'")]
    public async Task The_installer_installs_only_what_a_release_tag_names(string actionRef, string message)
    {
        var result = await BashAsync(_work, "install.sh", ("ACTION_REF", actionRef));

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains(message, result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_installer_runs_a_build_from_outside_the_checkout()
    {
        var build = Path.Combine(_work.Root, "bin-build");
        CopyDirectory(AppContext.BaseDirectory, build);

        var result = await BashAsync(_work, "install.sh", ("KEYBUMP_DLL", Path.Combine(build, "keybump.dll")));
        Assert.True(result.ExitCode == 0, result.Output);

        // The checkout's copy goes (a publish cleans the tree); the installed keybump still runs.
        Directory.Delete(build, recursive: true);
        Assert.Equal("0.1.0\n", Run(_work.Root, Path.Combine(_root, "temp/keybump-bin/keybump"), "latest").Output);
        Assert.Equal(Path.Combine(_root, "temp/keybump-bin") + "\n", File.ReadAllText(Path.Combine(_root, "github_path")));
    }

    private void Change(string name, string bump)
    {
        _work.Git("checkout", "-q", "main");
        _work.Git("pull", "-q", "--ff-only", "origin", "main");
        _work.Write($".keybump/{name}.md", $"---\nbump: {bump}\n---\n## Acme\n- {name}\n").Commit(name);
        _work.Git("push", "-q", "origin", "main");
    }

    private string Release(string version)
    {
        var changelog = _work.Read("CHANGELOG.md").Replace("# Changelog\n\n", $"# Changelog\n\n## {version} (2026-01-02)\n\nV{version}.\n\n", StringComparison.Ordinal);
        _work.Write("CHANGELOG.md", changelog).Commit(version);
        _work.Git("push", "-q", "origin", "main");
        return _work.Git("rev-parse", "HEAD").Trim();
    }

    private void Summarize(string summary)
    {
        using var person = Clone();
        person.Git("checkout", "-q", "keybump/release");
        person.Write("CHANGELOG.md", person.Read("CHANGELOG.md").Replace(global::KeyBump.Changelog.Draft, summary, StringComparison.Ordinal)).Commit("summary");
        person.Git("push", "-q", "origin", "keybump/release");
    }

    private TempRepo Clone(int? depth = null)
    {
        var clone = new TempRepo();
        clone.Git("remote", "add", "origin", $"file://{_origin}");
        clone.Git(depth is { } d ? ["fetch", "-q", "--tags", "--depth", d.ToString(System.Globalization.CultureInfo.InvariantCulture), "origin"] : ["fetch", "-q", "--tags", "origin"]);
        if (RemoteSha("main") is not null)
        {
            clone.Git("checkout", "-q", "-B", "main", "origin/main");
        }

        return clone;
    }

    private string Remote(string spec) => Run(_origin, "git", "show", spec).Output;

    private string? RemoteSha(string branch)
    {
        var result = Run(_origin, "git", "rev-parse", "-q", "--verify", $"refs/heads/{branch}");
        return result.ExitCode == 0 ? result.Output.Trim() : null;
    }

    private Task<(int ExitCode, string Output)> KeyBumpAsync(TempRepo repo, string[] args, params (string Name, string Value)[] env) =>
        ProcessAsync(repo.Root, "bash", [Path.Combine(_bin, "keybump"), .. args], env);

    private Task<(int ExitCode, string Output)> KeyBumpAsync(string folder, string[] args, params (string Name, string Value)[] env) =>
        ProcessAsync(folder, "bash", [Path.Combine(_bin, "keybump"), .. args], env);

    private Task<(int ExitCode, string Output)> BashAsync(TempRepo repo, string script, params (string, string)[] env) =>
        ProcessAsync(repo.Root, "bash", [Path.Combine(Scripts, script)], env);

    private async Task<(int ExitCode, string Output)> ProcessAsync(string folder, string file, string[] args, (string Name, string Value)[] env)
    {
        var start = new ProcessStartInfo(file, args) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["PATH"] = $"{_bin}{Path.PathSeparator}{Environment.GetEnvironmentVariable("PATH")}";
        start.Environment["STUB_LOG"] = Log;
        start.Environment["PACK_LOG"] = Path.Combine(_root, "pack.log");
        start.Environment["RUNNER_TEMP"] = Directory.CreateDirectory(Path.Combine(_root, "temp")).FullName;
        start.Environment["GITHUB_PATH"] = Path.Combine(_root, "github_path");
        start.Environment["GITHUB_REPOSITORY"] = "acme/acme";
        start.Environment["NUGET_API_KEY"] = "key";
        start.Environment["GITHUB_ACTIONS"] = "true";
        start.Environment["GITHUB_REF_NAME"] = "main";
        foreach (var (name, value) in env)
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await output + await error);
    }

    private static void Script(string bin, string name, string body)
    {
        Directory.CreateDirectory(bin);
        var path = Path.Combine(bin, name);
        File.WriteAllText(path, $"#!/usr/bin/env bash\nset -e\n{body}\n".ReplaceLineEndings("\n"));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static void CopyDirectory(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    /// <summary>The dotnet the stubs fall through to, found before they shadow it.</summary>
    private static string RealDotnet() =>
        Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host
        : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Select(d => Path.Combine(d, "dotnet")).First(File.Exists);

    private static (int ExitCode, string Output) Run(string directory, string file, params string[] args)
    {
        var start = new ProcessStartInfo(file, args) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
}
