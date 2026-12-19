# Dedicated identity for the Archer self-development pilot

Status: implementation candidate; **do not activate or install this candidate
until CI, independent branch policy, owner review and release approval pass.**
The old running release will not read these new app settings.

## Boundaries

Archer's self-development worker must not use a PAT belonging to the human
owner. The app authentication path is pinned to GravyBets/Archer (GitHub
repository id 1459480776) and refuses existing scoped Archer PATs and global PAT
fallbacks. GeoShift and other registered projects retain their existing
credentials. The app key is never passed to the language model or phone.

Use a dedicated, private GitHub App installed on **only this repository**.
App repository permissions: Actions read, Contents read/write, Pull requests
read/write, Metadata read. No Administration, Actions write, Workflows write,
Secrets, Deployments, or organization permissions. No webhooks or user
authorization callback are needed for installation token authentication.

The core generates an RS256 app JWT for a fixed HTTPS installation token
endpoint; it requests one repository and the smallest read or write grant
needed by the caller. It verifies the response's exact repository id/name,
permissions and expiry, caches the two token modes separately in memory, and
refreshes before expiry. It refuses absent scope evidence, extra privileges,
expired tokens, invalid key material and unsuccessful responses. No token is
logged or stored in state.

**A Contents-write GitHub App token can potentially merge.** Authentication
does not itself restrict refs or merges. Before any key is installed:

1. Keep the existing classic main protection, including required pull requests,
   both independent GitHub Actions checks, up-to-date branches, no bypass,
   no force pushes, and no deletions.
2. Add an independent active ruleset targeting only main that restricts updates
   to repository administrators (the owner); the self-development App must
   not be on its bypass list. Do not add a bypass to the existing classic
   protection. Verify actual rules and app installation access as the owner.
   If owner-only updates cannot be established, do not activate self-work.
3. In a separate disposable test repository/branch, prove the app can
   create a draft but cannot update or merge the protected base, and that
   owner merges still require the existing CI gates. Do not test unauthorized
   writing by trying to alter the real main branch.

The app's private key is a high-value secret; do not expose it to an AI prompt,
client, logs, repository, release artifact, or shared machine. Install it as
root-owned, group-readable only by the core service account, mode 0640, at
/etc/archer/self-github-app.pem with protected parent directory and an
independent secure recovery/revocation plan.

## Owner-only configuration contract (not an activation procedure)

The normal protected project profile and exact inbox-only file opt-in remain
required. No new project scope, test editing, runtime privileges or release
authority is granted. The new configuration uses:

    ARCHER_SELF_GITHUB_APP_ID=<numeric App ID>
    ARCHER_SELF_GITHUB_INSTALLATION_ID=<numeric installation ID>
    ARCHER_SELF_GITHUB_APP_APPROVED=true

The last flag is an owner attestation after independently checking the
installation scope and merge-denial rules; it is not live evidence. The key
file must exist. Existing scoped Archer PAT settings and global PATs must
remain absent; the previous PAT activation helper is superseded for this
candidate and must not be run. Do not type credentials into Archer or chat.

A follow-on owner-reviewed activation helper must preflight idle state,
paused paid work, verified recoverable backup, correct app identity and
protected file ownership, preserve existing GeoShift settings, and restore
known-good configuration if activation fails. Release installation stays
separate through the existing root-owned, explicitly approved controller.
No new automated merge, installation, paid authorization, or public ingress
is part of this change.

## Tests

The existing DevelopmentBatchChecks command now also runs synthetic App
credential checks: RSA signing and claims; exact exchange URL and narrowed
request; separate read/write cache; refresh; rejection of wrong repositories,
permissions, expired or missing scope responses; no PAT fallback. No real
private key or live GitHub API is used. The normal complete CI matrix and
live disposable-repository acceptance are still required.

Official references:
- https://docs.github.com/en/apps/creating-github-apps/authenticating-with-a-github-app/generating-a-json-web-token-jwt-for-a-github-app
- https://docs.github.com/en/apps/creating-github-apps/authenticating-with-a-github-app/generating-an-installation-access-token-for-a-github-app
- https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/managing-rulesets/available-rules-for-rulesets
