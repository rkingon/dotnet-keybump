namespace KeyBump;

/// <summary>Each release and the mainline commit where it was complete, from the changelog's history.</summary>
internal static class History
{
    public sealed record Release(string Version, string Commit);

    /// <param name="LastStarted">Every version ever released, live or not, with where its latest stretch began.</param>
    private sealed record Walk(IReadOnlyList<Release> Releases, Dictionary<string, List<string>> StartedAt, Dictionary<string, int> LastStarted);

    /// <summary>
    /// Every release the changelog (or its archive) holds now, oldest first, each with the commit where its current
    /// stretch began: the first mainline snapshot holding its entry, not a draft. A merge, a squash or a rebase all land
    /// on the commit where the release became whole; nothing later moves it, and one removed then put back counts from
    /// when it came back.
    /// </summary>
    public static async Task<IReadOnlyList<Release>> ReleasesAsync(string root, Config config, string tip = "HEAD") =>
        (await WalkAsync(root, config, tip).ConfigureAwait(false)).Releases;

    /// <summary>
    /// The releases after the newest one tagged <c>v&lt;version&gt;</c>, oldest first. Before any is tagged, only the newest:
    /// an untagged history from before KeyBump is never published, at the cost of not telling two new ones apart.
    /// </summary>
    /// <param name="tags">The tags that say what's published: origin's, for a decision taken from origin.</param>
    public static async Task<IReadOnlyList<Release>> UnpublishedAsync(string root, Config config, string tip = "HEAD", ISet<string>? tags = null)
    {
        if (!await Git.ResolvesAsync(root, tip).ConfigureAwait(false))
        {
            return [];
        }

        var newestText = await Git.ShowAsync(root, tip, config.Changelog).ConfigureAwait(false);
        if (Changelog.Split(newestText ?? "").Entries.FirstOrDefault(e => e.Version is not null) is { } newest && Changelog.HasDraft(newest.Text))
        {
            throw new KeyBumpException($"{newest.Version} was merged as a draft: write what it is in {config.Changelog}, or nothing publishes.");
        }

        var walk = await WalkAsync(root, config, tip).ConfigureAwait(false);
        tags ??= await Git.TagsAsync(root).ConfigureAwait(false);

        // Where publishing left off: the latest-begun release ever tagged, even one since removed or archived away.
        var boundary = walk.LastStarted.Where(r => tags.Contains($"v{r.Key}")).OrderByDescending(r => r.Value).FirstOrDefault();
        if (boundary.Key is null)
        {
            return walk.Releases.Count > 0 ? [walk.Releases[^1]] : [];
        }

        // An archived release the walk never saw in the changelog (a squash that landed it straight in the archive) has
        // no commit to publish from; one newer than every tag would otherwise be skipped without a word.
        if (config.Archive is { } archive)
        {
            var unseen = (await Git.FilesAsync(root, tip, archive.Directory).ConfigureAwait(false))
                .Where(f => f.EndsWith(".md", StringComparison.Ordinal)).Select(f => f[..^3]).Where(Changelog.IsVersion)
                .Where(v => !walk.LastStarted.ContainsKey(v) && !tags.Contains($"v{v}") && Versioning.Compare(v, boundary.Key) > 0)
                .ToList();
            if (unseen.Count > 0)
            {
                throw new KeyBumpException($"{string.Join(", ", unseen)} is archived but was never in {config.Changelog} on main, so its commit can't be told: tag it by hand, git tag v{unseen[0]} <commit>.");
            }
        }

        var unpublished = walk.Releases.Where(r => walk.LastStarted[r.Version] > boundary.Value).ToList();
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

    private static async Task<Walk> WalkAsync(string root, Config config, string tip)
    {
        if (await Git.IsShallowAsync(root).ConfigureAwait(false))
        {
            throw new KeyBumpException("This clone is shallow, so a release's commit can't be told apart from where history stops: fetch it whole (fetch-depth: 0).");
        }

        var live = new Dictionary<string, (string Commit, int Order)>(StringComparer.OrdinalIgnoreCase);
        var archived = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lastStarted = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var startedAt = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var order = 0;
        foreach (var (commit, path) in await Git.MainlineAsync(root, tip, config.Changelog).ConfigureAwait(false))
        {
            // A commit git names no changelog path for tells nothing; one whose changelog is gone deleted every release.
            if (path is null)
            {
                continue;
            }

            var text = await Git.ShowAsync(root, commit, path).ConfigureAwait(false);
            var entries = Changelog.Split(text ?? "").Entries.Where(e => e.Version is not null).ToList();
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
                if (live.ContainsKey(version))
                {
                    // Back from the archive, as a revert brings it: still the same stretch.
                    archived.Remove(version);
                    continue;
                }

                live[version] = (commit, order);
                lastStarted[version] = order++;
                (startedAt.TryGetValue(commit, out var started) ? started : startedAt[commit] = []).Add(version);
            }
        }

        // What's eligible is what the tip still holds, in the changelog or the archive.
        var held = Changelog.Split(await Git.ShowAsync(root, tip, config.Changelog).ConfigureAwait(false) ?? "").Entries
            .Where(e => e.Version is not null && !Changelog.HasDraft(e.Text)).Select(e => e.Version!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (config.Archive is { } kept)
        {
            held.UnionWith((await Git.FilesAsync(root, tip, kept.Directory).ConfigureAwait(false))
                .Where(f => f.EndsWith(".md", StringComparison.Ordinal)).Select(f => f[..^3]));
        }

        return new Walk(
            [.. live.Where(r => held.Contains(r.Key)).OrderBy(r => r.Value.Order).Select(r => new Release(r.Key, r.Value.Commit))],
            startedAt,
            lastStarted);
    }
}
