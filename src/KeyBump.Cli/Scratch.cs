namespace KeyBump;

/// <summary>
/// A worktree of one commit, apart from the caller's checkout: release-pr drafts and publish packs in one, so neither
/// touches a person's work, and nothing ignored or uncommitted there finds its way into a release.
/// </summary>
internal sealed class Scratch : IAsyncDisposable
{
    private readonly string _root;

    private Scratch(string root, string path)
    {
        _root = root;
        Path = path;
    }

    public string Path { get; }

    public static async Task<Scratch> CheckOutAsync(string root, string commit)
    {
        var scratch = new Scratch(root, Directory.CreateTempSubdirectory("keybump-tree-").FullName);
        try
        {
            await Shell.RunAsync("git", ["worktree", "add", "-q", "--force", "--detach", scratch.Path, commit], root).ConfigureAwait(false);
            return scratch;
        }
        catch (KeyBumpException)
        {
            // git can register the worktree before it fails (a hook, say): what it made goes, as on any disposal.
            await scratch.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        // Only this worktree: pruning would also forget others the repository has, moved or not.
        await Shell.TryRunAsync("git", ["worktree", "remove", "--force", Path], _root).ConfigureAwait(false);
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}
