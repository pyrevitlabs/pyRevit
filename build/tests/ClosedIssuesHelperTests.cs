using System.Net;
using System.Text;
using System.Text.Json;
using Build.Helpers;
using Build.Modules;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Octokit;
using Octokit.Internal;

namespace Build.Tests;

[TestClass]
[TestCategory("HostFree")]
[TestCategory("Unit")]
public sealed class ClosedIssuesHelperTests
{
    private const string NothingFound = """{"data":{"repository":{}}}""";

    /// <summary>
    /// The subject of a merge commit names the pull request only, so the reporters of the issues it closes were left out.
    /// </summary>
    [TestMethod]
    public async Task A_release_also_reaches_the_issues_that_merged_pull_requests_close()
    {
        var gitHub = new FakeGitHub(Repository(PullRequest(4598, merged: true, 4594, 4600), Issue(4545)));

        var tickets = await CollectAsync(gitHub, isRelease: true, "4598", "4545");

        CollectionAssert.AreEqual(new[] { "4598", "4545", "4594", "4600" }, tickets);
    }

    [TestMethod]
    public async Task An_issue_that_is_named_and_closed_is_notified_once()
    {
        var gitHub = new FakeGitHub(Repository(PullRequest(4598, merged: true, 4594), PullRequest(4602, merged: true, 4594)));

        var tickets = await CollectAsync(gitHub, isRelease: true, "4598", "4602", "4594", "4598");

        CollectionAssert.AreEqual(new[] { "4598", "4602", "4594" }, tickets);
    }

    [TestMethod]
    public async Task A_wip_build_reaches_the_numbers_in_the_commit_subjects_only()
    {
        var gitHub = new FakeGitHub(Repository(PullRequest(4598, merged: true, 4594)));

        var tickets = await CollectAsync(gitHub, isRelease: false, "4598");

        CollectionAssert.AreEqual(new[] { "4598" }, tickets);
        Assert.IsEmpty(gitHub.Queries);
    }

    [TestMethod]
    public async Task A_pull_request_that_was_not_merged_closes_nothing()
    {
        var gitHub = new FakeGitHub(Repository(PullRequest(3914, merged: false, 3900)));

        Assert.IsEmpty(await FindAsync(gitHub, "3914"));
    }

    /// <summary>
    /// A pull request can close an issue of another repository. Its number is another issue here, and GitHub hides it when
    /// that repository is private.
    /// </summary>
    [TestMethod]
    public async Task An_issue_of_another_repository_is_left_out()
    {
        const string elsewhere = """
            "n1":{"merged":true,"closingIssuesReferences":{"nodes":[
              null,
              {"number":7,"repository":{"nameWithOwner":"owner/other"}},
              {"number":8,"repository":{"nameWithOwner":"Owner/Repo"}}]}}
            """;

        CollectionAssert.AreEqual(new[] { "8" }, await FindAsync(new FakeGitHub(Repository(elsewhere)), "1"));
    }

    [TestMethod]
    public async Task A_number_that_does_not_exist_is_ignored()
    {
        var gitHub = new FakeGitHub(
            $$$"""
            {"data":{"repository":{"n999999":null,{{{PullRequest(4598, merged: true, 4594)}}} }},
             "errors":[{"type":"NOT_FOUND","message":"Could not resolve to an issue or pull request with the number of 999999."}]}
            """);

        CollectionAssert.AreEqual(new[] { "4594" }, await FindAsync(gitHub, "999999", "4598"));
    }

