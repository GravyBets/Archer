using System.Globalization;

namespace Archer.MissionControl.Services;

// Owner-attested USD cash plan for ONE UTC month. Startup allowance is financing,
// not revenue, and never rolls forward. This is a local estimated spending gate.
public sealed record FundingPlan(string Month, decimal CollectedRevenueUsd,
    decimal OtherObligationsUsd, decimal StartupAllowanceUsd, decimal RetainedReserveUsd);
public sealed record FundingPlanRequest(string? Month, decimal CollectedRevenueUsd,
    decimal OtherObligationsUsd, decimal StartupAllowanceUsd, decimal RetainedReserveUsd, bool Confirm);
public sealed record FundingStatus(string Month, bool IsConfirmed, FundingPlan? Plan,
    decimal FundedCapUsd, decimal EffectiveCapUsd, decimal CountedUsd, decimal AvailableUsd, string Status);

public static class RevenueFundingPolicy
{
    public static string Month(DateTimeOffset now) => now.UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    private static bool Money(decimal x, decimal max) => x >= 0 && x <= max && decimal.Round(x, 2) == x;

    public static FundingPlan Confirm(FundingPlanRequest request, DateTimeOffset now)
    {
        if (!request.Confirm || request.Month != Month(now) ||
            !Money(request.CollectedRevenueUsd, 1000000m) || !Money(request.OtherObligationsUsd, 1000000m) ||
            !Money(request.StartupAllowanceUsd, 250m) || !Money(request.RetainedReserveUsd, 1000000m))
            throw new ArgumentException("Confirm this UTC month's collected revenue, other costs, retained reserve and startup allowance ($0–$250). All amounts must be nonnegative USD to cents.");
        return new FundingPlan(request.Month, request.CollectedRevenueUsd, request.OtherObligationsUsd,
            request.StartupAllowanceUsd, request.RetainedReserveUsd);
    }

    public static FundingStatus Evaluate(FundingPlan? plan, DateTimeOffset now, decimal monthlyLimit,
        decimal counted, bool paused, bool unpriced)
    {
        var month = Month(now);
        var confirmed = plan is not null && plan.Month == month;
        // Preserve a cent of positive cash in self-funded mode. A startup subsidy
        // permits an explicitly bounded loss, not fictitious earned revenue.
        var cap = confirmed ? Math.Max(0m, plan!.CollectedRevenueUsd + plan.StartupAllowanceUsd -
            plan.OtherObligationsUsd - plan.RetainedReserveUsd - (plan.StartupAllowanceUsd == 0 ? 0.01m : 0m)) : plan is null ? monthlyLimit : 0m;
        var effective = Math.Min(monthlyLimit, cap);
        var available = paused || unpriced ? 0m : Math.Max(0m, effective - counted);
        var status = paused ? "Paused by owner" : unpriced ? "Unpriced usage; review required" :
            !confirmed && plan is not null ? "Funding confirmation expired" : available <= 0 ? "Allowance exhausted" :
            plan is null ? "Owner-set monthly limit; revenue not reconciled" :
            plan!.StartupAllowanceUsd > 0 ? "Owner-funded startup allowance" : "Revenue-funded";
        return new FundingStatus(month, confirmed, confirmed ? plan : null, cap, effective, counted, available, status);
    }

    // Billable paths without a reliable reservation/reconciliation adapter must
    // remain disabled; no environment setting can bypass this policy.
    public static bool AllowsUnmeteredExternalSpending => false;
}
