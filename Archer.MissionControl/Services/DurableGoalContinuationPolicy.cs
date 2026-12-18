namespace Archer.MissionControl.Services;

/// <summary>
/// First offline contract for persistent, owner-authorized goals. Nothing here
/// claims work, writes state, reserves money, calls a provider or extends consent.
/// A future worker must atomically recheck the decision with the existing ledger,
/// acquire a durable claim and reserve the actual bounded cost before dispatch.
/// </summary>
public static class DurableGoalContinuationPolicy
{
    // Small conservative pilot envelope. An enduring goal may outlive this
    // authorization, but cannot run again without an explicit valid renewal.
    public const int MaxPilotDays = 90;
    public const int MaxPilotCycles = 30;
    public const int MaxPilotAttempts = 60;
    public static readonly TimeSpan MaxBudgetObservationAge = TimeSpan.FromSeconds(30);

    [Flags]
    public enum Capability
    {
        None = 0,
        Research = 1,
        Draft = 2,
        Verify = 4,
        ReadOnlyMonitor = 8,
        // Deliberately excluded from the first pilot.
        Publish = 16,
        Deploy = 32,
        Payment = 64,
        CustomerReply = 128,
        ChangePermissions = 256
    }

    private const Capability PilotCapabilities = Capability.Research | Capability.Draft |
        Capability.Verify | Capability.ReadOnlyMonitor;

    public enum GoalState
    {
        Draft, Ready, Running, BudgetPaused, OwnerPaused, AwaitingOwner,
        Blocked, Failed, Uncertain, Completed, Cancelled
    }

    public enum Reason
    {
        EligibleForAtomicClaim, NotAuthorizedState, ConsentMissingOrInvalid,
        ConsentRevoked, ConsentExpired, ScopeChanged, CapabilityNotAuthorized,
        ProjectPaused, DependenciesNotReady, UncertainOrInFlight,
        AttemptLimitReached, FundingPeriodNotAuthorized, BudgetUnknownOrStale,
        FundingNotConfirmed, BudgetLimitReached, FundingChangeNotAuthorized,
        AwaitingApprovedFundingChange
    }

    // These opaque IDs are bound to the same persisted owner, project, goal and
    // scope revision. A goal description edit is not authority to change scope.
    public sealed record Identity(Guid OwnerId, Guid ProjectId, Guid GoalId, Guid ScopeRevision);

    public sealed record Consent(
        Identity Identity, Guid ConsentId, DateTimeOffset ConfirmedAtUtc,
        DateTimeOffset ExpiresAtUtc, DateOnly FirstFundingMonthUtc,
        bool ResumeAfterOwnerFundingIncrease, bool ResumeInNewApprovedMonth,
        Capability AllowedCapabilities, int MaxCycles, int MaxAttempts);

    public sealed record BudgetPauseCheckpoint(DateOnly FundingMonthUtc, long OwnerFundingRevision,
        decimal GlobalCeilingUsd, decimal GoalCeilingUsd);

    // A projection of authoritative budget information, not a second ledger.
    // Explicit confirmation and a monotone owner funding revision are required.
    // Globally available, goal-specific, and provider amounts are independent
    // bounds. Null means not verified, never an invented allowance.
    public sealed record BudgetObservation(
        DateTimeOffset ObservedAtUtc, DateOnly FundingMonthUtc,
        bool FundingConfirmedForMonth, long OwnerFundingRevision,
        decimal? GlobalCeilingUsd, decimal? GoalCeilingUsd,
        decimal? GlobalAvailableUsd, decimal? GoalAvailableUsd,
        decimal? ProviderAvailableUsd, decimal? RequiredReservationUsd);

    public sealed record GoalSnapshot(
        Identity Identity, GoalState State, Consent? Authorization,
        bool ConsentRevoked, bool ProjectPaused, bool DependenciesReady,
        bool PendingOrUncertainAction, int CyclesUsed, int AttemptsUsed,
        Capability RequestedCapability, BudgetPauseCheckpoint? BudgetPause);

