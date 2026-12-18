using System.Globalization;
using System.Text;
using Archer.MissionControl.Domain;

namespace Archer.MissionControl.Services;

/// <summary>
/// Deterministic, no-AI briefing from locally observed Archer data only.
/// Never fabricates sales or customer metrics. Alerts are previews, not deliveries.
/// </summary>
public sealed class BusinessBriefingComposer(JsonFileStore store, ApiUsageLedger usage)
{
    public sealed record AlertPreview(
        string Id, string Priority, string Title, string Detail, string Source,
        string RecommendedDelivery, string Reason, bool DuringQuietHours);

    public sealed record BriefingPreview(
        DateTimeOffset GeneratedAtUtc,
        string LocalDateTime,
        string TimeZoneId,
        bool QuietHoursNow,
        string DeliveryStatus,
        string BriefingText,
        object Metrics,
        IReadOnlyList<AlertPreview> Alerts);

    private static readonly HashSet<string> AllowedTimeZones =
    [
        "America/Chicago", "America/New_York", "America/Denver",
        "America/Los_Angeles", "America/Phoenix", "UTC"
    ];

    public static void ValidatePreferences(BriefingPreferences p)
    {
        if (!AllowedTimeZones.Contains(p.TimeZoneId) ||
            p.DailyHourLocal is < 0 or > 23 ||
            p.QuietStartHourLocal is < 0 or > 23 ||
            p.QuietEndHourLocal is < 0 or > 23)
            throw new ArgumentException(
                "Select a supported timezone and hours from 00 through 23.");
    }

    public static IReadOnlyList<string> SupportedTimeZones =>
        AllowedTimeZones.OrderBy(x => x, StringComparer.Ordinal).ToArray();

    private static bool DuringQuietHours(BriefingPreferences prefs, int hour)
    {
        var from = prefs.QuietStartHourLocal;
        var until = prefs.QuietEndHourLocal;
        if (from == until) return false; // Same start/end disables quiet hours.
        return from < until
            ? hour >= from && hour < until
            : hour >= from || hour < until;
    }

    private static string RecommendedChannel(string priority, bool quiet, BriefingPreferences prefs)
    {
        // Advisory only. The app has no delivery integration.
        if (priority == "Critical")
        {
            if (quiet && !prefs.CriticalOverrideQuietHours)
                return "Hold call during quiet hours; dashboard review";
            return "Urgent call after verified provider setup";
        }
        if (priority == "Attention")
            return quiet ? "Next daily briefing after quiet hours" : "Text after provider setup";
        return "Next daily briefing";
    }

    public async Task<BriefingPreview> BuildAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var state = await store.ReadAsync(x => x, ct);
        var prefs = state.BriefingPreferences ?? new BriefingPreferences();
        ValidatePreferences(prefs);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(prefs.TimeZoneId);
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var quiet = DuringQuietHours(prefs, local.Hour);
        var cutoff = now.AddHours(-24);
        var totals = await usage.BriefingTotalsAsync(now, ct);
        var funding = await usage.FundingStatusAsync(ct);
        var month = RevenueFundingPolicy.Month(now);
        var recordedCash = state.BusinessWorkspace.CashEntries.Where(e => e.Date.StartsWith(month + "-", StringComparison.Ordinal) &&
            string.CompareOrdinal(e.Date, now.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) <= 0).ToArray();
        var revenue = recordedCash.Where(e => e.Kind == "Revenue").Sum(e => e.AmountUsd);
        var expenses = recordedCash.Where(e => e.Kind == "Expense").Sum(e => e.AmountUsd);
        var drafts = state.Missions.Where(m => m.SocialAccountId != null && m.Status == "Completed")
            .SelectMany(m => m.Artifacts.Select(a => (MissionId: m.Id, ArtifactId: a.Id))).ToArray();
        var waiting = drafts.Count(d => !state.BusinessWorkspace.MediaReviews.Any(r => r.MissionId == d.MissionId && r.ArtifactId == d.ArtifactId));

