using System.Globalization;
using Archer.MissionControl.Domain;

namespace Archer.MissionControl.Services;

public sealed record PrepareRevenueSprintRequest(string? Deadline, bool Confirm);

/// <summary>Owner-confirmed first-sale preparation; neither task is armed and
/// no project scope, existing authorization, pricing, or cash record is changed.</summary>
public static class FirstRevenueSprintPolicy
{
    public static RevenueSprintPlan Prepare(ArcherState state, PrepareRevenueSprintRequest request, DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        if (!request.Confirm || !DateOnly.TryParseExact(request.Deadline, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var deadline) || deadline < today || deadline > today.AddDays(30))
            throw new ArgumentException("Confirm a first-sale target date from today through the next 30 days (UTC).");
        var existing = state.BusinessWorkspace.RevenueSprints.FirstOrDefault(x => x.Deadline == request.Deadline);
        if (existing is not null) return existing;
        if (state.BusinessWorkspace.RevenueSprints.Any(x => string.CompareOrdinal(x.Deadline, today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) >= 0))
            throw new ArgumentException("A current first-sale sprint is already prepared. Review its existing work items.");
        if (state.BusinessWorkspace.RevenueSprints.Count >= 12 || state.Missions.Count >= 200 ||
            state.DevelopmentBatches.Count >= 100)
            throw new ArgumentException("History limit reached. Nothing was prepared.");
        var related = state.Projects.Where(p => p.Name.Equals("GeoShift", StringComparison.OrdinalIgnoreCase) ||
            p.Repository.Equals(GeoShiftConversationSetup.Repository, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (related.Length > 1 || (related.Length == 1 && !GeoShiftConversationSetup.IsGeoShift(related[0])))
            throw new ArgumentException("Conflicting GeoShift project registration. Review it before preparing work.");
        var project = related.SingleOrDefault();
        if (project is null && state.Projects.Count >= 20)
            throw new ArgumentException("Project registry full.");
        var newProject = project is null;
        project ??= ProjectPolicy.Register(GeoShiftConversationSetup.Profile());
        if (project.Objectives.Count >= 50) throw new ArgumentException("Project objective history limit reached.");
        // Future dates are goals only, NOT long-lived paid authorizations.
        var objective = new ProjectObjective
        {
            CreatedAtUtc = now,
            PlanningState = "Not delegated",
            PlanningDetail = "First-sale readiness prepared; explicit bounded owner delegation required.",
            Description = $"First-sale readiness (target {request.Deadline}): inspect the actual checked-in GeoShift point-to-CSV conversion workflow and choose the highest-impact launch blocker within registered application paths. Prepare a minimal reviewable draft that improves truthful compatibility, upload/export reliability or actionable errors for a small paid pilot. Preserve valid coordinate and ExtendedData output and existing tests. Check exact-head independent CI; identify any unsupported file types or size constraints and remaining owner actions. Do not infer unpushed features, implement payment/auth/secrets, change CI, publish to production or promise that the service launched. Use only approved existing project scope."
        };
        var mission = new Mission
        {
            Title = "GeoShift first-dollar market validation",
            Summary = "Owner-prepared first revenue sprint: research only",
            Objective = $"Identify a realistic path to a genuine first paying GeoShift customer by {request.Deadline}. This date is a goal, not a prediction or spend authorization. Use public business information and the actual verified converter scope; no customer data, messages, purchases or external actions.",
            Status = "Ready",
            CreatedAtUtc = now, UpdatedAtUtc = now,
            AutoRunEnabled = false, AutoRunTasksRemaining = 0,
            Tasks =
            [
                new MissionTask { Title = "Identify prospective pilot customers and competing offers", Kind = "research",
                    Description = "Find relevant small mapping/GIS or telecom consulting businesses with publicly listed business channels, evidence of fit, source URLs and dates. Compare available competing conversion services. Do not scrape personal data, contact prospects or invent demand, prices or identities." },
                new MissionTask { Title = "Draft a first-sale pilot plan", Kind = "analysis",
                    Description = "Use research to propose a clearly scoped one-off paid conversion pilot, price hypothesis, costs, honest sample/compatibility acceptance criteria, and a small set of personalized outreach drafts for the owner's review. Include sale, fulfillment, refund and collected-revenue verification steps. No sending, payment or deployment. Missing evidence must remain unknown." }
            ]
        };
        var plan = new RevenueSprintPlan(request.Deadline!, now, project.Id, objective.Id, mission.Id);
        if (newProject) state.Projects.Add(project);
        project.Objectives.Add(objective);
        state.Missions.Insert(0, mission);
        state.BusinessWorkspace.RevenueSprints.Insert(0, plan);
        return plan;
    }

    public static decimal? RecordedRevenue(ArcherState state, RevenueSprintPlan plan, DateTimeOffset now)
    {
        var start = DateOnly.FromDateTime(plan.PreparedAtUtc.UtcDateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var end = DateOnly.FromDateTime(now.UtcDateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var records = state.BusinessWorkspace.CashEntries.Where(e =>
            e.Business.Equals("GeoShift", StringComparison.OrdinalIgnoreCase) && e.Kind == "Revenue" &&
            string.CompareOrdinal(e.Date, start) >= 0 && string.CompareOrdinal(e.Date, plan.Deadline) <= 0 &&
            string.CompareOrdinal(e.Date, end) <= 0).ToArray();
        return records.Length == 0 ? null : records.Sum(e => e.AmountUsd);
    }
}
