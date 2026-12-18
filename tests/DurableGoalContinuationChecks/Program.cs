using System.Text.Json;
using static Archer.MissionControl.Services.DurableGoalContinuationPolicy;

static void Check(bool condition, string detail)
{
    if (!condition) throw new InvalidOperationException(detail);
    Console.WriteLine("PASS: " + detail);
}

var now = new DateTimeOffset(2026, 12, 18, 18, 0, 0, TimeSpan.Zero);
var month = MonthUtc(now);
var identity = new Identity(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
var consent = new Consent(identity, Guid.NewGuid(), now.AddMinutes(-1), now.AddDays(89),
    month, true, true, Capability.Research | Capability.Draft | Capability.Verify, 4, 8);
var ready = new GoalSnapshot(identity, GoalState.Ready, consent, false, false, true,
    false, 0, 0, Capability.Draft, null);
var budget = new BudgetObservation(now, month, true, 4, 25m, 10m, 12m, 5m, 20m, 0.25m);
Check(Evaluate(ready, budget, now).MayAttemptAtomicClaim, "one valid bounded step eligible for transactional claim");

// A budget stop records the actual funding evidence but changes neither the
// goal nor consent. A later budget increase needs exact approved evidence.
var low = budget with { GoalAvailableUsd = 0.1m };
var exhausted = Evaluate(ready, low, now);
Check(exhausted.Reason == Reason.BudgetLimitReached && exhausted.ProposedBudgetPause == new BudgetPauseCheckpoint(month, 4, 25m, 10m),
    "exhaustion returns immutable funding checkpoint");
Check(ready.State == GoalState.Ready && ready.BudgetPause is null && ready.Authorization == consent,
    "eligibility evaluation cannot mutate goal, consent, money or checkpoint");
var paused = ready with { State = GoalState.BudgetPaused, BudgetPause = exhausted.ProposedBudgetPause };
var roundTrip = JsonSerializer.Deserialize<GoalSnapshot>(JsonSerializer.Serialize(paused))!;
Check(roundTrip == paused, "goal identity, consent, pause reason and counters survive serialized restart");
Check(Evaluate(roundTrip, budget, now).Reason == Reason.AwaitingApprovedFundingChange,
    "same revision allowance cannot silently reauthorize");
var raised = budget with { OwnerFundingRevision = 5, GoalCeilingUsd = 20m };
Check(Evaluate(roundTrip, budget with { OwnerFundingRevision = 5 }, now).Reason == Reason.AwaitingApprovedFundingChange,
    "revision alone without a higher approved ceiling cannot resume");
Check(Evaluate(roundTrip, raised, now).MayAttemptAtomicClaim, "explicitly enabled resume after owner funding revision increases");
Check(Evaluate(roundTrip with { Authorization = consent with { ResumeAfterOwnerFundingIncrease = false } }, raised, now).Reason == Reason.FundingChangeNotAuthorized,
    "no automatic same-month resume without owner opt-in");
Check(Evaluate(roundTrip, raised with { GoalAvailableUsd = 0.01m }, now).ProposedBudgetPause == exhausted.ProposedBudgetPause,
    "failed funding increase preserves original paused evidence");

// Every other stop is distinct; raising funding cannot convert it to Ready.
foreach (var state in Enum.GetValues<GoalState>().Where(s => s is not (GoalState.Ready or GoalState.BudgetPaused)))
    Check(Evaluate(roundTrip with { State = state }, raised, now).Reason == Reason.NotAuthorizedState,
        "funding increase cannot restart " + state);
Check(Evaluate(roundTrip with { ConsentRevoked = true }, raised, now).Reason == Reason.ConsentRevoked,
    "revocation overrides increased funding");
Check(Evaluate(roundTrip with { ProjectPaused = true }, raised, now).Reason == Reason.ProjectPaused,
    "manual project pause overrides funding");
Check(Evaluate(roundTrip with { PendingOrUncertainAction = true }, raised, now).Reason == Reason.UncertainOrInFlight,
    "uncertain or in-flight action cannot be blindly retried");
Check(Evaluate(roundTrip with { DependenciesReady = false }, raised, now).Reason == Reason.DependenciesNotReady,
    "missing dependency cannot be bypassed by budget");
Check(Evaluate(roundTrip with { CyclesUsed = consent.MaxCycles }, raised, now).Reason == Reason.AttemptLimitReached,
    "cycle cap persists through funding changes");
Check(Evaluate(roundTrip with { AttemptsUsed = consent.MaxAttempts }, raised, now).Reason == Reason.AttemptLimitReached,
    "attempt cap persists through funding changes");
Check(Evaluate(roundTrip with { AttemptsUsed = -1 }, raised, now).Reason == Reason.AttemptLimitReached,
    "invalid counters fail closed");
foreach (var id in new[] { identity with { OwnerId = Guid.NewGuid() }, identity with { ProjectId = Guid.NewGuid() },
    identity with { GoalId = Guid.NewGuid() }, identity with { ScopeRevision = Guid.NewGuid() } })
    Check(Evaluate(roundTrip with { Identity = id }, raised, now).Reason == Reason.ScopeChanged,
        "changed owner/project/goal/scope cannot reuse consent");
foreach (var c in new[] { Capability.None, Capability.Publish, Capability.Deploy, Capability.Payment,
    Capability.CustomerReply, Capability.ChangePermissions, Capability.ReadOnlyMonitor, Capability.Research | Capability.Draft })
    Check(Evaluate(roundTrip with { RequestedCapability = c }, raised, now).Reason == Reason.CapabilityNotAuthorized,
        "unapproved or compound capability blocked: " + c);
Check(Evaluate(roundTrip with { Authorization = consent with { AllowedCapabilities = Capability.Research | Capability.Publish } }, raised, now).Reason == Reason.ConsentMissingOrInvalid,
    "no pilot consent grants public publication");
Check(Evaluate(roundTrip with { Authorization = consent with { ExpiresAtUtc = now } }, raised, now).Reason == Reason.ConsentExpired,
    "expired consent is not renewed by spending");
Check(Evaluate(roundTrip with { Authorization = consent with { ExpiresAtUtc = now.AddDays(100) } }, raised, now).Reason == Reason.ConsentMissingOrInvalid,
    "pilot consent lifetime is bounded");

// New month is not new consent, and the current funding confirmation must
// itself be authoritative. UTC conversion, not workstation local date.
var next = new DateTimeOffset(2027, 1, 1, 2, 0, 0, TimeSpan.Zero);
var nextBudget = raised with { ObservedAtUtc = next, FundingMonthUtc = MonthUtc(next), OwnerFundingRevision = 1 };
Check(Evaluate(roundTrip, nextBudget, next).MayAttemptAtomicClaim, "approved rollover and newly confirmed funding permit eligibility");
Check(Evaluate(roundTrip with { Authorization = consent with { ResumeInNewApprovedMonth = false } }, nextBudget, next).Reason == Reason.FundingPeriodNotAuthorized,
    "calendar rollover never grants fresh authorization");
Check(Evaluate(roundTrip, nextBudget with { FundingConfirmedForMonth = false }, next).Reason == Reason.FundingNotConfirmed,
    "new month does not fabricate actual funding");
Check(MonthUtc(new DateTimeOffset(2026, 12, 31, 21, 0, 0, TimeSpan.FromHours(-6))) == new DateOnly(2027, 1, 1),
    "funding period uses UTC not local wallclock");
foreach (var bad in new BudgetObservation?[] { null, raised with { GlobalAvailableUsd = null },
    raised with { GoalAvailableUsd = null }, raised with { ProviderAvailableUsd = null },
    raised with { GlobalCeilingUsd = null }, raised with { GoalCeilingUsd = null },
    raised with { GlobalAvailableUsd = 999m },
    raised with { RequiredReservationUsd = null }, raised with { RequiredReservationUsd = 0m },
    raised with { GlobalAvailableUsd = -1m }, raised with { OwnerFundingRevision = 0 },
    raised with { FundingMonthUtc = MonthUtc(next) }, raised with { ObservedAtUtc = now.AddMinutes(-1) },
    raised with { ObservedAtUtc = now.AddSeconds(1) } })
    Check(Evaluate(roundTrip, bad, now).Reason == Reason.BudgetUnknownOrStale,
        "unknown, invalid, stale or future funding evidence fails closed");
Check(Evaluate(roundTrip with { BudgetPause = null }, raised, now).Reason == Reason.BudgetUnknownOrStale,
    "lost budget pause checkpoint cannot authorize resume");
Check(Evaluate(roundTrip, raised with { OwnerFundingRevision = 3 }, now).Reason == Reason.BudgetUnknownOrStale,
    "nonmonotone funding revision cannot authorize resume");
foreach (var constrained in new[] { raised with { GlobalAvailableUsd = 0.01m }, raised with { GoalAvailableUsd = 0.01m },
    raised with { ProviderAvailableUsd = 0.01m } })
    Check(Evaluate(roundTrip, constrained, now).Reason == Reason.BudgetLimitReached,
        "each independent spending cap is enforced");
Check(Enum.GetValues<Reason>().All(r => !string.IsNullOrWhiteSpace(Describe(r))), "all decisions have a plain-language status");
Console.WriteLine("Durable goal continuation contract passed; no provider, dispatch, state mutation or spending executed.");
