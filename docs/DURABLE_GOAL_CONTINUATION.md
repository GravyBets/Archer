# Durable goal continuation — first policy contract

Parent: product north star #123 and goal lifecycle #124. This change is an
offline, tested first step, not activation of the requested always-on operator.
It is independent of the consolidated server candidate #121 and desktop client
shortcut #122. No existing endpoint, data schema, worker, funding or timer is
changed.

## What this implements

The pure evaluator in DurableGoalContinuationPolicy distinguishes persistent
intent from an explicitly approved continuation policy. It binds approval
to the owner, project, goal, and immutable scope revision. It checks that
the requested operation is one of the separately approved initial capabilities
(research, draft, verify, read-only monitor). Payment, customer replies, public
posting, deployment and permission changes are excluded from this first pilot.

A budget stop produces a durable **proposed checkpoint** with the exact UTC
funding month, owner's funding revision and approved ceilings. A future worker
must persist it with the goal state atomically. When funding changes, the
original pause evidence is not silently replaced. Only a newer owner-approved
revision with an increased ceiling can make an eligible same-month
budget-paused goal resumable, and only with the explicit resume opt-in.
New-month resume requires separate opt-in, valid remaining authorization and
actual current confirmed funding. A clock change or monthly reset alone is
not approval. Missing/stale/unknown budget information blocks eligibility.
All independent effective bounds (global, project/goal and provider) must cover
the projected next-step reservation. Unknown funds are not zero or unlimited.

Manual pause, revocation, expired consent, changed owner/project/scope,
dependency blocks, in-flight or uncertain actions, exhausted work caps and
nonbudget terminal states are never made runnable by a budget increase.
For the initial conservative pilot, the underlying goal can persist indefinitely
but a specific consent is at most 90 days, 30 cycles and 60 attempts (owner may
approve much less). These are provisional engineering caps, not a live spend
grant or a promise of ongoing renewal.

The evaluator also emits short human-readable reasons suitable for future
desktop and Pocket goal cards. "Eligible" means eligible to attempt a
transactional claim, not proof work is actually running.

## What is still required before running any real goal

1. Add the durable goal/consent/checkpoint repository with owner/project scope,
   migration, strict data validation and atomic transactions. Only explicit
   owner input can create or renew authorization, fund a goal or update scope.
   Do not mint consent from a model's generated plan.
2. Add read-only projections of current provider limit, existing authoritative
   AI budget/funding ledger, and per-goal reservations/consumption including
   uncertain charges. Record monotonically increasing **owner-approved funding**
   revisions, not arbitrary ledger or background refresh revisions.
3. Add the claim orchestrator using the durable state transaction AND existing
   atomic ledger reservation authority. The pure eligibility decision alone is
   never sufficient to dispatch. Bind attempt counts, idempotency and exact
   goal scope to each claim. Re-evaluate after acquiring a lease; reject races,
   stale consent, cancellations, changed funding and duplicate/uncertain action.
   Persist the original pause evidence when budget is exhausted.
4. Integrate a conversation-first intake and a shared Today goal status view.
   Let owners see intent, progress, next decision and spending, not technical
   counters. No auto-resume from existing expired development objectives.
5. Add restart/concurrency/cap exhaustion/provider reconciliation tests using
   actual repository/ledger interfaces, independently verified CI and owner
   acceptance of a harmless bounded pilot before activating new automation.

The standalone .NET tests cover the policy with synthetic records, serialization
round-trip, owner/project/scope checks, budget pause/revision/ceiling and UTC
month rollover, manual and terminal state protections, operational capability
gates, caps, stale/unknown evidence and clear human-readable reasons. They
make no provider calls, modify no live state and authorize no spend. They do not
prove persistence/dispatch correctness until the integration steps are complete.
