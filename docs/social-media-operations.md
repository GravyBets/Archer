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
