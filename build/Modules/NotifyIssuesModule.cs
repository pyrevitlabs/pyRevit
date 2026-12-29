using Build.Helpers;
using Build.Models;
using Build.Options;
using Microsoft.Extensions.Options;
using ModularPipelines.Attributes;
using ModularPipelines.Context;
using ModularPipelines.Git.Extensions;
using ModularPipelines.Git.Options;
using ModularPipelines.GitHub.Attributes;
using ModularPipelines.GitHub.Extensions;
using ModularPipelines.Modules;
using ModularPipelines.Options;
using Octokit;
using System.Net;

namespace Build.Modules;

[DependsOn<RejectTestSignedBinariesModule>(Optional = true)]
[SkipIfNoGitHubToken]
public sealed class NotifyIssuesModule(
    IOptions<BuildOptions> buildOptions,
    IOptions<PublishOptions> publishOptions) : Module
{
    private static readonly TimeSpan CommentDelay = TimeSpan.FromSeconds(2);

    internal const string WipCommentPrefix = ":package: New work-in-progress (wip) builds are available";
    internal const string WipFallbackRange = "HEAD~1";
    internal const string NotifierLogin = "github-actions[bot]";

    protected override async Task ExecuteModuleAsync(IModuleContext context, CancellationToken cancellationToken)
    {
        var versionInfo = VersionHelper.CreateVersionInfo(VersionHelper.ReadBuildVersion());
        var notifyUrl = ResolveNotifyUrl(buildOptions.Value.NotifyUrl);
        var channel = buildOptions.Value.Channel;
        var isRelease = channel.Equals("release", StringComparison.OrdinalIgnoreCase);
        var notified = isRelease
            ? ResolveEarlierReleases(buildOptions.Value.NotifyFromSha)
            : [ResolveWipBaseRevision(buildOptions.Value.NotifyFromSha)];

        var comment = isRelease
            ? $":package: New public release is available for [{versionInfo.BuildVersion}]({notifyUrl})"
            : $"{WipCommentPrefix} for [{versionInfo.BuildVersion}]({notifyUrl})";

        var changes = await CollectChangesAsync(context, notified);
        var repositoryInfo = context.GitHub().RepositoryInfo;
        var (owner, repositoryName) = GitHubRepositoryHelper.Resolve(
            buildOptions,
            publishOptions,
            repositoryInfo.Owner,
            repositoryInfo.RepositoryName);
        var gitHub = GitHubClientFactory.Create(context);
        var tickets = await CollectTicketsAsync(changes, isRelease, gitHub.Connection, owner, repositoryName, cancellationToken);

        if (tickets.Count == 0)
        {
            context.Summary.KeyValue("Notify", "Issues", "0 (none linked since " + notified[0] + ")");
            return;
        }

        context.Summary.KeyValue("Notify", "Issues", tickets.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));

        var outcome = await NotifyTicketsAsync(
            gitHub.Issue.Comment,
            owner,
            repositoryName,
            tickets,
            comment,
            isRelease,
            CommentDelay,
            context.Summary.Warning,
            cancellationToken);

        if (!outcome.StoppedEarly)
        {
            context.Summary.KeyValue(
                "Notify",
                "Posted",
                string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    "{0} new, {1} updated, {2} skipped, of {3}",
                    outcome.Posted,
                    outcome.Updated,
                    outcome.Skipped,
                    tickets.Count));
        }

        EnsureAllNotified(outcome.StoppedEarly, outcome.Failed, tickets.Count);
    }

    /// <summary>
    /// The numbers to notify: those in the commit subjects and, for a release, the issues that the pull requests among
    /// them close.
    /// </summary>
    /// <remarks>
    /// All lookups come before the first comment, so a run that fails here has notified nobody and can be repeated.
    /// </remarks>
    internal static async Task<IReadOnlyList<string>> CollectTicketsAsync(
        IEnumerable<ChangeTicket> changes,
        bool isRelease,
        IConnection connection,
        string owner,
        string repositoryName,
        CancellationToken cancellationToken = default)
    {
        var named = changes.Select(change => change.Ticket).Distinct().ToList();
        if (!isRelease)
        {
            return named;
        }

        var closed = await ClosedIssuesHelper.FindClosedByAsync(connection, owner, repositoryName, named, cancellationToken);
        return named.Union(closed).ToList();
    }

    internal readonly record struct NotifyOutcome(int Posted, int Updated, int Skipped, int Failed, bool StoppedEarly);

    /// <summary>
    /// Posts, or for WIP builds updates in place, one announcement per ticket and reports how each went.
    /// </summary>
    /// <remarks>
    /// A 404 when updating the bot's previous WIP comment means it was deleted, so a fresh comment is
    /// posted instead; a 404 or 410 on the issue itself skips that issue. A 403 or secondary rate
    /// limit stops the loop.
    /// </remarks>
    internal static async Task<NotifyOutcome> NotifyTicketsAsync(
        IIssueCommentsClient issues,
        string owner,
        string repositoryName,
        IReadOnlyList<string> tickets,
        string comment,
        bool isRelease,
        TimeSpan commentDelay,
        Action<string> warn,
        CancellationToken cancellationToken)
    {
        var posted = 0;
        var updated = 0;
        var skipped = 0;
        var failed = 0;
        var stoppedEarly = false;

        foreach (var ticket in tickets)
        {
            try
            {
                var number = int.Parse(ticket, System.Globalization.CultureInfo.InvariantCulture);

                if (!isRelease)
                {
                    var existing = await FindPreviousWipCommentAsync(issues, owner, repositoryName, number);
                    if (existing is not null && await TryRefreshAsync(issues, owner, repositoryName, existing, comment))
                    {
                        updated++;
                        await Task.Delay(commentDelay, cancellationToken);
                        continue;
                    }
                }

                await issues.Create(owner, repositoryName, number, comment);
                posted++;
                if (posted < tickets.Count)
                {
                    await Task.Delay(commentDelay, cancellationToken);
                }
            }
            catch (SecondaryRateLimitExceededException ex)
            {
                warn(string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    "GitHub secondary rate limit hit after {0} of {1} notifications; stopping. {2}",
                    posted,
                    tickets.Count,
                    ex.Message));
                stoppedEarly = true;
                break;
            }
            catch (ApiException ex) when (ex.StatusCode == HttpStatusCode.Forbidden)
            {
                warn(string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    "GitHub rejected issue comment (403) after {0} of {1} notifications; stopping. {2}",
                    posted,
                    tickets.Count,
                    ex.Message));
                stoppedEarly = true;
                break;
            }
            catch (ApiException ex) when (IsPermanentlyUnavailable(ex.StatusCode))
            {
                skipped++;
                warn(string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    "Skipped issue #{0}: it no longer exists or cannot be found ({1}).",
                    ticket,
                    (int)ex.StatusCode));
            }
            catch (ApiException ex)
            {
                failed++;
                warn(string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    "Failed to notify issue #{0}: {1}",
                    ticket,
                    ex.Message));
            }
        }

        return new NotifyOutcome(posted, updated, skipped, failed, stoppedEarly);
    }

    /// <summary>
    /// Brings the bot's existing WIP comment up to date.
    /// </summary>
    /// <returns>
    /// True when the comment is current (it already matched or was just updated); false when it was
    /// deleted, so the caller should post a new one.
    /// </returns>
    private static async Task<bool> TryRefreshAsync(
        IIssueCommentsClient issues,
        string owner,
        string repositoryName,
        IssueComment existing,
        string comment)
    {
        if (string.Equals(existing.Body, comment, StringComparison.Ordinal))
        {
            return true;
        }

        try
        {
            await issues.Update(owner, repositoryName, existing.Id, comment);
            return true;
        }
        catch (ApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether a failed notification can never succeed on retry: the referenced issue was deleted,
    /// transferred or never existed (for example a typo in a commit message).
    /// </summary>
    internal static bool IsPermanentlyUnavailable(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone;

    /// <summary>
    /// Fails the module when any ticket was not notified, so the CI run is not successful and the
    /// next WIP run, which starts from the last successful run, covers these commits again.
    /// </summary>
    /// <remarks>
    /// Tickets skipped by <see cref="IsPermanentlyUnavailable"/> are not counted as failed:
    /// retrying them can never succeed, and counting them would keep every later run red.
    /// </remarks>
    internal static void EnsureAllNotified(bool stoppedEarly, int failed, int total)
    {
        if (stoppedEarly || failed > 0)
        {
            throw new InvalidOperationException(string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                "Issue notifications incomplete ({0} failed of {1}{2}).",
                failed,
                total,
                stoppedEarly ? ", stopped early" : string.Empty));
        }
    }

    /// <summary>
    /// The tags of the releases published before this one. What is in any of them has been notified.
    /// </summary>
    /// <remarks>
    /// The previous tag is not enough. The tags right before v6.4.0 and v6.0.0 never became a full release, so nobody had
    /// been told about their commits. The previous release is not enough either: after a maintenance release of an older
    /// line, it would bring back everything since that line was branched off.
    /// </remarks>
    /// <exception cref="InvalidOperationException">None is given.</exception>
    internal static string[] ResolveEarlierReleases(string? tags) =>
        tags?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } earlier
            ? earlier
            : throw new InvalidOperationException("Build__NotifyFromSha is not set, so there is no telling which commits are new in this release.");

    /// <summary>
    /// Base revision for WIP notifications: the last commit already notified, as resolved by CI
    /// (head of the last successful develop push run, or github.event.before).
    /// Falls back to the last commit only when it is missing (workflow_dispatch) or is the
    /// all-zero SHA GitHub sends for a newly created branch. Never falls back to the last tag,
    /// which re-notified every issue linked since the release on each push.
    /// </summary>
    internal static string ResolveWipBaseRevision(string? pushBeforeSha)
    {
        var sha = pushBeforeSha?.Trim();
        if (string.IsNullOrEmpty(sha) || sha.Length < 7 || !sha.All(Uri.IsHexDigit) || sha.All(c => c == '0'))
        {
            return WipFallbackRange;
        }

        return sha;
    }

    /// <summary>
    /// Returns the bot's previous WIP announcement on the issue, if any. Callers update it in place
    /// rather than posting a new comment: edits do not notify subscribers.
    /// </summary>
    private static async Task<IssueComment?> FindPreviousWipCommentAsync(
        IIssueCommentsClient issues,
        string owner,
        string repositoryName,
        int number)
    {
        var comments = await issues.GetAllForIssue(
            owner,
            repositoryName,
            number,
            new ApiOptions { PageSize = 100 });
        return comments.LastOrDefault(comment => IsBotWipComment(comment.Body, comment.User?.Login));
    }

    internal static bool IsBotWipComment(string? body, string? authorLogin) =>
        body is not null
        && body.StartsWith(WipCommentPrefix, StringComparison.Ordinal)
        && string.Equals(authorLogin, NotifierLogin, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The link to announce: the configured one, or else that of the release this checkout just drafted.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// There is neither. A warning is not enough: the release runs of 7.0.0 to 7.2.0 notified nobody and stayed green.
    /// </exception>
    internal static string ResolveNotifyUrl(string? configuredUrl) =>
        (string.IsNullOrWhiteSpace(configuredUrl) ? ReadPublishedReleaseUrl() : configuredUrl)
        ?? throw new InvalidOperationException("Build__NotifyUrl is not set, so there is no link to post on the linked issues.");

    internal static string? ReadPublishedReleaseUrl()
    {
        if (!File.Exists(PyRevitPaths.GitHubReleaseUrlFile))
        {
            return null;
        }

        var url = File.ReadAllText(PyRevitPaths.GitHubReleaseUrlFile).Trim();
        return string.IsNullOrWhiteSpace(url) ? null : url;
    }

    private static async Task<IReadOnlyList<ChangeTicket>> CollectChangesAsync(IModuleContext context, IEnumerable<string> notified)
    {
        var result = await context.Git().Commands.Log(
            new GitLogOptions
            {
                Pretty = "format:%h %s%n%b%n/",
                Arguments = ["HEAD", .. notified.Select(revision => "^" + revision)],
            });

        return ParseTickets(result.StandardOutput);
    }

    internal static IReadOnlyList<ChangeTicket> ParseTickets(string gitLog)
    {
        var tickets = new List<ChangeTicket>();
        var lines = gitLog.Split('\n');
        var index = 0;
        while (index < lines.Length)
        {
            var line = lines[index];
            if (string.IsNullOrWhiteSpace(line))
            {
                index++;
                continue;
            }

            var parts = line.Split(' ', 2);
            if (parts.Length == 2)
            {
                foreach (var ticket in IssueReferenceHelper.ExtractIssueNumbers(parts[1]))
                {
                    tickets.Add(new ChangeTicket(ticket));
                }
            }

            index++;
            while (index < lines.Length && !lines[index].StartsWith("/", StringComparison.Ordinal))
            {
                index++;
            }

            if (index < lines.Length)
            {
                index++;
            }
        }

        return tickets;
    }

    internal sealed record ChangeTicket(string Ticket);
}
