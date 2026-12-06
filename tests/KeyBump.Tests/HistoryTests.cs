namespace KeyBump.Tests;

public sealed class HistoryTests : IDisposable
{
    private const string Head = "# Changelog\n\n";
    private readonly TempRepo _repo = new();

    public HistoryTests() => _repo.Write(".keybump/config.json", """{ "packages": ["Acme"] }""")
        .Write("CHANGELOG.md", Head + Entry("0.1.0", "First.")).Commit("0.1.0");

    public void Dispose() => _repo.Dispose();

    private static string Entry(string version, string summary) => $"## {version} (2026-01-01)\n\n{summary}\n\n";

    private string Changelog(params (string Version, string Summary)[] entries) =>
        Head + string.Concat(entries.Select(e => Entry(e.Version, e.Summary)));

    private string Sha(string rev = "HEAD") => _repo.Git("rev-parse", rev).Trim();

    private async Task<string> UnpublishedAsync()
    {
        var result = await _repo.RunAsync("unpublished");
        Assert.True(result.ExitCode == 0, result.Error);
        return result.Output.ReplaceLineEndings("\n");
    }

    [Fact]
    public async Task Before_any_tag_only_the_newest_release_is_unpublished()
    {
        _repo.Write("CHANGELOG.md", Changelog(("0.2.0", "Second."), ("0.1.0", "First."))).Commit("0.2.0");
        Assert.Equal($"0.2.0 {Sha()}\n", await UnpublishedAsync());
    }

    [Fact]
    public async Task Every_release_after_the_newest_tag_oldest_first_each_from_its_own_commit()
    {
        _repo.Git("tag", "v0.1.0");
        _repo.Write("CHANGELOG.md", Changelog(("0.2.0", "Second."), ("0.1.0", "First."))).Commit("0.2.0");
        var second = Sha();
        _repo.Write("src/a.cs", "later").Commit("a feature");
        _repo.Write("CHANGELOG.md", Changelog(("0.3.0", "Third."), ("0.2.0", "Second, reworded."), ("0.1.0", "First."))).Commit("0.3.0");
        var third = Sha();
        _repo.Write("src/b.cs", "later still").Commit("another feature");

        Assert.Equal($"0.2.0 {second}\n0.3.0 {third}\n", await UnpublishedAsync());
        Assert.Equal($"[{{\"version\":\"0.2.0\",\"commit\":\"{second}\"}},{{\"version\":\"0.3.0\",\"commit\":\"{third}\"}}]\n",
            (await _repo.RunAsync("unpublished", "--json")).Output.ReplaceLineEndings("\n"));
        Assert.Equal($"{third}\n", (await _repo.RunAsync("latest", "--commit")).Output.ReplaceLineEndings("\n"));

        _repo.Git("tag", "v0.3.0");
        Assert.Equal("", await UnpublishedAsync());
    }

    [Fact]
    public async Task A_merge_commit_releases_where_main_got_it_whole()
    {
        _repo.Git("tag", "v0.1.0");
        _repo.Git("checkout", "-q", "-b", "release");
        _repo.Write("CHANGELOG.md", Changelog(("0.2.0", global::KeyBump.Changelog.Draft), ("0.1.0", "First."))).Commit("draft");
        _repo.Write("CHANGELOG.md", Changelog(("0.2.0", "Second."), ("0.1.0", "First."))).Commit("summary");
        _repo.Git("checkout", "-q", "main");
        _repo.Write("src/a.cs", "meanwhile").Commit("meanwhile");
        _repo.Git("merge", "-q", "--no-ff", "release", "-m", "Merge release");

        Assert.Equal($"0.2.0 {Sha()}\n", await UnpublishedAsync());
    }

    [Fact]
    public async Task A_rebase_merge_releases_at_the_summary_not_the_draft()
    {
        _repo.Git("tag", "v0.1.0");
        _repo.Write("CHANGELOG.md", Changelog(("0.2.0", global::KeyBump.Changelog.Draft), ("0.1.0", "First."))).Commit("draft");
        _repo.Write("CHANGELOG.md", Changelog(("0.2.0", "Second."), ("0.1.0", "First."))).Commit("summary");
        var summary = Sha();
        _repo.Write("src/a.cs", "after").Commit("after");

        Assert.Equal($"0.2.0 {summary}\n", await UnpublishedAsync());
    }

    [Fact]
    public async Task A_heading_counts_from_when_it_stops_being_an_example()
    {
        _repo.Git("tag", "v0.1.0");
        _repo.Write("CHANGELOG.md", Head + "```md\n## 0.2.0 (2026-01-01)\n```\n\n" + Entry("0.1.0", "First.")).Commit("example");
        _repo.Write("CHANGELOG.md", Changelog(("0.2.0", "Second."), ("0.1.0", "First."))).Commit("real");

        Assert.Equal($"0.2.0 {Sha()}\n", await UnpublishedAsync());
    }

