using Build.Helpers;
using Build.Modules;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Octokit;
using System.Net;

namespace Build.Tests;

[TestClass]
[TestCategory("HostFree")]
[TestCategory("Unit")]
public sealed class NotifyIssuesModuleTests
{
    private static readonly string AnnouncementBody = NotifyIssuesModule.WipCommentPrefix + " for [new](https://example.test)";

    [TestMethod]
    public void ParseTickets_extracts_single_issue_from_commit_subject()
    {
        var tickets = NotifyIssuesModule.ParseTickets("abc1234 fix loader crash #42\n/\n");

        Assert.AreEqual(1, tickets.Count);
        Assert.AreEqual("42", tickets[0].Ticket);
    }

    [TestMethod]
    public void ParseTickets_extracts_all_issues_from_commit_subject()
    {
        var tickets = NotifyIssuesModule.ParseTickets("abc1234 fix #123, closes #456\n/\n");

        CollectionAssert.AreEquivalent(
            new[] { "123", "456" },
            tickets.Select(ticket => ticket.Ticket).ToList());
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("0000000000000000000000000000000000000000")]
    [DataRow("not-a-sha")]
    public void ResolveWipBaseRevision_falls_back_to_last_commit_never_to_a_tag(string? before)
    {
        Assert.AreEqual(NotifyIssuesModule.WipFallbackRange, NotifyIssuesModule.ResolveWipBaseRevision(before));
    }

    [TestMethod]
    public void ResolveWipBaseRevision_uses_push_before_sha()
    {
        const string before = "03ab51a66f1c2d3e4b5a69788796a5b4c3d2e1f0";

        Assert.AreEqual(before, NotifyIssuesModule.ResolveWipBaseRevision(" " + before + " "));
    }

    [TestMethod]
    public void IsBotWipComment_matches_only_bot_wip_announcements()
    {
        var body = NotifyIssuesModule.WipCommentPrefix + " for [7.0.1.26300+1200](https://example.test)";

        Assert.IsTrue(NotifyIssuesModule.IsBotWipComment(body, "github-actions[bot]"));
        Assert.IsFalse(NotifyIssuesModule.IsBotWipComment(body, "some-user"));
        Assert.IsFalse(NotifyIssuesModule.IsBotWipComment(body, "other-app[bot]"));
        Assert.IsFalse(NotifyIssuesModule.IsBotWipComment(":package: New public release is available for [7.0.1]", "github-actions[bot]"));
        Assert.IsFalse(NotifyIssuesModule.IsBotWipComment(null, "github-actions[bot]"));
    }

    [TestMethod]
    public void EnsureAllNotified_throws_when_any_notification_is_missing()
    {
        NotifyIssuesModule.EnsureAllNotified(stoppedEarly: false, failed: 0, total: 3);
        Assert.ThrowsExactly<InvalidOperationException>(() => NotifyIssuesModule.EnsureAllNotified(false, 1, 3));
        Assert.ThrowsExactly<InvalidOperationException>(() => NotifyIssuesModule.EnsureAllNotified(true, 0, 3));
    }

    [TestMethod]
    [DataRow(HttpStatusCode.NotFound)]
    [DataRow(HttpStatusCode.Gone)]
    public void IsPermanentlyUnavailable_skips_missing_or_deleted_issues(HttpStatusCode statusCode)
    {
        Assert.IsTrue(NotifyIssuesModule.IsPermanentlyUnavailable(statusCode));
    }

    [TestMethod]
    [DataRow(HttpStatusCode.Forbidden)]
    [DataRow(HttpStatusCode.UnprocessableEntity)]
    [DataRow(HttpStatusCode.InternalServerError)]
    [DataRow(HttpStatusCode.BadGateway)]
    public void IsPermanentlyUnavailable_keeps_other_errors_as_failures(HttpStatusCode statusCode)
    {
        Assert.IsFalse(NotifyIssuesModule.IsPermanentlyUnavailable(statusCode));
    }

    [TestMethod]
    public void ExtractIssueNumbers_returns_empty_for_text_without_references()
    {
        CollectionAssert.AreEqual(
            Array.Empty<string>(),
            IssueReferenceHelper.ExtractIssueNumbers("no ticket here").ToList());
    }

