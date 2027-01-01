using System.Globalization;
using System.Text.Json;
using Octokit;

namespace Build.Helpers;

/// <summary>
/// Looks up the issues that pull requests close.
/// </summary>
/// <remarks>
/// The commits don't tell: the subject of a merge commit names the pull request, and the link from there to the issue
/// exists on GitHub only, where it can also be set without a keyword in the description. Octokit has no call for it.
/// </remarks>
public static class ClosedIssuesHelper
{
    private const int NumbersPerQuery = 50;

    private static readonly Uri GraphQlEndpoint = new("graphql", UriKind.Relative);

    /// <summary>
    /// The numbers of the issues in this repository that are closed by the merged pull requests among the given numbers.
    /// </summary>
    /// <remarks>
    /// GitHub returns at most 100 issues per pull request here; any others are left out.
    /// </remarks>
    /// <param name="connection">Connection to the GitHub API.</param>
    /// <param name="owner">Owner of the repository.</param>
    /// <param name="name">Name of the repository.</param>
    /// <param name="numbers">Numbers of issues and pull requests. Those that don't exist are ignored.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <exception cref="InvalidOperationException">GitHub did not answer the query, or not completely.</exception>
    public static async Task<IReadOnlyList<string>> FindClosedByAsync(
        IConnection connection,
        string owner,
        string name,
        IEnumerable<string> numbers,
        CancellationToken cancellationToken = default)
    {
        var closed = new List<string>();
        foreach (var chunk in ValidNumbers(numbers).Chunk(NumbersPerQuery))
        {
            var response = await connection.Post<object>(
                GraphQlEndpoint,
                new { query = BuildQuery(chunk), variables = new { owner, name } },
                "application/json",
                "application/json",
                cancellationToken: cancellationToken);
            closed.AddRange(ParseClosedIssues((string)response.HttpResponse.Body, $"{owner}/{name}"));
        }

        return closed.Distinct().ToList();
    }

    private static IEnumerable<int> ValidNumbers(IEnumerable<string> numbers) =>
        numbers
            .Select(number => int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var valid) ? valid : 0)
            .Where(number => number > 0)
            .Distinct();

    private static string BuildQuery(IEnumerable<int> numbers)
    {
        var lookups = numbers.Select(number =>
            $"n{number}: issueOrPullRequest(number:{number}) {{ ... on PullRequest {{ merged closingIssuesReferences(first:100) {{ nodes {{ number repository {{ nameWithOwner }} }} }} }} }}");
        return $"query($owner:String!, $name:String!) {{ repository(owner:$owner, name:$name) {{ {string.Join(' ', lookups)} }} }}";
    }

    private static List<string> ParseClosedIssues(string answer, string repository)
    {
        using var document = JsonDocument.Parse(answer);
        var root = document.RootElement;
        if (!root.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || data.GetProperty("repository") is not { ValueKind: JsonValueKind.Object } found
            || HasOtherErrorThanNotFound(root))
        {
            throw new InvalidOperationException("GitHub did not say which issues the pull requests close: " + answer);
        }

        return found.EnumerateObject()
            .Select(entry => entry.Value)
            .Where(entry => entry.ValueKind == JsonValueKind.Object
                && entry.TryGetProperty("merged", out var merged)
                && merged.GetBoolean())
            .SelectMany(pullRequest => pullRequest.GetProperty("closingIssuesReferences").GetProperty("nodes").EnumerateArray())
            .Where(issue => issue.ValueKind == JsonValueKind.Object
                && string.Equals(
                    issue.GetProperty("repository").GetProperty("nameWithOwner").GetString(),
                    repository,
                    StringComparison.OrdinalIgnoreCase))
            .Select(issue => issue.GetProperty("number").GetInt32().ToString(CultureInfo.InvariantCulture))
            .ToList();
    }

    private static bool HasOtherErrorThanNotFound(JsonElement root) =>
        root.TryGetProperty("errors", out var errors)
        && errors.EnumerateArray().Any(error =>
            !error.TryGetProperty("type", out var type) || type.GetString() != "NOT_FOUND");
}