    [Fact]
    public async Task A_reverted_release_counts_from_when_it_came_back_and_not_at_all_while_gone()
    {
        _repo.Git("tag", "v0.1.0");
        _repo.Write("CHANGELOG.md", Changelog(("0.2.0", "Second."), ("0.1.0", "First."))).Commit("0.2.0");
        _repo.Write("CHANGELOG.md", Changelog(("0.1.0", "First."))).Commit("revert");
        Assert.Equal("", await UnpublishedAsync());

        _repo.Write("CHANGELOG.md", Changelog(("0.2.0", "Second, redone."), ("0.1.0", "First."))).Commit("again");
        Assert.Equal($"0.2.0 {Sha()}\n", await UnpublishedAsync());
    }

    [Fact]
    public async Task Two_releases_first_seen_together_are_refused()
    {
        _repo.Git("tag", "v0.1.0");
        _repo.Write("CHANGELOG.md", Changelog(("0.3.0", "Third."), ("0.2.0", "Second."), ("0.1.0", "First."))).Commit("squash of two");

        var result = await _repo.RunAsync("unpublished");

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("together with", result.Error, StringComparison.Ordinal);
        Assert.Contains("git tag v0.2.0", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_merged_draft_fails_rather_than_publishing_nothing()
    {
        _repo.Git("tag", "v0.1.0");
        _repo.Write("CHANGELOG.md", Changelog(("0.2.0", global::KeyBump.Changelog.Draft), ("0.1.0", "First."))).Commit("draft merged");

        var result = await _repo.RunAsync("unpublished");

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("merged as a draft", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_archived_release_keeps_its_place()
    {
        _repo.Git("tag", "v0.1.0");
        _repo.Write(".keybump/config.json", """{ "packages": ["Acme"], "archive": { "keep": 1, "directory": "docs/changelog" } }""")
            .Write(".keybump/a.md", "---\nbump: minor\n---\n## Acme\n- a\n").Commit("change");
        await _repo.RunAsync("release", "--summary", "Second.");
        _repo.Commit("0.2.0");
        var second = Sha();
        _repo.Write(".keybump/b.md", "---\nbump: minor\n---\n## Acme\n- b\n");
        await _repo.RunAsync("release", "--summary", "Third.");
        _repo.Commit("0.3.0");

        Assert.False(_repo.Read("CHANGELOG.md").Contains("## 0.2.0", StringComparison.Ordinal));
        Assert.Equal($"0.2.0 {second}\n0.3.0 {Sha()}\n", await UnpublishedAsync());
    }

    [Fact]
    public async Task A_renamed_changelog_keeps_each_release_at_its_own_commit()
    {
        _repo.Git("tag", "v0.1.0");
        _repo.Write("CHANGELOG.md", Changelog(("0.2.0", "Second."), ("0.1.0", "First."))).Commit("0.2.0");
        var second = Sha();
        _repo.Write("src/a.cs", "later").Commit("later");
        _repo.Write(".keybump/config.json", """{ "packages": ["Acme"], "changelog": "docs/CHANGELOG.md" }""");
        Directory.CreateDirectory(_repo.Path("docs"));
        _repo.Git("mv", "CHANGELOG.md", "docs/CHANGELOG.md");
        _repo.Commit("move it");

        Assert.Equal($"0.2.0 {second}\n", await UnpublishedAsync());
    }

    [Fact]
    public async Task A_deleted_archive_file_no_longer_holds_its_release()
    {
        _repo.Git("tag", "v0.1.0");
        _repo.Write(".keybump/config.json", """{ "packages": ["Acme"], "archive": { "keep": 1, "directory": "docs/changelog" } }""")
            .Write(".keybump/a.md", "---\nbump: minor\n---\n## Acme\n- a\n").Commit("change");
        await _repo.RunAsync("release", "--summary", "Second.");
        _repo.Commit("0.2.0");
        _repo.Write(".keybump/b.md", "---\nbump: minor\n---\n## Acme\n- b\n");
        await _repo.RunAsync("release", "--summary", "Third.");
        _repo.Commit("0.3.0");
        var third = Sha();
        File.Delete(_repo.Path("docs/changelog/0.2.0.md"));
        _repo.Commit("drop it");

        Assert.Equal($"0.3.0 {third}\n", await UnpublishedAsync());
    }

    [Fact]
    public async Task An_archived_release_never_seen_in_the_changelog_is_refused()
    {
        _repo.Git("tag", "v0.1.0");
        _repo.Write(".keybump/config.json", """{ "packages": ["Acme"], "archive": { "keep": 1, "directory": "docs/changelog" } }""")
            .Write("docs/changelog/0.2.0.md", Entry("0.2.0", "Second."))
            .Write("docs/changelog/0.1.0.md", Entry("0.1.0", "First."))
            .Write("CHANGELOG.md", Changelog(("0.3.0", "Third."))).Commit("squash of two, archived");

        var result = await _repo.RunAsync("unpublished");

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("0.2.0 is archived but was never in CHANGELOG.md", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_deleted_changelog_ends_its_releases_and_a_restored_one_cant_be_placed()
    {
        _repo.Git("tag", "v0.1.0");
        _repo.Write("CHANGELOG.md", Changelog(("0.2.0", "Second."), ("0.1.0", "First."))).Commit("0.2.0");
        File.Delete(_repo.Path("CHANGELOG.md"));
        _repo.Commit("delete it");
        Assert.Equal("", await UnpublishedAsync());

        // Restored whole, every release starts again in one commit: which code was 0.2.0's can't be told.
        _repo.Write("CHANGELOG.md", Changelog(("0.2.0", "Second."), ("0.1.0", "First."))).Commit("restore it");
        var result = await _repo.RunAsync("unpublished");
        Assert.Equal(2, result.ExitCode);
        Assert.Contains("0.2.0 first appeared", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_tagged_release_removed_since_still_marks_where_publishing_left_off()
    {
        _repo.Git("tag", "v0.1.0");
        _repo.Write("CHANGELOG.md", Changelog(("0.2.0", "Second."), ("0.1.0", "First."))).Commit("0.2.0");
        var second = Sha();
        _repo.Write("CHANGELOG.md", Changelog(("0.3.0", "Third."), ("0.2.0", "Second."), ("0.1.0", "First."))).Commit("0.3.0");
        var third = Sha();
        _repo.Write("CHANGELOG.md", Changelog(("0.3.0", "Third."), ("0.2.0", "Second."))).Commit("drop 0.1.0");

        Assert.Equal($"0.2.0 {second}\n0.3.0 {third}\n", await UnpublishedAsync());
    }

    [Fact]
    public async Task Reverting_a_release_that_archived_another_brings_that_one_back()
    {
        _repo.Git("tag", "v0.1.0");
        _repo.Write(".keybump/config.json", """{ "packages": ["Acme"], "archive": { "keep": 1, "directory": "docs/changelog" } }""")
            .Write("CHANGELOG.md", Changelog(("0.2.0", "Second."))).Commit("0.2.0");
        var second = Sha();
        _repo.Write(".keybump/a.md", "---\nbump: minor\n---\n## Acme\n- a\n");
        await _repo.RunAsync("release", "--summary", "Third.");
        _repo.Commit("0.3.0");
        Assert.True(_repo.Exists("docs/changelog/0.2.0.md"));
        _repo.Git("revert", "--no-edit", "HEAD");

        Assert.Equal($"0.2.0 {second}\n", await UnpublishedAsync());
    }

    [Fact]
    public async Task Plan_says_what_waits_and_what_to_publish()
    {
        _repo.Git("tag", "v0.1.0");
        _repo.Write(".keybump/config.md", "reserved, not a change").Write("CHANGELOG.md", Changelog(("0.2.0", "Second."), ("0.1.0", "First."))).Commit("0.2.0");

        var plan = await _repo.RunAsync("plan");
        Assert.Equal($"pending=false\nreleases=[{{\"version\":\"0.2.0\",\"commit\":\"{Sha()}\"}}]\n", plan.Output.ReplaceLineEndings("\n"));

        _repo.Write(".keybump/a.md", "---\nbump: patch\n---\n## Acme\n- a\n").Commit("a");
        Assert.StartsWith("pending=true\n", (await _repo.RunAsync("plan")).Output.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_release_is_an_empty_list()
    {
        using var empty = new TempRepo();
        var result = await empty.RunAsync("unpublished", "--json");
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("[]\n", result.Output.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task A_root_commit_can_introduce_a_release()
    {
        using var fresh = new TempRepo();
        fresh.Write("CHANGELOG.md", Head + Entry("1.0.0", "First.")).Commit("root");
        Assert.Equal($"1.0.0 {fresh.Git("rev-parse", "HEAD").Trim()}\n", (await fresh.RunAsync("unpublished")).Output.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task A_shallow_clone_is_refused()
    {
        _repo.Write("CHANGELOG.md", Changelog(("0.2.0", "Second."), ("0.1.0", "First."))).Commit("0.2.0");
        var clone = Directory.CreateTempSubdirectory("keybump-shallow-").FullName;
        try
        {
            _repo.Git("clone", "-q", "--depth", "1", $"file://{_repo.Root}", clone);
            var result = await TempRepo.RunInAsync(clone, "unpublished");
            Assert.Equal(2, result.ExitCode);
            Assert.Contains("fetch-depth: 0", result.Error, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(clone, recursive: true);
        }
    }
}
