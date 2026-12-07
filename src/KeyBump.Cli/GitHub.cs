using System.Globalization;
using System.Text.RegularExpressions;

namespace KeyBump;

/// <summary>
/// The pull requests and releases of one repository, through gh's REST access with the token it was given, which only gh
/// is handed. Every value goes as a field, never into a URL, so a branch named with + or # is sent as written.
/// </summary>
internal sealed partial class GitHub
{
    private readonly string _root;
    private readonly string _repository;
    private readonly Dictionary<string, string> _gh;

    public GitHub(string root, string repository, string? token)
    {
        _root = root;
        _gh = token is null ? [] : new() { ["GH_TOKEN"] = token };
        _repository = Repository().IsMatch(repository) ? repository : throw new KeyBumpException($"'{repository}' isn't a repository: owner/name.");
    }

    public string Owner => _repository.Split('/')[0];

    /// <summary>This repository's pull requests from <paramref name="branch"/>, open into any base.</summary>
    public async Task<IReadOnlyList<(int Number, string Head, string Base)>> OpenFromAsync(string branch)
    {
        var listed = await ApiAsync("GET", $"repos/{_repository}/pulls", ["state=open", $"head={Owner}:{branch}"], "--paginate", "--jq", ".[] | \"\\(.number) \\(.head.sha) \\(.base.ref)\"").ConfigureAwait(false);
        return [.. listed.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(' ', 3)).Select(p => (int.Parse(p[0], CultureInfo.InvariantCulture), p[1], p[2]))];
    }

    /// <summary>The head commits of this repository's merged pull requests from <paramref name="branch"/> into <paramref name="target"/>.</summary>
    public async Task<IReadOnlyList<string>> MergedHeadsAsync(string branch, string target) =>
        (await ApiAsync("GET", $"repos/{_repository}/pulls", ["state=closed", $"head={Owner}:{branch}", $"base={target}"], "--paginate", "--jq", ".[] | select(.merged_at != null) | .head.sha").ConfigureAwait(false))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);

    public Task CreatePullRequestAsync(string head, string target, string title, string body) =>
        ApiAsync("POST", $"repos/{_repository}/pulls", [$"head={head}", $"base={target}", $"title={title}", $"body={body}"]);

    public Task UpdatePullRequestAsync(int number, string target, string title, string body) =>
        ApiAsync("PATCH", $"repos/{_repository}/pulls/{number}", [$"base={target}", $"title={title}", $"body={body}"]);

    public async Task ClosePullRequestAsync(int number, string comment)
    {
        await ApiAsync("POST", $"repos/{_repository}/issues/{number}/comments", [$"body={comment}"]).ConfigureAwait(false);
        await ApiAsync("PATCH", $"repos/{_repository}/pulls/{number}", ["state=closed"]).ConfigureAwait(false);
    }

    /// <summary>Tags <paramref name="commit"/> and creates its release: what says a version is published.</summary>
    public Task CreateReleaseAsync(string tag, string commit, string body, bool prerelease) =>
        ApiAsync("POST", $"repos/{_repository}/releases", [$"tag_name={tag}", $"target_commitish={commit}", $"name={tag}", $"body={body}"],
            "-F", $"prerelease={(prerelease ? "true" : "false")}");

    private Task<string> ApiAsync(string method, string path, IEnumerable<string> fields, params string[] rest) =>
        Shell.RunAsync("gh", ["api", "-X", method, path, .. fields.SelectMany(f => new[] { "-f", f }), .. rest], _root, _gh);

    [GeneratedRegex(@"\A[A-Za-z0-9-]+/[A-Za-z0-9._-]+\z")]
    private static partial Regex Repository();
}
