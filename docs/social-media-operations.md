# Social Media Operations — Phase 1

Archer can now prepare and run a bounded, source-grounded market research mission through the existing owner conversation. This is not yet a social account manager.

## Owner commands

Use the local landing-page conversation or the authenticated companion message route:

- `Prepare social media business`: creates one persistent mission with three pending tasks, without paid execution.
- `Start social media research`: explicitly authorizes up to three pending research/analysis task attempts, subject to existing AI configuration and spending checks.
- `Social media status`: reports actual mission progress and saved report counts.
- `Pause social media research`: disarms future automatic steps; an in-flight request may finish.

Repeated preparation does not duplicate the mission. Repeated start while armed does not replenish authorization. Restart disarms automatic execution, as it does for existing research missions. Failed tasks require the existing explicit retry procedure in Mission Control. Existing missions and conversation history are preserved by the existing JSON store.

The deliverables are (1) niche and revenue model comparison, (2) trend and platform policy research, (3) an original seven-day content calendar, sample scripts, validation criteria and rights/disclosure checklist. Results are text research artifacts, not media files. The target is aspirational and no budget or external purchase is authorized.

## Verify

From the repository root with .NET 10:

```sh
dotnet build Archer.MissionControl/Archer.MissionControl.csproj
dotnet run --project tests/Archer.SocialMedia.Checks/Archer.SocialMedia.Checks.csproj
```

For integration testing, back up existing Data, use an isolated ARCHER_DATA_DIR, start the application and try the four commands. Before authorizing research, confirm no API calls have been made and the mission shows three pending tasks. Confirm the direct owner input check is present, and that the existing GeoShift missions are unaffected. A real research run may incur API charges.

## Next implementation milestones

1. Persistent brand configuration and a restart-safe scheduler with per-brand pause, leases, deduplication, durable job history, authorization expiry and budget reservations.
2. Trend data adapters and recurring public research with timestamped evidence; never assume private account access.
3. Content pipeline with structured drafts, original/authorized assets, narration, rendering, captions, disclosures, rights provenance and quality review.
4. Official publishing integrations with scoped OAuth, consent/approval as required by each platform, per-account limits, duplicate prevention and reconciliation after uncertain requests.
5. Analytics and revenue ledger sourced from actual platform data; no invented metrics, payouts or profit. Owner controls spending and payout setup.
6. Owner-only remote operations with secure authentication, backups, monitoring, durable storage and least-privilege credentials. Do not expose the current loopback Mission Control port to the Internet.

No social account is created, connected or posted to in phase one. No recurring work is enabled. Do not place tokens, private account details or state data in GitHub.


## Owner workspace update

Conversation retains the orb, chat and immediate voice session controls. Business Dashboard contains monthly USD cash records, revenue/expenses/net cash by recorded business, the existing AI cost view and global AI spending safeguards. No revenue is inferred from missing data. AI estimates are separate from actual invoices, and no MRR, tax or profit accounting is implied.

Development contains the existing project status, active assignments, latest verified draft review and history plus owner-editable pricing model, price, project priority and coding attempt limit. Pricing is a planning field, not a live checkout integration. Updating project policy does not arm a new assignment or cancel an in-flight attempt.

Social Media contains account plans (brand, platform, handle, niche, allocated monthly budget), an overall monthly planning budget and the existing launch mission reports. Account allocation totals are checked server-side. There are no provider credentials, posting permissions or live external spending enforcement. The research mission takes a snapshot of saved plans at preparation time. Existing research missions retain their original objectives.

Settings contains voice preferences, optional mobile/presence tools and display selection. The browser must grant window-management permission to enumerate displays. Select a display, then click a Show link button in a reply, say/type "open https://example.com on my other monitor", or say "show that on my other monitor" when the last assistant response has exactly one supported link. Browser window placement is best effort and popups may be blocked (particularly from hands-free speech). No webpage is automatically opened from untrusted model content. No OS-native multi-monitor automation is included; a later authenticated local desktop display client is required for reliable hands-free presentation even when Archer runs on a remote server.

Business planning records and cash totals are included in ordinary AI conversation context; individual receipt notes and account handles are omitted. Do not store secrets in the fields. The existing local JSON store persists the new workspace and defaults older state to empty business records.

### Additional validation

- Build the application and run the regression check executable described above.
- Verify all ten navigation tabs work and older mission/chat state remains present.
- Test adding/removing cash records, selecting different months, editing registered project pricing/workload, adding/editing/removing a social account plan, rejection of a total allocation beyond the budget, and restart persistence.
- Verify global API safeguards remain editable from Business Dashboard; check the existing project worker respects changed workload limits.
- On Windows with two or more monitors, verify permission-denied and popup-blocked fallback, select a secondary display, open an explicitly requested HTTPS page and check that chat remains on the primary display.
- Verify microphone does not start while adjusting settings and that existing opt-in standby can resume when returning to Conversation.
- No platform or payment accounts are connected by this change.


## Recurring research scheduler

Operations now supports preparing an owner-defined public research schedule with intervals of 1, 6, 12 or 24 hours and priority 1–5. Preparation does not spend credits or start work. A separate confirmation authorizes at most 28 run attempts for up to seven days; safe restart continuation is a separate opt-in. A run consumes one attempt when durably queued. The existing single-process research worker claims and executes one budget-checked task and saves the report in Mission Control. The existing global AI spending guard remains authoritative; this does not introduce a per-brand monetary cap.

The first run becomes eligible immediately after authorization. Each subsequent run becomes eligible after the configured interval measured from dispatch; priority selects among simultaneously due schedules. Missed intervals are skipped rather than replayed. At most one scheduled mission is queued/running at a time. An interrupted in-flight run, failed request, paused schedule, expired authorization, or missing run history stops further execution until explicit new authorization. A previously queued but not started run can survive restart only if the owner selected safe continuation and authorization remains valid. Ordinary missions retain their existing restart behavior. Old reports survive schedule removal.

Owner chat commands: `scheduled research status` and `pause all scheduled research`. The authenticated phone bridge accepts the same commands. Use Operations to prepare, authorize, pause or remove schedules. No automatic coding, publication, purchases or account actions are granted. Existing development delegation continues independently.

This implementation uses Archer's single-process JSON state lock and is not a multi-instance or distributed job queue. Do not run two MissionControl processes against the same data directory. Server deployment, secure remote authentication, multi-process storage, and production failover remain separate work.

The existing CI DevelopmentBatchChecks executable now includes deterministic scheduler tests (no paid API calls). On a personal PC, test an unarmed schedule, explicit authorization with a small AI budget, the latest report, safe restart and owner pause. No schedule is enabled by installing this update.