        var enabled = state.WebsiteMonitors.Where(x => x.Enabled).ToArray();
        // A historical "Down" state is not proof of a current outage after the
        // local Archer process was closed. Treat checks older than 20m as stale.
        var fresh = enabled.Where(x => x.LastCheckedAtUtc is { } checkedAt &&
            checkedAt >= now.AddMinutes(-20) && checkedAt <= now).ToArray();
        var up = fresh.Count(x => x.Status == "Up");
        var degraded = fresh.Count(x => x.Status == "Degraded");
        var down = fresh.Count(x => x.Status == "Down");
        var never = enabled.Count(x => !x.LastCheckedAtUtc.HasValue);
        var stale = enabled.Length - fresh.Length - never;
        var outages24 = state.WebsiteIncidents.Count(i =>
            i.Kind == "Outage" && i.OccurredAtUtc >= cutoff && i.OccurredAtUtc <= now);
        var recovered24 = state.WebsiteIncidents.Count(i =>
            i.Kind == "Recovered" && i.OccurredAtUtc >= cutoff && i.OccurredAtUtc <= now);
        var failedTasks = state.Missions.SelectMany(x => x.Tasks).Count(x => x.Status == "Failed");
        var completed24 = state.Missions.SelectMany(x => x.Tasks).Count(x =>
            x.Status == "Completed" && x.CompletedAtUtc is { } finished &&
            finished >= cutoff && finished <= now);
        var activeMissions = state.Missions.Count(x => x.Status is "Running" or "Ready");

        var alerts = new List<AlertPreview>();
        foreach (var site in fresh.Where(x => x.Status is "Down" or "Degraded").Take(10))
        {
            var critical = site.Status == "Down";
            var priority = critical ? "Critical" : "Attention";
            alerts.Add(new AlertPreview(site.Id.ToString(), priority,
                $"{site.Name}: {site.Status.ToLowerInvariant()}",
                $"Last checked: {(site.LastCheckedAtUtc?.ToString("u") ?? "never")}. " +
                $"Failed checks: {site.ConsecutiveFailures}; " +
                $"HTTP: {(site.LastHttpStatus?.ToString(CultureInfo.InvariantCulture) ?? "unavailable")}.",
                "Website HTTPS check", RecommendedChannel(priority, quiet, prefs),
                critical
                    ? "Three failed reachability checks; verify a real outage before calling."
                    : "One or two failed checks; avoid treating a transient failure as an outage.",
                quiet));
        }

        foreach (var item in state.Missions.SelectMany(m =>
                     m.Tasks.Where(t => t.Status == "Failed")
                         .Select(t => (Mission: m, Task: t))).Take(10))
        {
            alerts.Add(new AlertPreview(item.Task.Id.ToString(), "Attention",
                $"Mission task failed: {item.Task.Title}",
                $"Mission: {item.Mission.Title}. Review the task before retrying.",
                "Local mission task", RecommendedChannel("Attention", quiet, prefs),
                "A failed task requires review; it is not automatically a business emergency.",
                quiet));
        }

        var unacknowledged = state.WebsiteIncidents
            .Where(i => i.AcknowledgedAtUtc is null).Take(15).ToArray();

        // Include recovered, unacknowledged items without inventing current outages.
        foreach (var item in unacknowledged.Where(x => x.Kind == "Recovered").Take(5))
        {
            alerts.Add(new AlertPreview(item.Id.ToString(), "Information",
                $"Recovered: {item.WebsiteName}",
                item.Message, "Website incident",
                RecommendedChannel("Information", quiet, prefs),
                "The website responded again; informational only.", quiet));
        }