    /// <summary>
    /// GitHub reports these with status 200. Going on would notify some of the issues, and a new run would comment on those again.
    /// </summary>
    [TestMethod]
    [DataRow("""{"data":null,"errors":[{"type":"RATE_LIMITED","message":"API rate limit exceeded"}]}""")]
    [DataRow("""{"data":{"repository":{"n4598":null}},"errors":[{"type":"RATE_LIMITED","message":"API rate limit exceeded"}]}""")]
    [DataRow("""{"data":{"repository":{"n4598":null}},"errors":[{"message":"Something went wrong while executing your query."}]}""")]
    [DataRow("""{"errors":[{"message":"Something went wrong while executing your query."}]}""")]
    [DataRow("""{"data":{"repository":null},"errors":[{"type":"NOT_FOUND","message":"Could not resolve to a Repository"}]}""")]
    public async Task A_failed_query_stops_the_run(string answer)
    {
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => FindAsync(new FakeGitHub(answer), "4598"));
    }

    /// <summary>
    /// A color such as #000000 looks like an issue number, but GitHub would refuse the whole query because of it.
    /// </summary>
    [TestMethod]
    public async Task What_can_not_be_an_issue_number_is_not_asked_for()
    {
        var gitHub = new FakeGitHub(NothingFound);

        await FindAsync(gitHub, "000000", "99999999999", "0042");

        Assert.HasCount(1, gitHub.Queries);
        StringAssert.Contains(gitHub.Queries[0], "issueOrPullRequest(number:42)");
        Assert.AreEqual(1, gitHub.Queries[0].Split("issueOrPullRequest").Length - 1);
    }

    [TestMethod]
    public async Task Nothing_is_asked_without_numbers()
    {
        var gitHub = new FakeGitHub(NothingFound);

        Assert.IsEmpty(await FindAsync(gitHub));
        Assert.IsEmpty(gitHub.Queries);
    }

    [TestMethod]
    public async Task Many_numbers_are_split_over_several_queries()
    {
        var gitHub = new FakeGitHub(NothingFound);
        var numbers = Enumerable.Range(1, 120).Select(number => number.ToString()).ToArray();

        await FindAsync(gitHub, numbers);

        Assert.HasCount(3, gitHub.Queries);
        foreach (var number in numbers)
        {
            Assert.AreEqual(1, gitHub.Queries.Count(query => query.Contains($"(number:{number})", StringComparison.Ordinal)));
        }
    }

    [TestMethod]
    public async Task The_query_goes_to_the_graphql_api_and_names_the_repository()
    {
        var gitHub = new FakeGitHub(NothingFound);

        await FindAsync(gitHub, "1");

        Assert.AreEqual("POST https://api.github.com/graphql", gitHub.Requests.Single());
        Assert.AreEqual("owner/repo", gitHub.Repositories.Single());
    }

    private static async Task<List<string>> CollectAsync(FakeGitHub gitHub, bool isRelease, params string[] named) =>
        [.. await NotifyIssuesModule.CollectTicketsAsync(
            named.Select(number => new NotifyIssuesModule.ChangeTicket(number)),
            isRelease,
            gitHub.Connect(),
            "owner",
            "repo")];

    private static async Task<List<string>> FindAsync(FakeGitHub gitHub, params string[] numbers) =>
        [.. await ClosedIssuesHelper.FindClosedByAsync(gitHub.Connect(), "owner", "repo", numbers)];

    private static string Repository(params string[] entries) =>
        $$$"""{"data":{"repository":{ {{{string.Join(",", entries)}}} } } }""";

    private static string Issue(int number) => $"\"n{number}\":{{}}";

    private static string PullRequest(int number, bool merged, params int[] closes)
    {
        var nodes = closes.Select(issue => $$$"""{"number":{{{issue}}},"repository":{"nameWithOwner":"owner/repo"} }""");
        return $$$"""
            "n{{{number}}}":{"merged":{{{(merged ? "true" : "false")}}},"closingIssuesReferences":{"nodes":[{{{string.Join(",", nodes)}}}]} }
            """;
    }

    private sealed class FakeGitHub(string answer) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public List<string> Queries { get; } = [];
        public List<string> Repositories { get; } = [];

        public IConnection Connect() =>
            new Connection(new ProductHeaderValue("test"), new HttpClientAdapter(() => this));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var variables = body.RootElement.GetProperty("variables");
            Requests.Add($"{request.Method} {request.RequestUri}");
            Queries.Add(body.RootElement.GetProperty("query").GetString()!);
            Repositories.Add($"{variables.GetProperty("owner").GetString()}/{variables.GetProperty("name").GetString()}");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(answer, Encoding.UTF8, "application/json"),
            };
        }
    }
}
