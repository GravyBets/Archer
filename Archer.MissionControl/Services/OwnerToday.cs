using Archer.MissionControl.Domain;

namespace Archer.MissionControl.Services;

/// <summary>Read-only owner digest. No model call, queue mutation, payment, or retry.</summary>
public static class OwnerToday
{
    public sealed record WorkItem(Guid Id, string Project, string Title, string Status,
        int Verified, int Total, string Destination, int Priority, Guid? ProjectId = null);
    public sealed record Snapshot(DateTimeOffset AsOfUtc, int ResearchCompleted24Hours, int ActiveCount,
        int QueuedCount, int ReviewCount, int BlockedCount, int SavedCount, int AlertCount,
        int UnresolvedMessages, decimal? EstimatedAi24HoursUsd, int? UnpricedAi24Hours,
        string CashMonthUtc, decimal? RecordedRevenueUsd, decimal? RecordedExpensesUsd,
        WorkItem[] Active, WorkItem[] Decisions, WorkItem[] Backlog, string RecommendedAction);
    private static string Clip(string value, int length) => value.Length <= length ? value : value[..(length - 1)] + "…";

    public static Snapshot Build(ArcherState s, DateTimeOffset now, decimal? aiCost = null, int? unpriced = null)
    {
        now = now.ToUniversalTime();
        var work = new List<WorkItem>();
        foreach (var p in s.Projects)
        foreach (var o in p.Objectives.Where(o => o.AcceptedAtUtc is null))
        {
            var related = s.DevelopmentBatches.Where(b => b.ProjectId == p.Id && b.ObjectiveId == o.Id).ToArray();
            var latest = related.LastOrDefault();
            var status = ConversationAssignments.PlainStatus(o, related);
            // A local saved plan is not authorization. Expired or paused queued work
            // is reported as saved even if the persisted status has not reconciled yet.
            if (status == "queued" && (p.Paused ||
                (latest is null ? o.DelegatedUntilUtc <= now || o.DelegatedUntilUtc is null :
                    !latest.Armed || latest.ExpiresAtUtc <= now || latest.ExpiresAtUtc is null)))
                status = "awaiting approval";
            if ((status is "saved" or "queued") && !ProjectPolicy.ObjectiveReady(p, o)) status = status == "queued" ? "authorized; waiting for prerequisite" : "waiting for prerequisite";
            if (status == "saved" && p.Paused) status = "project paused";
            work.Add(new(o.Id, Clip(p.Name, 80), Clip(o.Description, 180), status,
                latest?.Tasks.Count(t => t.Status == "Verified") ?? 0, latest?.Tasks.Count ?? 0, "work", p.Priority, p.Id));
        }
        foreach (var m in s.Missions.Where(m => m.Tasks.Count > 0))
        {
            var total = m.Tasks.Count;
            var completed = m.Tasks.Count(t => t.Status == "Completed");
            if (completed == total) continue;
            var status = m.Tasks.Any(t => t.Status == "Failed") ? "needs attention" :
                m.Tasks.Any(t => t.Status == "Running") ? "working" :
                m.AutoRunEnabled && m.AutoRunTasksRemaining > 0 && m.Tasks.Any(t => t.Status == "Pending") ? "queued" :
                "awaiting approval";
            work.Add(new(m.Id, "Research", Clip(m.Title, 180), status, completed, total, "research", 3));
        }
        bool IsActive(WorkItem w) => w.Status is "working" or "planning" or "checking work" or "checking PR description" or "reassessing";
        bool IsReview(WorkItem w) => w.Status is "ready for review" or "CI passed; deliverables not yet confirmed";
        bool IsBlocked(WorkItem w) => w.Status == "needs attention";
        var active = work.Where(IsActive).ToArray();
        var queued = work.Where(w => w.Status == "queued").OrderByDescending(w => w.Priority).ToArray();
        var review = work.Where(IsReview).ToArray();
        var blocked = work.Where(IsBlocked).ToArray();
        var saved = work.Where(w => !IsActive(w) && w.Status != "queued" && !IsReview(w) && !IsBlocked(w))
            .OrderByDescending(w => w.Priority).ToArray();
        var alerts = s.Notifications.Count(n => n.ResolvedAtUtc is null && n.AcknowledgedAtUtc is null && n.Priority != "Information");
        // Never expose receipt identity, content, keys, or untrusted provider details.
        var unresolved = s.CompanionReceipts.Count(r => r.Status == "Pending" && r.CreatedAtUtc <= now.AddMinutes(-5));
        var month = now.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        var cash = s.BusinessWorkspace.CashEntries.Where(e => e.Date.StartsWith(month + "-", StringComparison.Ordinal) &&
            e.Kind is "Revenue" or "Expense").ToArray();
        var action = unresolved > 0 ? "Check an unresolved message before sending again." :
            review.Length > 0 ? "Review completed drafts before authorizing more work." :
            blocked.Length > 0 ? "Inspect blocked work; no automatic paid retry." :
            alerts > 0 ? "Read the outstanding inbox alerts." :
            active.Length > 0 || queued.Length > 0 ? "Check progress; authorized work can continue without your input." :
            saved.Length > 0 ? "Review saved assignments when ready to authorize another." :
            "No open assignments recorded. Give Archer a direction when ready.";
        return new(now,
            s.Missions.SelectMany(m => m.Tasks).Count(t => t.Status == "Completed" &&
                t.CompletedAtUtc >= now.AddHours(-24) && t.CompletedAtUtc <= now),
            active.Length, queued.Length, review.Length, blocked.Length, saved.Length, alerts, unresolved, aiCost, unpriced,
            month, cash.Any(e => e.Kind == "Revenue") ? cash.Where(e => e.Kind == "Revenue").Sum(e => e.AmountUsd) : null,
            cash.Any(e => e.Kind == "Expense") ? cash.Where(e => e.Kind == "Expense").Sum(e => e.AmountUsd) : null,
            active.OrderByDescending(w => w.Priority).Take(6).ToArray(),
            review.Concat(blocked).Take(6).ToArray(),
            queued.Concat(saved).Take(6).ToArray(), action);
    }
}
