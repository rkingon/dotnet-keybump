using System.Globalization;
using System.Text.RegularExpressions;

namespace KeyBump;

/// <summary>
/// The pull requests and releases of one repository, through gh's REST access with its token (GH_TOKEN). Every value
/// goes as a field, never into a URL, so a branch named with + or # is sent as written.
/// </summary>
internal sealed partial class GitHub
{
    private readonly string _root;
    private readonly string _repository;

    public GitHub(string root, string repository)
    {
        _root = root;
        _repository = Repository().IsMatch(repository) ? repository : throw new KeyBumpException($"'{repository}' isn't a repository: owner/name.");
    }

    public string Owner => _repository.Split('/')[0];

    /// <summary>
    /// This repository's open pull requests from <paramref name="branch"/> into <paramref name="target"/>: a fork's of the
    /// same name, or one into another branch, never match.
    /// </summary>
    public async Task<IReadOnlyList<int>> OpenPullRequestsAsync(string branch, string target)
    {
        var numbers = await ApiAsync("GET", $"repos/{_repository}/pulls", ["state=open", $"head={Owner}:{branch}", $"base={target}"], "--jq", ".[].number").ConfigureAwait(false);
        return [.. numbers.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(n => int.Parse(n, CultureInfo.InvariantCulture))];
    }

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
        Shell.RunAsync("gh", ["api", "-X", method, path, .. fields.SelectMany(f => new[] { "-f", f }), .. rest], _root);

    [GeneratedRegex("^[A-Za-z0-9-]+/[A-Za-z0-9._-]+$")]
    private static partial Regex Repository();
}