    public sealed record Decision(Reason Reason, BudgetPauseCheckpoint? ProposedBudgetPause = null)
    {
        // Only eligibility to attempt the existing transactional claim and
        // reservation. Never equivalent to authorization to call a provider.
        public bool MayAttemptAtomicClaim => Reason == DurableGoalContinuationPolicy.Reason.EligibleForAtomicClaim;
        // Shared plain-language status for future desktop/phone views. It
        // never claims an eligibility decision was an actual dispatch.
        public string OwnerMessage => Describe(Reason);
    }

    public static DateOnly MonthUtc(DateTimeOffset time)
    {
        var utc = time.ToUniversalTime();
        return new DateOnly(utc.Year, utc.Month, 1);
    }

    private static bool ValidIdentity(Identity? id) => id is not null && id.OwnerId != Guid.Empty &&
        id.ProjectId != Guid.Empty && id.GoalId != Guid.Empty && id.ScopeRevision != Guid.Empty;

    private static bool ValidConsent(Consent a, DateTimeOffset now) =>
        ValidIdentity(a.Identity) && a.ConsentId != Guid.Empty &&
        a.ConfirmedAtUtc <= now && a.ExpiresAtUtc > a.ConfirmedAtUtc &&
        a.ExpiresAtUtc - a.ConfirmedAtUtc <= TimeSpan.FromDays(MaxPilotDays) &&
        a.FirstFundingMonthUtc == MonthUtc(a.ConfirmedAtUtc) &&
        a.MaxCycles is >= 1 and <= MaxPilotCycles &&
        a.MaxAttempts is >= 1 and <= MaxPilotAttempts &&
        a.AllowedCapabilities != Capability.None &&
        (a.AllowedCapabilities & ~PilotCapabilities) == 0;

    private static bool SinglePilotCapability(Capability c) =>
        c is Capability.Research or Capability.Draft or Capability.Verify or Capability.ReadOnlyMonitor;