        // Short, copyable briefing for a future consent-based SMS/voice integration.
        var body = new StringBuilder();
        body.AppendLine($"Archer briefing — {local:ddd, MMM d yyyy h:mm tt} ({prefs.TimeZoneId})");
        body.AppendLine("Window: last 24 hours unless noted.");
        body.AppendLine(CompanionBridge.WorkSummary(state));
        body.AppendLine("AI cost (local estimate): $" + totals.EstimatedCostLast24HoursUsd.ToString("0.0000", CultureInfo.InvariantCulture) +
            " in 24h; $" + funding.AvailableUsd.ToString("0.0000", CultureInfo.InvariantCulture) +
            " available under current safeguards. Review Work and Inbox for decisions.");
        body.AppendLine($"Missions: {activeMissions} active/ready; {completed24} tasks completed; {failedTasks} currently failed.");
        body.AppendLine($"Websites: {enabled.Length} enabled; {up} up, {degraded} degraded, {down} down based on checks in last 20m; {stale} stale, {never} never checked.");
        body.AppendLine($"Availability incidents: {outages24} outages and {recovered24} recoveries recorded.");
        body.AppendLine("AI cost: $" +
            totals.EstimatedCostLast24HoursUsd.ToString("0.0000", CultureInfo.InvariantCulture) +
            " estimated in 24h; $" +
            totals.EstimatedCostMonthUsd.ToString("0.0000", CultureInfo.InvariantCulture) +
            $" month-to-date (UTC); {totals.UnpricedRequestsLast24Hours} unpriced requests in 24h.");
        body.AppendLine($"Spending: {funding.Status}. ${funding.CountedUsd:0.0000} counted/reserved of ${funding.EffectiveCapUsd:0.00}; ${funding.AvailableUsd:0.0000} remains. No automatic limit increases.");
        body.AppendLine(funding.OverallCostCeilingUsd is { } overall
            ? $"Overall costs: ${funding.OverallCommittedUsd:0.00} committed of ${overall:0.00}; ${funding.OverallRemainingUsd:0.00} headroom. Owner-attested non-AI bills plus counted/reserved AI estimates; not a provider balance."
            : "Overall cost ceiling: no current confirmed ceiling. Non-AI obligations require owner reporting.");
        body.AppendLine(recordedCash.Length == 0 ? "Cash records: none this month (revenue and profit unknown)." :
            $"Owner-recorded cash this month: revenue ${revenue:0.00}, expenses ${expenses:0.00}, net ${revenue-expenses:0.00}; not accounting profit or verified provider data.");
        body.AppendLine($"Media: {state.BusinessWorkspace.SocialAccounts.Count} planned accounts; {drafts.Length} completed text packets, {waiting} awaiting review. No publishing or analytics integration.");
        body.AppendLine($"Recurring research: {state.ResearchSchedules.Count(x => x.Enabled)} armed of {state.ResearchSchedules.Count} prepared.");
        var sprint = state.BusinessWorkspace.RevenueSprints.FirstOrDefault();
        if (sprint is not null)
        {
            var project = state.Projects.FirstOrDefault(p => p.Id == sprint.ProjectId);
            var objective = project?.Objectives.FirstOrDefault(o => o.Id == sprint.ObjectiveId);
            var research = state.Missions.FirstOrDefault(m => m.Id == sprint.ResearchMissionId);
            var recorded = FirstRevenueSprintPolicy.RecordedRevenue(state, sprint, now);
            body.AppendLine($"First-dollar target: {sprint.Deadline} UTC; development {objective?.PlanningState ?? "missing"}; market research {research?.Status ?? "missing"}. " +
                (recorded.HasValue ? $"Owner-recorded GeoShift receipts ${recorded.Value:0.00}; not verified settlement." : "No sprint revenue recorded."));
        }
        body.AppendLine("Revenue / payments / conversions: Not connected to live providers. Social platform analytics also not connected.");
        if (alerts.Count > 0)
        {
            body.AppendLine($"Attention: {alerts.Count} active/recorded item(s).");
            foreach (var alert in alerts.Take(3))
                body.AppendLine($"- {alert.Priority}: {alert.Title}.");
        }
        else
            body.AppendLine("No current alerts from connected local sources.");
        body.Append("PREVIEW ONLY. This preview is not sent. Separately opted-in Twilio delivery may be active while Archer runs.");

        return new BriefingPreview(now,
            local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            prefs.TimeZoneId, quiet, "preview_only",
            body.ToString(),
            new
            {
                missions = new { active = activeMissions, tasksCompleted24Hours = completed24, failedTasks },
                websites = new
                {
                    configured = state.WebsiteMonitors.Count, enabled = enabled.Length,
                    up, degraded, down, staleChecked = stale, neverChecked = never,
                    outagesRecorded24Hours = outages24, recoveriesRecorded24Hours = recovered24
                },
                usage = totals,
                funding,
                recordedCash = new { records = recordedCash.Length, revenue = recordedCash.Length > 0 ? (decimal?)revenue : null, expenses = recordedCash.Length > 0 ? (decimal?)expenses : null },
                media = new { accountPlans = state.BusinessWorkspace.SocialAccounts.Count, drafts = drafts.Length, awaitingReview = waiting },
                revenueAvailable = false,
                paymentMetricsAvailable = false,
                customerMetricsAvailable = false,
                deliveryConnected = false
            }, alerts);
    }
}

