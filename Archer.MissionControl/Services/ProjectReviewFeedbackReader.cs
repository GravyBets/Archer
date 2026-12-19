using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Archer.MissionControl.Domain;

namespace Archer.MissionControl.Services;

/// <summary>
/// Read-only owner review inbox for an exact, previously recorded Archer draft.
/// GitHub comments are untrusted data. This service never delegates work,
/// revises source, posts a reply, or treats a comment as coding authorization.
/// </summary>
public sealed class ProjectReviewFeedbackReader(HttpClient client)
{
    public sealed record ReviewFeedback(
        string Status, long? CommentId, string? Author, string? Body,
        string? Url, string? HeadSha, string Detail);

    public static bool IsOwnerReviewComment(JsonElement comment, string repoOwner,
        DateTimeOffset publishedAt)
    {
        if (comment.ValueKind != JsonValueKind.Object ||
            !comment.TryGetProperty("id", out var id) || !id.TryGetInt64(out var number) || number <= 0 ||
            !comment.TryGetProperty("user", out var user) || user.ValueKind != JsonValueKind.Object ||
            !user.TryGetProperty("login", out var login) ||
            !string.Equals(login.GetString(), repoOwner, StringComparison.OrdinalIgnoreCase) ||
            !comment.TryGetProperty("author_association", out var association) ||
            association.GetString() != "OWNER" ||
            !comment.TryGetProperty("created_at", out var created) ||
            !DateTimeOffset.TryParse(created.GetString(), out var timestamp) ||
            timestamp < publishedAt ||
            !comment.TryGetProperty("body", out var body) ||
            body.GetString() is not { Length: >= 20 and <= 3000 } text ||
            !Regex.IsMatch(text, @"^\s*Archer[,!:]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(100)))
            return false;
        return Regex.IsMatch(text[..Math.Min(250, text.Length)],
            @"\b(revise|revision|changes?|corrections?|fix|feedback)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    }

    public async Task<ReviewFeedback> LatestAsync(ManagedProject project, DevelopmentBatch batch,
        CancellationToken ct)
    {
        if (!ProjectPolicy.ValidRepository(project.Repository) ||
            SelfDevelopmentPolicy.IsSelf(project.Repository) ||
            batch.ProjectId != project.Id || !batch.Cumulative ||
            batch.Armed || batch.Tasks.Count == 0 ||
            batch.Tasks.Any(t => t.Status != "Verified") ||
            batch.WorkspacePullRequestNumber is not > 0 ||
            batch.WorkspaceBranch is not { } branch ||
            !Regex.IsMatch(branch, @"^archer/draft-[a-f0-9]{12}$") ||
            !Regex.IsMatch(batch.WorkspaceHeadSha ?? "", @"^[a-fA-F0-9]{40}$") ||
            batch.WorkspaceBaseBranch is null ||
            batch.Tasks.Last().Proposal is not { } proposal ||
            proposal.PublishedHeadSha != batch.WorkspaceHeadSha ||
            proposal.PullRequestNumber != batch.WorkspacePullRequestNumber ||
            proposal.BranchName != branch)
            return new("unavailable", null, null, null, null, null,
                "No completed, recorded Archer draft can receive review feedback.");

        var parts = project.Repository.Split('/');
        using var pr = await ReadAsync(project, "/pulls/" + batch.WorkspacePullRequestNumber, ct);
        var root = pr.RootElement;
        if (root.GetProperty("state").GetString() != "open" ||
            root.GetProperty("draft").ValueKind != JsonValueKind.True ||
            root.GetProperty("head").GetProperty("sha").GetString() != batch.WorkspaceHeadSha ||
            root.GetProperty("head").GetProperty("ref").GetString() != branch ||
            !string.Equals(root.GetProperty("head").GetProperty("repo").GetProperty("full_name").GetString(),
                project.Repository, StringComparison.OrdinalIgnoreCase) ||
            root.GetProperty("base").GetProperty("ref").GetString() != batch.WorkspaceBaseBranch)
            return new("changed", null, null, null, null, null,
                "The PR is no longer the same open, draft, immutable-head workspace. Nothing was queued.");

        // Exactly the PR's own issue discussion. No repository-wide comment
        // searches, no arbitrary URLs and no imported phone/model instructions.
        using var comments = await ReadAsync(project,
            "/issues/" + batch.WorkspacePullRequestNumber + "/comments?per_page=100", ct);
        var postedAt = batch.Tasks.FirstOrDefault(t => t.SubmittedAtUtc is not null)?
            .SubmittedAtUtc ?? batch.CreatedAtUtc;
        var matches = comments.RootElement.EnumerateArray()
            .Where(c => IsOwnerReviewComment(c, parts[0], postedAt))
            .OrderByDescending(c => c.GetProperty("created_at").GetString())
            .ThenByDescending(c => c.GetProperty("id").GetInt64()).ToArray();
        if (matches.Length == 0)
            return new("none", null, null, null, null, batch.WorkspaceHeadSha,
                "No owner-authored Archer revision request was found on this draft.");
        var latest = matches[0];
        var body = latest.GetProperty("body").GetString()!;
        var id = latest.GetProperty("id").GetInt64();
        return new("review-requested", id, parts[0], body,
            "https://github.com/" + project.Repository + "/pull/" + batch.WorkspacePullRequestNumber +
            "#issuecomment-" + id, batch.WorkspaceHeadSha,
            "Owner revision feedback detected. This is read-only; Archer has not revised the code or started paid work.");
    }

    private async Task<JsonDocument> ReadAsync(ManagedProject project, string path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            "https://api.github.com/repos/" + project.Repository + path);
        request.Headers.UserAgent.ParseAdd("Archer-Draft-Review/1.0");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        var token = await ProjectGitHubCredentials.ScopedReadAsync(project.Repository, ct);
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("Scoped GitHub read credentials are missing.");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("GitHub draft review lookup failed (HTTP " + (int)response.StatusCode + ").");
        var text = await response.Content.ReadAsStringAsync(ct);
        if (text.Length > 100_000) throw new InvalidOperationException("Review response exceeds the bounded limit.");
        return JsonDocument.Parse(text);
    }
}

