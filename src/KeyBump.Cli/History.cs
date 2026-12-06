namespace KeyBump;

/// <summary>Each release and the mainline commit where it was complete, from the changelog's history.</summary>
internal static class History
{
    public sealed record Release(string Version, string Commit);

    private sealed record Walk(IReadOnlyList<Release> Releases, Dictionary<string, List<string>> StartedAt);

    /// <summary>
    /// Every release the changelog (or its archive) holds now, oldest first, each with the commit where its current
    /// stretch began: the first mainline snapshot holding its entry, not a draft. A merge, a squash or a rebase all land
    /// on the commit where the release became whole; nothing later moves it, and one removed then put back counts from
    /// when it came back.
    /// </summary>
    public static async Task<IReadOnlyList<Release>> ReleasesAsync(string root, Config config) =>
        (await WalkAsync(root, config).ConfigureAwait(false)).Releases;

    /// <summary>
    /// The releases after the newest one tagged <c>v&lt;version&gt;</c>, oldest first. Before any is tagged, only the newest:
    /// an untagged history from before KeyBump is never published, at the cost of not telling two new ones apart.
    /// </summary>
    public static async Task<IReadOnlyList<Release>> UnpublishedAsync(string root, Config config)
    {
        if (!await Git.ResolvesAsync(root, "HEAD").ConfigureAwait(false))
        {
            return [];
        }

        var tip = await Git.ShowAsync(root, "HEAD", config.Changelog).ConfigureAwait(false);
        if (Changelog.Split(tip ?? "").Entries.FirstOrDefault(e => e.Version is not null) is { } newest && Changelog.HasDraft(newest.Text))
        {
            throw new KeyBumpException($"{newest.Version} was merged as a draft: write what it is in {config.Changelog}, or nothing publishes.");
        }

        var walk = await WalkAsync(root, config).ConfigureAwait(false);
        var tags = await Git.TagsAsync(root).ConfigureAwait(false);
        var tagged = walk.Releases.ToList().FindLastIndex(r => tags.Contains($"v{r.Version}"));
        if (tagged < 0)
        {
            return walk.Releases.Count > 0 ? [walk.Releases[^1]] : [];
        }

        // An archived release the walk never saw in the changelog (a squash that landed it straight in the archive) has
        // no commit to publish from; one newer than every tag would otherwise be skipped without a word.
        if (config.Archive is { } archive)
        {
            var newestTag = walk.Releases[tagged].Version;
            var known = walk.Releases.Select(r => r.Version).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var unseen = (await Git.FilesAsync(root, "HEAD", archive.Directory).ConfigureAwait(false))
                .Where(f => f.EndsWith(".md", StringComparison.Ordinal)).Select(f => f[..^3]).Where(Changelog.IsVersion)
                .Where(v => !known.Contains(v) && !tags.Contains($"v{v}") && Versioning.Compare(v, newestTag) > 0)
                .ToList();
            if (unseen.Count > 0)
            {
                throw new KeyBumpException($"{string.Join(", ", unseen)} is archived but was never in {config.Changelog} on main, so its commit can't be told: tag it by hand, git tag v{unseen[0]} <commit>.");
            }
        }

        var unpublished = walk.Releases.Skip(tagged + 1).ToList();
        foreach (var release in unpublished)
        {
            var together = walk.StartedAt[release.Commit].Where(v => !string.Equals(v, release.Version, StringComparison.OrdinalIgnoreCase)).ToList();
            if (together.Count > 0)
            {
                throw new KeyBumpException($"{release.Version} first appeared in {release.Commit[..7]} together with {string.Join(", ", together)}"
                    + $" (a renamed changelog, or a squash of two releases), so its own commit can't be told: tag it by hand, git tag v{release.Version} <commit>.");
            }
        }

        return unpublished;
    }

    private static async Task<Walk> WalkAsync(string root, Config config)
    {
        if (await Git.IsShallowAsync(root).ConfigureAwait(false))
        {
            throw new KeyBumpException("This clone is shallow, so a release's commit can't be told apart from where history stops: fetch it whole (fetch-depth: 0).");
        }

        var live = new Dictionary<string, (string Commit, int Order)>(StringComparer.OrdinalIgnoreCase);
        var archived = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var startedAt = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var order = 0;
        foreach (var (commit, path) in await Git.MainlineAsync(root, config.Changelog).ConfigureAwait(false))
        {
            // A commit where the changelog can't be read tells nothing: it isn't one that removed every release.
            if (await Git.ShowAsync(root, commit, path).ConfigureAwait(false) is not { } text)
            {
                continue;
            }

            var entries = Changelog.Split(text).Entries.Where(e => e.Version is not null).ToList();
            var complete = entries.Where(e => !Changelog.HasDraft(e.Text)).Select(e => e.Version!).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var version in live.Keys.Where(v => !complete.Contains(v) && !archived.Contains(v)).ToList())
            {
                // Archiving moves an entry, it doesn't end it.
                if (config.Archive is { } archive && await Git.ShowAsync(root, commit, $"{archive.Directory}/{version}.md").ConfigureAwait(false) is not null)
                {
                    archived.Add(version);
                }
                else
                {
                    live.Remove(version);
                }
            }

            // Newest first in the file, so a snapshot that brings several brings them oldest first.
            foreach (var version in Enumerable.Reverse(entries).Select(e => e.Version!).Where(complete.Contains))
            {
                if (live.TryAdd(version, (commit, order++)))
                {
                    archived.Remove(version);
                    (startedAt.TryGetValue(commit, out var started) ? started : startedAt[commit] = []).Add(version);
                }
            }
        }

        // An archive file deleted since no longer holds its release.
        if (archived.Count > 0 && config.Archive is { } kept)
        {
            var files = (await Git.FilesAsync(root, "HEAD", kept.Directory).ConfigureAwait(false)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var version in archived.Where(v => !files.Contains($"{v}.md")))
            {
                live.Remove(version);
            }
        }

        return new Walk([.. live.OrderBy(r => r.Value.Order).Select(r => new Release(r.Key, r.Value.Commit))], startedAt);
    }
}