    /// <summary>
    /// Regression for pyrevitlabs/pyRevit#4579: a run without a link notified nobody and still succeeded.
    /// </summary>
    [TestMethod]
    [TestCategory("Integration")]
    [TestCategory("Regression")]
    [DataRow(null)]
    [DataRow("")]
    public void ResolveNotifyUrl_throws_when_there_is_no_link(string? configured)
    {
        Directory.CreateDirectory(PyRevitPaths.DistPath);
        var path = PyRevitPaths.GitHubReleaseUrlFile;
        var previous = File.Exists(path) ? File.ReadAllText(path) : null;
        try
        {
            File.Delete(path);

            Assert.ThrowsExactly<InvalidOperationException>(() => NotifyIssuesModule.ResolveNotifyUrl(configured));
        }
        finally
        {
            if (previous is not null)
            {
                File.WriteAllText(path, previous);
            }
        }
    }

    /// <summary>
    /// Regression for pyrevitlabs/pyRevit#4579: without the earlier releases, there is no falling back to the last tag or commit.
    /// </summary>
    [TestMethod]
    [TestCategory("Regression")]
    [DataRow(null)]
    [DataRow(" ")]
    public void ResolveEarlierReleases_throws_when_there_are_none(string? tags)
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => NotifyIssuesModule.ResolveEarlierReleases(tags));
    }

    [TestMethod]
    public void ResolveEarlierReleases_splits_the_tags()
    {
        CollectionAssert.AreEqual(
            new[] { "v7.1.0.26319+1907", "v7.0.1.26312+1155" },
            NotifyIssuesModule.ResolveEarlierReleases("v7.1.0.26319+1907 v7.0.1.26312+1155\n"));
    }

    [TestMethod]
    public void ResolveNotifyUrl_uses_the_configured_link()
    {
        const string configured = "https://example.test/releases/tag/v7.2.0";

        Assert.AreEqual(configured, NotifyIssuesModule.ResolveNotifyUrl(configured));
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void ReadPublishedReleaseUrl_returns_null_when_file_missing()
    {
        var path = PyRevitPaths.GitHubReleaseUrlFile;
        var existed = File.Exists(path);
        var previous = existed ? File.ReadAllText(path) : null;
        try
        {
            if (existed)
            {
                File.Delete(path);
            }

            Assert.IsNull(NotifyIssuesModule.ReadPublishedReleaseUrl());
        }
        finally
        {
            if (existed && previous is not null)
            {
                Directory.CreateDirectory(PyRevitPaths.DistPath);
                File.WriteAllText(path, previous);
            }
        }
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void ReadPublishedReleaseUrl_reads_trimmed_url_from_dist_file()
    {
        Directory.CreateDirectory(PyRevitPaths.DistPath);
        var path = PyRevitPaths.GitHubReleaseUrlFile;
        var existed = File.Exists(path);
        var previous = existed ? File.ReadAllText(path) : null;
        const string expected = "https://github.com/pyrevitlabs/pyRevit/releases/tag/v6.5.0.26173%2B1406";
        try
        {
            File.WriteAllText(path, expected + "\r\n");

            Assert.AreEqual(expected, NotifyIssuesModule.ReadPublishedReleaseUrl());
        }
        finally
        {
            if (existed && previous is not null)
            {
                File.WriteAllText(path, previous);
            }
            else if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    /// <summary>
    /// Regression for pyrevitlabs/pyRevit#4115: a deleted WIP comment is replaced by a fresh one.
    /// </summary>
    [TestMethod]
    [TestCategory("Regression")]
    public async Task NotifyTicketsAsync_posts_a_fresh_comment_when_the_previous_wip_comment_was_deleted()
    {
        var issues = new FakeIssueComments { UpdateFails = HttpStatusCode.NotFound };
        issues.Existing[7] = WipComment(100, "old body");

        var outcome = await RunAsync(issues, "7");

        Assert.AreEqual(new NotifyIssuesModule.NotifyOutcome(Posted: 1, Updated: 0, Skipped: 0, Failed: 0, StoppedEarly: false), outcome);
        Assert.AreEqual(1, issues.Updates);
        CollectionAssert.AreEqual(new[] { 7 }, issues.Created);
    }

    [TestMethod]
    public async Task NotifyTicketsAsync_updates_the_previous_wip_comment_in_place()
    {
        var issues = new FakeIssueComments();
        issues.Existing[7] = WipComment(100, "old body");

        var outcome = await RunAsync(issues, "7");

        Assert.AreEqual(new NotifyIssuesModule.NotifyOutcome(Posted: 0, Updated: 1, Skipped: 0, Failed: 0, StoppedEarly: false), outcome);
        Assert.AreEqual(1, issues.Updates);
        Assert.AreEqual(0, issues.Created.Count);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.NotFound)]
    [DataRow(HttpStatusCode.Gone)]
    public async Task NotifyTicketsAsync_skips_an_issue_that_no_longer_exists(HttpStatusCode status)
    {
        var issues = new FakeIssueComments { CreateFails = status };

        var outcome = await RunAsync(issues, "7");

        Assert.AreEqual(new NotifyIssuesModule.NotifyOutcome(Posted: 0, Updated: 0, Skipped: 1, Failed: 0, StoppedEarly: false), outcome);
    }

    [TestMethod]
    public async Task NotifyTicketsAsync_skips_an_issue_that_is_gone_when_the_update_is_refused_too()
    {
        var issues = new FakeIssueComments { UpdateFails = HttpStatusCode.NotFound, CreateFails = HttpStatusCode.NotFound };
        issues.Existing[7] = WipComment(100, "old body");

        var outcome = await RunAsync(issues, "7");

        Assert.AreEqual(new NotifyIssuesModule.NotifyOutcome(Posted: 0, Updated: 0, Skipped: 1, Failed: 0, StoppedEarly: false), outcome);
    }

    [TestMethod]
    public async Task NotifyTicketsAsync_leaves_an_up_to_date_wip_comment_alone()
    {
        var issues = new FakeIssueComments();
        issues.Existing[7] = WipComment(100, AnnouncementBody[(NotifyIssuesModule.WipCommentPrefix.Length + 1)..]);

        var outcome = await RunAsync(issues, "7");

        Assert.AreEqual(new NotifyIssuesModule.NotifyOutcome(Posted: 0, Updated: 1, Skipped: 0, Failed: 0, StoppedEarly: false), outcome);
        Assert.AreEqual(0, issues.Updates);
        Assert.AreEqual(0, issues.Created.Count);
    }

    [TestMethod]
    public async Task NotifyTicketsAsync_stops_at_the_first_forbidden_response()
    {
        var issues = new FakeIssueComments { CreateFails = HttpStatusCode.Forbidden };

        var outcome = await RunAsync(issues, "7", "8");

        Assert.AreEqual(new NotifyIssuesModule.NotifyOutcome(Posted: 0, Updated: 0, Skipped: 0, Failed: 0, StoppedEarly: true), outcome);
        Assert.AreEqual(0, issues.Created.Count);
    }

    private static IssueComment WipComment(int id, string body) =>
        new(
            id,
            string.Empty,
            string.Empty,
            string.Empty,
            NotifyIssuesModule.WipCommentPrefix + " " + body,
            DateTimeOffset.UtcNow,
            null,
            NotifierUser(),
            null,
            AuthorAssociation.None);

    private static User NotifierUser() =>
        new(
            string.Empty, string.Empty, string.Empty, 0, string.Empty, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            0, string.Empty, 0, 0, null, string.Empty, 0, 1, string.Empty, NotifyIssuesModule.NotifierLogin, string.Empty,
            string.Empty, 0, null, 0, 0, 0, string.Empty, null, false, null, null);

    private static Task<NotifyIssuesModule.NotifyOutcome> RunAsync(FakeIssueComments issues, params string[] tickets) =>
        NotifyIssuesModule.NotifyTicketsAsync(
            issues,
            "owner",
            "repo",
            tickets,
            AnnouncementBody,
            isRelease: false,
            TimeSpan.Zero,
            _ => { },
            CancellationToken.None);

    private sealed class FakeIssueComments : IIssueCommentsClient
    {
        public Dictionary<int, IssueComment> Existing { get; } = new();
        public HttpStatusCode? UpdateFails { get; init; }
        public HttpStatusCode? CreateFails { get; init; }
        public int Updates { get; private set; }
        public List<int> Created { get; } = new();

        public Task<IReadOnlyList<IssueComment>> GetAllForIssue(string owner, string name, long number, ApiOptions options) =>
            Task.FromResult<IReadOnlyList<IssueComment>>(
                Existing.TryGetValue((int)number, out var comment) ? new[] { comment } : Array.Empty<IssueComment>());

        public Task<IssueComment> Update(string owner, string name, long id, string newText)
        {
            Updates++;
            return UpdateFails is { } status
                ? Task.FromException<IssueComment>(new ApiException("update failed", status))
                : Task.FromResult<IssueComment>(null!);
        }

        public Task<IssueComment> Create(string owner, string name, long number, string newComment)
        {
            if (CreateFails is { } status)
            {
                return Task.FromException<IssueComment>(new ApiException("create failed", status));
            }

            Created.Add((int)number);
            return Task.FromResult<IssueComment>(null!);
        }

        public Task<IssueComment> Get(string owner, string name, long id) => throw new NotImplementedException();
        public Task<IssueComment> Get(long repositoryId, long id) => throw new NotImplementedException();
        public Task<IReadOnlyList<IssueComment>> GetAllForRepository(string owner, string name) => throw new NotImplementedException();
        public Task<IReadOnlyList<IssueComment>> GetAllForRepository(long repositoryId) => throw new NotImplementedException();
        public Task<IReadOnlyList<IssueComment>> GetAllForRepository(string owner, string name, ApiOptions options) => throw new NotImplementedException();
        public Task<IReadOnlyList<IssueComment>> GetAllForRepository(long repositoryId, ApiOptions options) => throw new NotImplementedException();
        public Task<IReadOnlyList<IssueComment>> GetAllForRepository(string owner, string name, IssueCommentRequest request) => throw new NotImplementedException();
        public Task<IReadOnlyList<IssueComment>> GetAllForRepository(long repositoryId, IssueCommentRequest request) => throw new NotImplementedException();
        public Task<IReadOnlyList<IssueComment>> GetAllForRepository(string owner, string name, IssueCommentRequest request, ApiOptions options) => throw new NotImplementedException();
        public Task<IReadOnlyList<IssueComment>> GetAllForRepository(long repositoryId, IssueCommentRequest request, ApiOptions options) => throw new NotImplementedException();
        public Task<IReadOnlyList<IssueComment>> GetAllForIssue(string owner, string name, long number) => throw new NotImplementedException();
        public Task<IReadOnlyList<IssueComment>> GetAllForIssue(long repositoryId, long number) => throw new NotImplementedException();
        public Task<IReadOnlyList<IssueComment>> GetAllForIssue(long repositoryId, long number, ApiOptions options) => throw new NotImplementedException();
        public Task<IReadOnlyList<IssueComment>> GetAllForIssue(string owner, string name, long number, IssueCommentRequest request) => throw new NotImplementedException();
        public Task<IReadOnlyList<IssueComment>> GetAllForIssue(long repositoryId, long number, IssueCommentRequest request) => throw new NotImplementedException();
        public Task<IReadOnlyList<IssueComment>> GetAllForIssue(string owner, string name, long number, IssueCommentRequest request, ApiOptions options) => throw new NotImplementedException();
        public Task<IReadOnlyList<IssueComment>> GetAllForIssue(long repositoryId, long number, IssueCommentRequest request, ApiOptions options) => throw new NotImplementedException();
        public Task<IssueComment> Create(long repositoryId, long number, string newComment) => throw new NotImplementedException();
        public Task<IssueComment> Update(long repositoryId, long id, string newText) => throw new NotImplementedException();
        public Task Delete(string owner, string name, long id) => throw new NotImplementedException();
        public Task Delete(long repositoryId, long id) => throw new NotImplementedException();
    }
}
