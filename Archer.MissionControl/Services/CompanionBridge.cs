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

    public static object Overview(ArcherState s) => new
    {
        conversation = s.Conversation.TakeLast(50).Select(c => new { c.Id, c.Role, c.Content, c.CreatedAtUtc }).ToArray(),
        assignments = s.Projects.SelectMany(p => p.Objectives.TakeLast(10).Select(o =>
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
                reviewUrl = status == "ready for review" ? VerifiedReviewUrl(p, o, related) : null,
                inspectionUrl = status == "needs attention" ? BlockedInspectionUrl(p, o, latest) : null
            };
        })).TakeLast(40).ToArray(),
        research = s.Missions.Where(m => m.Summary == "Owner-authorized conversational research").Take(20).Select(m => new { m.Id, m.Title, m.Status,
            findings = m.Artifacts.LastOrDefault()?.Content is { } content ? content[..Math.Min(content.Length, 6000)] : null }).ToArray(),
        alerts = s.Notifications.Take(20).Select(n => new { n.Id, n.Title, n.Summary, n.Priority, n.ReadAtUtc }).ToArray(),
        overnightSummary = ConversationOperatorControls.OvernightReport(s, DateTimeOffset.UtcNow)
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