    public static Decision Evaluate(GoalSnapshot g, BudgetObservation? budget, DateTimeOffset now)
    {
        // A cap increase must NEVER re-enable owner-paused, expired/blocked,
        // failed, uncertain, completed, cancelled or already running work.
        if (g is null || g.State is not (GoalState.Ready or GoalState.BudgetPaused))
            return new(Reason.NotAuthorizedState);

        if (g.ConsentRevoked) return new(Reason.ConsentRevoked);
        if (g.Authorization is not { } a || !ValidConsent(a, now))
            return new(Reason.ConsentMissingOrInvalid);
        if (a.ExpiresAtUtc <= now) return new(Reason.ConsentExpired);
        if (!ValidIdentity(g.Identity) || a.Identity != g.Identity)
            return new(Reason.ScopeChanged);
        if (!SinglePilotCapability(g.RequestedCapability) ||
            (a.AllowedCapabilities & g.RequestedCapability) == 0)
            return new(Reason.CapabilityNotAuthorized);
        if (g.ProjectPaused) return new(Reason.ProjectPaused);
        if (g.PendingOrUncertainAction) return new(Reason.UncertainOrInFlight);
        if (!g.DependenciesReady) return new(Reason.DependenciesNotReady);
        if (g.CyclesUsed < 0 || g.AttemptsUsed < 0 ||
            g.CyclesUsed >= a.MaxCycles || g.AttemptsUsed >= a.MaxAttempts)
            return new(Reason.AttemptLimitReached);

        var month = MonthUtc(now);
        if (month < a.FirstFundingMonthUtc ||
            (month > a.FirstFundingMonthUtc && !a.ResumeInNewApprovedMonth))
            return new(Reason.FundingPeriodNotAuthorized);

        // Reject stale/future or unverified observation. Neither a cached
        // balance nor a new calendar month can establish real funding.
        if (budget is not { } b || b.ObservedAtUtc > now ||
            now - b.ObservedAtUtc > MaxBudgetObservationAge ||
            b.FundingMonthUtc != month || b.OwnerFundingRevision <= 0 ||
            b.GlobalCeilingUsd is not >= 0m || b.GoalCeilingUsd is not >= 0m ||
            b.GlobalAvailableUsd is not >= 0m ||
            b.GoalAvailableUsd is not >= 0m ||
            b.ProviderAvailableUsd is not >= 0m ||
            b.RequiredReservationUsd is not > 0m ||
            b.GlobalAvailableUsd > b.GlobalCeilingUsd || b.GoalAvailableUsd > b.GoalCeilingUsd)
            return new(Reason.BudgetUnknownOrStale);
        if (!b.FundingConfirmedForMonth) return new(Reason.FundingNotConfirmed);

        if (g.State == GoalState.BudgetPaused)
        {
            // The original pause evidence must survive restart; no synthesized
            // checkpoint or new funding revision may silently renew it.
            if (g.BudgetPause is not { } pause ||
                pause.OwnerFundingRevision <= 0 || pause.FundingMonthUtc.Day != 1 ||
                pause.GlobalCeilingUsd < 0m || pause.GoalCeilingUsd < 0m ||
                pause.FundingMonthUtc < a.FirstFundingMonthUtc ||
                pause.FundingMonthUtc > month ||
                (pause.FundingMonthUtc == month &&
                 b.OwnerFundingRevision < pause.OwnerFundingRevision))
                return new(Reason.BudgetUnknownOrStale);

            // A fresh allowance from a released reservation is not necessarily
            // new owner approval. A same-month revision must be newer and the
            // owner must have opted into this exact resume behavior.
            if (pause.FundingMonthUtc == month)
            {
                if (!a.ResumeAfterOwnerFundingIncrease)
                    return new(Reason.FundingChangeNotAuthorized);
                if (b.OwnerFundingRevision == pause.OwnerFundingRevision ||
                    (b.GlobalCeilingUsd <= pause.GlobalCeilingUsd && b.GoalCeilingUsd <= pause.GoalCeilingUsd))
                    return new(Reason.AwaitingApprovedFundingChange);
            }
            else if (!a.ResumeInNewApprovedMonth)
                return new(Reason.FundingPeriodNotAuthorized);
        }
        else if (g.BudgetPause is not null)
        {
            // Impossible persisted combinations require reconciliation.
            return new(Reason.BudgetUnknownOrStale);
        }

        var allowance = Math.Min(b.GlobalAvailableUsd.GetValueOrDefault(),
            Math.Min(b.GoalAvailableUsd.GetValueOrDefault(), b.ProviderAvailableUsd.GetValueOrDefault()));
        if (allowance < b.RequiredReservationUsd.GetValueOrDefault())
        {
            // The worker will persist this checkpoint transactionally, once.
            // Never replace the original paused evidence on a later probe.
            return new(Reason.BudgetLimitReached, g.BudgetPause ??
                new BudgetPauseCheckpoint(month, b.OwnerFundingRevision,
                    b.GlobalCeilingUsd.GetValueOrDefault(), b.GoalCeilingUsd.GetValueOrDefault()));
        }

        return new(Reason.EligibleForAtomicClaim);
    }

    public static string Describe(Reason reason) => reason switch
    {
        Reason.EligibleForAtomicClaim => "Eligible for the next authorized step; work has not started yet.",
        Reason.NotAuthorizedState => "This goal is not ready to resume automatically.",
        Reason.ConsentMissingOrInvalid or Reason.ConsentRevoked or Reason.ConsentExpired => "Review or renew this goal’s authorization.",
        Reason.ScopeChanged or Reason.CapabilityNotAuthorized => "The requested work requires a separate owner decision.",
        Reason.ProjectPaused => "You paused this project. Funding changes will not restart it.",
        Reason.DependenciesNotReady => "Waiting for a required earlier result.",
        Reason.UncertainOrInFlight => "Check the outstanding action before sending or spending again.",
        Reason.AttemptLimitReached => "The approved work limit was reached. Review progress before continuing.",
        Reason.FundingPeriodNotAuthorized => "Approve this funding period before continuing.",
        Reason.BudgetUnknownOrStale => "Budget availability cannot be verified safely yet.",
        Reason.FundingNotConfirmed => "Funding has not been confirmed for this month.",
        Reason.BudgetLimitReached => "Paused: the approved budget cannot cover the next step. Progress is retained.",
        Reason.FundingChangeNotAuthorized => "Automatic budget resume is not enabled for this goal.",
        Reason.AwaitingApprovedFundingChange => "Paused for budget: waiting for an approved increase or new funding period.",
        _ => "This goal needs review before it can continue."
    };
}
