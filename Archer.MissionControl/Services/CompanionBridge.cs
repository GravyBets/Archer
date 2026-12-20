using System.Net;
using Microsoft.AspNetCore.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Archer.MissionControl.Domain;

namespace Archer.MissionControl.Services;

public static class CompanionBridge
{
    public const int DailyMessages = 40;
    public sealed record MessageRequest(Guid RequestId, string? Message, bool VoiceMode = false);
    public sealed record MessageResult(string Status, string? Answer);
    public sealed record ReceiptRequest(Guid RequestId);
    public sealed record AcknowledgeRequest(Guid NotificationId, bool Confirm);
    public static MessageResult Receipt(ArcherState s, Guid id) => s.CompanionReceipts.SingleOrDefault(x => x.Id == id) is { } saved
        ? new(saved.Status, saved.Answer) : new("Not found", null);
    public static bool Authorized(HttpContext context)
    {
        var configured = Environment.GetEnvironmentVariable("ARCHER_COMPANION_BRIDGE_KEY");
        if (!ValidKey(configured) || context.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip) ||
            context.Request.Headers.ContainsKey("Origin") || context.Request.Headers.ContainsKey("Forwarded") ||
            context.Request.Headers.ContainsKey("X-Forwarded-For") ||
            context.Request.Headers["X-Archer-Bridge"] is not { Count: 1 } header || !ValidKey(header[0]))
            return false;
        return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(configured!), Convert.FromHexString(header[0]!));
    }
    public static bool ValidKey(string? text) => text is { Length: 64 } && Regex.IsMatch(text, "^[a-fA-F0-9]{64}$");
    public static string Digest(MessageRequest request) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes((request.VoiceMode ? "voice\n" : "text\n") + request.Message)));
    // Only a registered project, previously recorded numeric PR identity and
    // verified, disarmed task set may yield a read-only review link. Never
    // accept a URL from a model, phone client or untrusted repository text.
    public static string? VerifiedReviewUrl(ManagedProject p, ProjectObjective o, IEnumerable<DevelopmentBatch> related)
    {
        if (!ProjectPolicy.ValidRepository(p.Repository) || SelfDevelopmentPolicy.IsSelf(p.Repository))
            return null;
        if (o.Continuous && o.PlanningState is "Planning" or "Reassessment queued" or "Batch created")
            return null;
        var batch = related.LastOrDefault();
        if (batch is null || batch.Armed || batch.DeliverableStatus != "Evidence checked" ||
            batch.Tasks.Count == 0 || batch.Tasks.Any(t => t.Status != "Verified"))
            return null;
        var number = batch.WorkspacePullRequestNumber ??
            batch.Tasks.LastOrDefault()?.Proposal?.PullRequestNumber;
        if (number is not > 0)
            return null;
        // This is a recorded review location, not a fresh CI attestation.
        return "https://github.com/" + p.Repository + "/pull/" + number;
    }

    // A distinct inspection link does not imply review readiness or approval.
    public static string? BlockedInspectionUrl(ManagedProject p, ProjectObjective o, DevelopmentBatch? batch)
    {
        if (!ProjectPolicy.ValidRepository(p.Repository) || SelfDevelopmentPolicy.IsSelf(p.Repository) ||
            batch is null || batch.ProjectId != p.Id || batch.ObjectiveId != o.Id ||
            batch.Armed || batch.DeliverableStatus != "Missing evidence" ||
            batch.Tasks.Any(t => t.Status is "Editing" or "Publishing" or "Testing"))
            return null;
        var proposal = batch.Tasks.LastOrDefault(t => t.Proposal?.PullRequestNumber is > 0)?.Proposal;
        if (proposal is null || !string.Equals(proposal.Repository, p.Repository, StringComparison.OrdinalIgnoreCase) ||
            (batch.WorkspacePullRequestNumber is > 0 && batch.WorkspacePullRequestNumber != proposal.PullRequestNumber))
            return null;
        return "https://github.com/" + p.Repository + "/pull/" + proposal.PullRequestNumber;
    }

    // Separate opt-in; an existing chat credential never gains review permissions.
    public static bool ReviewsEnabled => Environment.GetEnvironmentVariable("ARCHER_COMPANION_REVIEW_ENABLED") == "true";
    public sealed record ReviewRequest(Guid ProjectId, Guid ObjectiveId, Guid BatchId, string? ExpectedHeadSha, bool Confirm);
    public sealed record ReviewCandidate(Guid ProjectId, Guid ObjectiveId, Guid BatchId, string HeadSha, int PullRequestNumber);

    public static ReviewCandidate? Reviewable(ArcherState state, ManagedProject project, ProjectObjective objective)
    {
        if (SelfDevelopmentPolicy.IsSelf(project.Repository))
        {
            // Phone approval is owner acceptance only. Require the same protected
            // candidate as desktop, plus no other active batch for the objective.
            var batches = state.DevelopmentBatches.Where(b => b.ProjectId == project.Id && b.ObjectiveId == objective.Id).ToArray();
            if (project.Paused || !ProjectPolicy.ObjectiveReady(project, objective) ||
                objective.AcceptedAtUtc is not null ||
                ConversationAssignments.PlainStatus(objective, batches) != "ready for review" ||
                batches.Any(b => b.Armed || b.Tasks.Any(t => t.Status is "Editing" or "Publishing" or "Testing")) ||
                batches.LastOrDefault() is not { } selfBatch ||
                SelfDevelopmentReview.TryCandidate(project, selfBatch) is not { } candidate)
                return null;
            return new(project.Id, objective.Id, selfBatch.Id, candidate.HeadSha, candidate.PullRequestNumber);
        }
        var profile = GeoShiftConversationSetup.Profile();
        if (!GeoShiftConversationSetup.IsGeoShift(project) || project.Paused ||
            project.WorkflowFile != profile.WorkflowFile || project.VerificationJob != profile.VerificationJob ||
            !project.RequiredSteps.SequenceEqual(profile.RequiredSteps!) ||
            !ProjectPolicy.ObjectiveReady(project, objective) ||
            objective.PlanningState is "Planning" or "Delegated" or "Reassessment queued")
            return null;
        var related = state.DevelopmentBatches.Where(b => b.ProjectId == project.Id && b.ObjectiveId == objective.Id).ToArray();
        var batch = related.LastOrDefault();
        if (batch is null || !batch.Cumulative || related.Any(b => b.Armed ||
            b.Tasks.Any(t => t.Status is "Editing" or "Publishing" or "Testing")) ||
            ConversationAssignments.PlainStatus(objective, related) != "ready for review" ||
            VerifiedReviewUrl(project, objective, related) is null ||
            !SandboxPolicy.IsHead(batch.WorkspaceHeadSha) || batch.WorkspacePullRequestNumber is not > 0 ||
            batch.WorkspaceBaseBranch != "master" || batch.WorkspaceBranch?.StartsWith("archer/draft-", StringComparison.Ordinal) != true)
            return null;
        var last = batch.Tasks.Last().Proposal;
        if (last is null || !last.WorkspaceDraft || last.Repository != project.Repository ||
            last.BaseBranch != batch.WorkspaceBaseBranch || last.BranchName != batch.WorkspaceBranch ||
            last.PullRequestNumber != batch.WorkspacePullRequestNumber || last.PublishedHeadSha != batch.WorkspaceHeadSha)
            return null;
        if (project.RequireSandbox && (batch.Tasks.Last().Sandbox is not { Status: "Passed" } evidence ||
            evidence.HeadSha != batch.WorkspaceHeadSha || evidence.ImageId != SandboxPolicy.ImageFor(project))) return null;
        return new(project.Id, objective.Id, batch.Id, batch.WorkspaceHeadSha!, batch.WorkspacePullRequestNumber.Value);
    }

    public static bool Matches(ReviewCandidate? candidate, ReviewRequest request) =>
        candidate is not null && request.Confirm && candidate.ProjectId == request.ProjectId &&
        candidate.ObjectiveId == request.ObjectiveId && candidate.BatchId == request.BatchId &&
        candidate.HeadSha == request.ExpectedHeadSha;

    public static bool AcceptReview(ArcherState state, ManagedProject original, ReviewRequest request, DateTimeOffset now, SelfDevelopmentReview.Candidate? verifiedSelf = null)
    {
        var project = state.Projects.SingleOrDefault(p => p.Id == request.ProjectId);
        var objective = project?.Objectives.SingleOrDefault(o => o.Id == request.ObjectiveId);
        if (project is null || objective is null || !ProjectPolicy.SamePlanningScope(project, original) ||
            !Matches(Reviewable(state, project, objective), request)) return false;
        if (SelfDevelopmentPolicy.IsSelf(project.Repository))
        {
            var batch = state.DevelopmentBatches.SingleOrDefault(b => b.Id == request.BatchId);
            var current = batch is null ? null : SelfDevelopmentReview.TryCandidate(project, batch);
            if (verifiedSelf is null || current is null || current.HeadSha != verifiedSelf.HeadSha ||
                current.BaselineSha != verifiedSelf.BaselineSha || current.PullRequestNumber != verifiedSelf.PullRequestNumber ||
                !current.Files.SequenceEqual(verifiedSelf.Files))
                return false;
        }
        objective.DelegatedUntilUtc = null;
        objective.AcceptedAtUtc = now;
        if (objective.Continuous) objective.PlanningState = "Owner accepted";
        ProjectPolicy.AddMemory(project, "Owner acceptance", objective.Description + " — accepted by owner from Pocket; no merge or deployment.", true);
        SyncWorkNotices(state, now);
        return true;
    }

    public sealed record WorkNotice(ManagedProject Project, ProjectObjective Objective, string Key, string Status);

    public static IReadOnlyList<WorkNotice> CurrentWorkNotices(ArcherState state)
    {
        var notices = new List<WorkNotice>();
        foreach (var project in state.Projects)
        foreach (var objective in project.Objectives.Where(o => o.AcceptedAtUtc is null))
        {
            var related = state.DevelopmentBatches.Where(b => b.ProjectId == project.Id && b.ObjectiveId == objective.Id).ToArray();
            var latest = related.LastOrDefault();
            var status = ConversationAssignments.PlainStatus(objective, related);
            if (status is not ("ready for review" or "needs attention") || latest?.Armed == true) continue;
            var identity = latest is null ? "planning" : latest.Id.ToString("N") +
                ":" + (SandboxPolicy.IsHead(latest.WorkspaceHeadSha) ? latest.WorkspaceHeadSha : "unpublished");
            notices.Add(new(project, objective, "work:" + objective.Id.ToString("N") + ":" +
                (status == "ready for review" ? "review" : "blocked") + ":" + identity, status));
        }
        return notices;
    }

    public static bool WorkNoticesNeedSync(ArcherState state)
    {
        var notices = CurrentWorkNotices(state);
        var keys = notices.Select(n => n.Key).ToHashSet(StringComparer.Ordinal);
        return notices.Any(n => n.Objective.LastOwnerNoticeKey != n.Key) ||
            state.Notifications.Any(n => n.Category == "Development" && n.SourceKey.StartsWith("work:", StringComparison.Ordinal) &&
                n.ResolvedAtUtc is null && !keys.Contains(n.SourceKey));
    }

    public static void SyncWorkNotices(ArcherState state, DateTimeOffset now)
    {
        var notices = CurrentWorkNotices(state);
        var keys = notices.Select(n => n.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var prior in state.Notifications.Where(n => n.Category == "Development" &&
            n.SourceKey.StartsWith("work:", StringComparison.Ordinal) && n.ResolvedAtUtc is null && !keys.Contains(n.SourceKey)))
            prior.ResolvedAtUtc = now;
        foreach (var notice in notices)
        {
            if (notice.Objective.LastOwnerNoticeKey == notice.Key) continue;
            notice.Objective.LastOwnerNoticeKey = notice.Key;
            var existing = state.Notifications.FirstOrDefault(n => n.SourceKey == notice.Key);
            if (existing is not null) continue;
            var title = notice.Status == "ready for review" ? "Draft ready for review" : "Assignment needs attention";
            var project = notice.Project.Name;
            var detail = notice.Objective.Description;
            state.Notifications.Add(new OperatorNotification
            {
                SourceKey = notice.Key, Category = "Development", Priority = "Attention",
                Title = title,
                Summary = (project + ": " + detail)[..Math.Min(project.Length + 2 + detail.Length, 240)] +
                    ". Open Work to review recorded evidence; nothing was merged or deployed.",
                OccurredAtUtc = now
            });
        }
    }

    public static string WorkSummary(ArcherState state)
    {
        var notices = CurrentWorkNotices(state);
        var active = state.Projects.SelectMany(p => p.Objectives.Where(o => o.AcceptedAtUtc is null)
            .Select(o => ConversationAssignments.PlainStatus(o, state.DevelopmentBatches.Where(b => b.ProjectId == p.Id && b.ObjectiveId == o.Id))))
            .Count(x => x is "planning" or "queued" or "working" or "checking work" or "reassessing" or "checking PR description");
        return $"Development: {notices.Count(n => n.Status == "ready for review")} ready for review; " +
            $"{active} active or queued; {notices.Count(n => n.Status == "needs attention")} need attention.";
    }

    public static object Overview(ArcherState s, OwnerToday.Snapshot? today = null) => new
    {
        today = today ?? OwnerToday.Build(s, DateTimeOffset.UtcNow),
        reviewEnabled = ReviewsEnabled,
        projects = s.Projects.Select(p => new { p.Name, p.Paused }).Take(50).ToArray(),
        conversation = s.Conversation.TakeLast(50).Select(c => new { c.Id, c.Role, c.Content, c.CreatedAtUtc }).ToArray(),
        assignments = s.Projects.SelectMany(p => p.Objectives.Where(o => o.AcceptedAtUtc is null)
            .Concat(p.Objectives.Where(o => o.AcceptedAtUtc is not null).TakeLast(25)).Select(o =>
        {
            var related = s.DevelopmentBatches.Where(b => b.ProjectId == p.Id && b.ObjectiveId == o.Id).ToArray();
            var latest = related.LastOrDefault();
            var status = ConversationAssignments.PlainStatus(o, related);
            return new
            {
                o.Id, project = p.Name, title = o.Description, status,
                verifiedTasks = latest?.Tasks.Count(t => t.Status == "Verified") ?? 0,
                totalTasks = latest?.Tasks.Count ?? 0,
                deliverableStatus = latest?.DeliverableStatus,
                deliverableDetail = latest?.DeliverableDetail is { } detail
                    ? detail[..Math.Min(detail.Length, 800)] : null,
                reviewCandidate = ReviewsEnabled ? Reviewable(s, p, o) : null,
                reviewUrl = status == "ready for review" ?
                    (SelfDevelopmentPolicy.IsSelf(p.Repository)
                        ? latest is null ? null : SelfDevelopmentReview.TryCandidate(p, latest)?.PullRequestUrl
                        : VerifiedReviewUrl(p, o, related)) : null,
                inspectionUrl = status == "needs attention" ? BlockedInspectionUrl(p, o, latest) : null
            };
        })).OrderBy(a => a.status == "accepted").Take(100).ToArray(),
        research = s.Missions.Where(m => m.Summary == "Owner-authorized conversational research").Take(20).Select(m => new { m.Id, m.Title, m.Status,
            completed = m.Tasks.Count > 0 && m.Tasks.All(t => t.Status == "Completed"),
            findings = m.Artifacts.LastOrDefault()?.Content is { } content ? content[..Math.Min(content.Length, 6000)] : null }).ToArray(),
        alerts = s.Notifications.OrderByDescending(n => n.ResolvedAtUtc is null && n.AcknowledgedAtUtc is null && n.Priority != "Information")
            .ThenByDescending(n => n.OccurredAtUtc).Take(100)
            .Select(n => new { n.Id, n.Title, n.Summary, n.Priority, n.ReadAtUtc, n.OccurredAtUtc, n.ResolvedAtUtc, n.AcknowledgedAtUtc,
                objectiveId = CurrentWorkNotices(s).FirstOrDefault(w => w.Key == n.SourceKey)?.Objective.Id }).ToArray(),
        overnightSummary = ConversationOperatorControls.OvernightReport(s, DateTimeOffset.UtcNow),
        workSummary = WorkSummary(s),
        latestDailyReport = s.BusinessWorkspace.DailyReports.OrderByDescending(r => r.GeneratedAtUtc).Take(1)
            .Select(r => new { r.LocalDay, r.GeneratedAtUtc, text = r.Text[..Math.Min(r.Text.Length, 6000)] }).FirstOrDefault()
    };

    // Durably reserve the exact owner request before any external call. A
    // lost response or restart must not buy another model response silently.
    public static (bool Begin, MessageResult Result) Reserve(ArcherState s, MessageRequest request, DateTimeOffset now)
    {
        var previous = s.CompanionReceipts.SingleOrDefault(x => x.Id == request.RequestId);
        if (previous is not null)
            return (false, previous.Digest == Digest(request)
                ? new(previous.Status, previous.Answer) : new("Conflict", null));
        s.CompanionReceipts.RemoveAll(x => x.CreatedAtUtc < now.AddDays(-30) && x.Status != "Pending");
        if (s.CompanionReceipts.Count >= 2000 || s.CompanionReceipts.Count(x => x.CreatedAtUtc >= now.AddDays(-1)) >= DailyMessages)
            return (false, new("Limit reached", null));
        s.CompanionReceipts.Add(new CompanionReceipt { Id = request.RequestId, Digest = Digest(request), CreatedAtUtc = now });
        return (true, new("Pending", null));
    }
    public static MessageResult Complete(ArcherState s, MessageRequest request, string answer)
    {
        var receipt = s.CompanionReceipts.Single(x => x.Id == request.RequestId);
        if (receipt.Status != "Pending") return new(receipt.Status, receipt.Answer);
        s.Conversation.Add(new ConversationEntry { Role = "user", Content = request.Message! });
        s.Conversation.Add(new ConversationEntry { Role = "assistant", Content = answer });
        if (s.Conversation.Count > 100) s.Conversation.RemoveRange(0, s.Conversation.Count - 100);
        receipt.Status = "Completed"; receipt.Answer = answer;
        return new(receipt.Status, receipt.Answer);
    }
}


