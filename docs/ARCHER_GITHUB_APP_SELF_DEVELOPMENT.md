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
2. Add an independent active ruleset targeting exactly main and the dedicated
   disposable `archer-app-acceptance-base` branch that restricts updates
   to repository administrators (the owner); the self-development App must
   not be on its bypass list. Do not add a bypass to the existing classic
   protection. Verify actual rules and app installation access as the owner.
   If owner-only updates cannot be established, do not activate self-work.
3. The enrollment helper proves on the disposable acceptance branch that
   the app can create a draft but cannot update or merge the protected base.
   It adds a non-functional comment to a unique probe branch, creates a draft,
   verifies the draft bot identity, makes only that probe ready to review,
   checks that merge is denied, then closes the probe and deletes its source
   branch. Independently verify owner merges still require the existing CI gates. Do not test unauthorized
   writing by trying to alter the real main branch.

The app's private key is a high-value secret; do not expose it to an AI prompt,
client, logs, repository, release artifact, or shared machine. Install it as
root-owned, group-readable only by the core service account, mode 0640, at
/etc/archer-app/self-github-app.pem with protected parent directory and an
independent secure recovery/revocation plan.

## Owner-only enrollment

The normal protected project profile and exact inbox-only file opt-in remain
required. No new project scope, test editing, runtime privileges or release
authority is granted. The new configuration uses:

    ARCHER_SELF_GITHUB_APP_ID=<numeric App ID>
    ARCHER_SELF_GITHUB_INSTALLATION_ID=<numeric installation ID>
    ARCHER_SELF_GITHUB_RULESET_ID=<numeric active update ruleset ID>
    ARCHER_SELF_GITHUB_APP_APPROVED=true

The last flag is an owner attestation after independently checking the
installation scope and merge-denial rules; it is not live evidence. The key
file must exist. Existing scoped Archer PAT settings and global PATs must
remain absent; the earlier PAT activation helper must not be run. Do not type credentials into Archer or chat.

The updated `setup/enable-self-development.py` is delivered in the reviewed
Linux package alongside its state-parser dependency. Run it only from a
hash-verified owner-approved release, never from a proposed draft. The
`--verify-only` mode checks the App identity, single selected installation,
actual repository inventory, narrowed grants and active main update rule
by querying GitHub; it creates and revokes short-lived verification tokens
but does not write the repository or change local configuration.

After verifying the owner-only ruleset and creating an encrypted verified
off-host backup, pause AI and recurring authorizations, reconcile pending work,
confirm both services are idle, then stop both services. Run the helper with
the same numeric IDs and root-only staged PEM, replacing placeholders with
the reviewed values:

```bash
sudo python3 setup/enable-self-development.py \
  --app-id APP_ID --installation-id INSTALLATION_ID \
  --ruleset-id RULESET_ID --key-file /private/staged/key.pem \
  --installed-commit EXACT_INSTALLED_COMMIT
```

The helper verifies the installed source identity, private file ownership,
idle state, old configuration and fixed project profile. Its explicit
`ENABLE_INBOX_APP` confirmation requires independent owner verification. The isolated test must
pass before any key or environment settings are installed. It deliberately
attempts a direct update and a merge only on the disposable branch; if either
is allowed unexpectedly, it stops without enrollment.
It retains root-only `/etc/archer/core.env.before-self-app`, stores the key
under a separate root-owned service-readable directory, and does not restart
services or authorize work. It checks the active update rule again whenever
the core mints a fresh writer token, but cannot independently see the rule's
bypass list. If any step fails, do not relax the checks; keep paid AI paused
and restore the known-good setup before restarting. Keep the key in a
secure recovery location outside the repo and remove the staged copy after
successful enrollment. Release installation stays separate through the
root-owned, explicitly approved controller.

## Tests

The existing DevelopmentBatchChecks command now also runs synthetic App
credential checks: RSA signing and claims; exact exchange URL and narrowed
request; separate read/write cache; refresh; rejection of wrong repositories,
permissions, expired or missing scope responses; no PAT fallback. No real
private key or live GitHub API is used. The Python controller tests also cover the preflight's exact scope, missing rule, invalid installation, extra repository/permission, rejection of legacy owner tokens and isolated
acceptance including unexpected write success, merge success and wrong PR base. The normal complete CI matrix and live isolated branch acceptance are still required.

Official references:
- https://docs.github.com/en/apps/creating-github-apps/authenticating-with-a-github-app/generating-a-json-web-token-jwt-for-a-github-app
- https://docs.github.com/en/apps/creating-github-apps/authenticating-with-a-github-app/generating-an-installation-access-token-for-a-github-app
- https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/managing-rulesets/available-rules-for-rulesets
