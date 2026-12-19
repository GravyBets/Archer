# Controlled Archer self-development

This replaces the retired scheduled self-work workflow with the same managed-project engine used for other projects. It is disabled by default. Archer can prepare and verify changes to its own repository; it cannot authorize its own scope, approve its own release, or install itself.

## Configure the pilot

Self-development requires a dedicated GitHub App instead of an owner PAT.
Follow the [App identity and enrollment guide](docs/ARCHER_GITHUB_APP_SELF_DEVELOPMENT.md).
Never reuse a personal access token for Archer's own repository.

In Mission Control, open Work → Project settings → Archer permissions →
Register protected Archer project if it has not already been registered.
The preset uses GravyBets/Archer, cumulative workspaces and fixed Archer Build
verification steps. The owner enrollment helper initially enables only
`Archer.MissionControl/wwwroot/js/inbox.js`; it does not expand the compiled
allowlist, permit new files, amend tests, merge changes, or deploy the app.
After independent branch protection and an approved installation, authorize
one bounded inbox objective. No paid self-mission is initiated by registration.

## Candidate review and rollback preparation

A completed cumulative self-mission retains the original default-branch source commit, draft PR identity, current exact head and task evidence. Recheck self-development candidate from Mission Control. It refuses active, incomplete, unapproved, changed or non-draft candidates and queries independent CI again. It displays a source baseline, exact draft head and comparison. CI verification is not proof of correctness or release authorization.

Review the whole diff and all workflow checks before manually approving/merging. Retain the exact installed known-good package and back up local state before any installation. The baseline commit is a source recovery reference, not an assertion about the actual installed version or an automatic rollback package. Existing Windows installer rollback tests are separate; no new release installer, actual deployment or live rollback has been exercised by this feature.

The old GitHub scheduled self-work workflow is intentionally retired. Its historical tools remain for reference and existing tests; the claim job cannot execute. Use the protected project path only.

## Remaining work

A live owner-configured pilot with a real model key and a dedicated, scoped GitHub App is required. Expand the self-development scope only by human-reviewed policy changes, with independent verification. Actual signed release packaging, version-aware rollback orchestration, broader repository intelligence and remote operations are separate milestones. Do not claim that Archer has autonomously modified or upgraded its running instance merely because its self-development implementation passes synthetic checks.

