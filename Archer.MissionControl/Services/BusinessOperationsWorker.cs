using System.Globalization;
using Archer.MissionControl.Domain;

namespace Archer.MissionControl.Services;

// Free, deterministic daily snapshots and cost alerts. No provider calls or
// automatic limit changes. Only the existing local inbox is written.
public static class BusinessOperationsPolicy
{
    public static string? BudgetBand(FundingStatus f)
    {
        if (f.Status == "Paused by owner") return null;
        if (f.AvailableUsd <= 0) return "blocked";
        return f.EffectiveCapUsd > 0 && f.CountedUsd >= f.EffectiveCapUsd * 0.8m ? "near" : null;
    }

    public static string? AlertKey(FundingStatus f)
    {
        var band = BudgetBand(f);
        return band is null ? null : "budget:" + f.Month + ":" +
            f.EffectiveCapUsd.ToString("0.0000", CultureInfo.InvariantCulture) + ":" + band;
    }

    public static string? OverallBudgetBand(FundingStatus f)
    {
        if (f.OverallCostCeilingUsd is not { } cap || f.OverallCommittedUsd is not { } committed) return null;
        if (committed >= cap) return "blocked";
        return committed >= cap * 0.8m ? "near" : null;
    }

    public static string? OverallAlertKey(FundingStatus f)
    {
        var band = OverallBudgetBand(f);
        return band is null ? null : "budget:" + f.Month + ":overall:" +
            f.OverallCostCeilingUsd!.Value.ToString("0.00", CultureInfo.InvariantCulture) + ":" + band;
    }

    public static bool HasNewBudgetAlert(ArcherState state, FundingStatus f) =>
        new[] { AlertKey(f), OverallAlertKey(f) }.Any(key =>
            key is not null && !state.BusinessWorkspace.BudgetAlertKeys.Contains(key));

    public static bool RecordBudgetAlert(ArcherState state, FundingStatus f, DateTimeOffset now)
    {
        bool changed = false;
        void Add(string? key, string title, string summary)
        {
            if (key is null || state.BusinessWorkspace.BudgetAlertKeys.Contains(key)) return;
            state.BusinessWorkspace.BudgetAlertKeys.Add(key);
            state.Notifications.Add(new OperatorNotification
            {
                Category = "Finance", Priority = "Attention", SourceKey = key,
                Title = title, Summary = summary, OccurredAtUtc = now
            });
            changed = true;
        }
        Add(AlertKey(f),
            BudgetBand(f) == "blocked" ? "Archer paid work blocked by spending safeguards" : "Archer has used at least 80% of the AI spending allowance",
            $"Counted or reserved ${f.CountedUsd:0.00} of ${f.EffectiveCapUsd:0.00}; remaining ${f.AvailableUsd:0.00}. {f.Status}. Review your Business Dashboard. Only you can extend the limit.");
        Add(OverallAlertKey(f),
            OverallBudgetBand(f) == "blocked" ? "Overall cost ceiling reached" : "At least 80% of the overall cost ceiling is committed",
            $"Owner-reported non-AI commitments plus estimated/reserved AI usage: ${f.OverallCommittedUsd:0.00} of ${f.OverallCostCeilingUsd:0.00}. Remaining overall headroom ${f.OverallRemainingUsd:0.00}. No limit was increased. Review bills and commitments; this is not a live provider balance.");
        if (!changed) return false;
        // Alerts remain deduplicated even if inbox copies are pruned. Both
        // independent bands share the same UTC-month prefix.
        state.BusinessWorkspace.BudgetAlertKeys.RemoveAll(x => !x.StartsWith("budget:" + f.Month + ":", StringComparison.Ordinal));
        state.Notifications = state.Notifications.OrderByDescending(n => n.OccurredAtUtc).Take(200).ToList();
        return true;
    }

    public static string? DueDay(ArcherState state, DateTimeOffset now)
    {
        var prefs = state.BriefingPreferences;
        BusinessBriefingComposer.ValidatePreferences(prefs);
        var local = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(prefs.TimeZoneId));
        var day = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return local.Hour >= prefs.DailyHourLocal &&
            !state.BusinessWorkspace.DailyReports.Any(r => r.LocalDay == day) ? day : null;
    }

    public static bool SaveDaily(ArcherState state, string day, DateTimeOffset now, string text)
    {
        if (DueDay(state, now) != day) return false;
        state.BusinessWorkspace.DailyReports.Insert(0, new DailyBusinessReport(day, now, text));
        if (state.BusinessWorkspace.DailyReports.Count > 31)
            state.BusinessWorkspace.DailyReports.RemoveRange(31, state.BusinessWorkspace.DailyReports.Count - 31);
        var key = "daily-business:" + day;
        if (!state.Notifications.Any(n => n.SourceKey == key))
            state.Notifications.Add(new OperatorNotification
            {
                Category = "Business", Priority = "Information", SourceKey = key,
                Title = "Daily business briefing ready",
                Summary = CompanionBridge.WorkSummary(state) + " Your saved briefing includes costs and operations. Open Inbox or Business to read it.",
                OccurredAtUtc = now
            });
        state.Notifications = state.Notifications.OrderByDescending(n => n.OccurredAtUtc).Take(200).ToList();
        return true;
    }
}

public sealed class BusinessOperationsWorker(JsonFileStore store, ApiUsageLedger usage,
    BusinessBriefingComposer composer, ILogger<BusinessOperationsWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var funding = await usage.FundingStatusAsync(ct);
                if (await store.ReadAsync(s => BusinessOperationsPolicy.HasNewBudgetAlert(s, funding), ct))
                    await store.UpdateAsync(s => BusinessOperationsPolicy.RecordBudgetAlert(s, funding, DateTimeOffset.UtcNow), ct);
                var due = await store.ReadAsync(s => BusinessOperationsPolicy.DueDay(s, DateTimeOffset.UtcNow), ct);
                if (due is not null)
                {
                    var report = await composer.BuildAsync(ct);
                    await store.UpdateAsync(s => BusinessOperationsPolicy.SaveDaily(s, due, report.GeneratedAtUtc,
                        report.BriefingText.Replace("PREVIEW ONLY. This preview is not sent.", "Saved local daily snapshot; not externally delivered.")), ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning(ex, "Local business operations check failed."); }
            try { await Task.Delay(TimeSpan.FromSeconds(30), ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
        }
    }
}

