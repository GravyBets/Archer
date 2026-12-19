# Archer private Linux deployment candidate

This is an owner-only staging layout, not an internet-facing production launch. The core listens on loopback 5087, the separate companion gateway on loopback 5094. Use a private mesh VPN with HTTPS (Tailscale Serve, never Funnel), and a private SSH tunnel to the desktop admin page. Do not expose 5087, do not reverse proxy general administrative endpoints, do not open 5094 to the internet. The companion gateway independently requires a validated Auth0 owner token and a one-time P-256 signature from the one owner-approved phone. No API or GitHub key goes to the gateway or phone.

## Before provisioning
- A supported Linux host, .NET 10 SDK for publishing and ASP.NET Core 10 runtime for hosting, systemd, persistent SSD storage, private VPN and SSH key access.
- Review the exact commit and required CI. Keep known-good releases separately. Prepare a replacement machine or encrypted off-host restore.
- Native signed iPhone application: owner-selected Auth0 Native Client ID, configured API audience/scopes, fixed private VPN hostname in Gateway.plist, Secure Enclave key. Apple signing and physical testing are still required.
- Keep branch protection, per-project scoped tokens, provider budgets and owner-only reviews. No generated draft is installed automatically.

## Install a reviewed release
Build with `bash deploy/linux/publish.sh /tmp/archer-release` in a trusted checkout. Record SOURCE_COMMIT with the artifacts. Create distinct non-login system users `archer` and `archergateway`, root-owned release directories under /opt/archer/core and /opt/archer/gateway, and /var/lib/archer/core owned by archer mode 0700. Copy the published files (root owned, read/execute for service users). Install the two unit files from this directory under /etc/systemd/system. Use root-owned mode-0600 environment files /etc/archer/core.env and gateway.env from the examples. Generate a shared 32-byte random bridge key locally; use the same hex value in both files. Keep OpenAI and repo keys ONLY in core.env; do not place them on the gateway or phone.

Start only the core first: `sudo systemctl daemon-reload`; `sudo systemctl enable --now archer-core`; verify `curl --fail http://127.0.0.1:5087/api/health`. Check the journal and stop if startup or state migration fails. If migrating your existing desktop state, stop both old and new processes first, make an independent backup, copy the owner-approved state directory with restrictive permissions, and do not run two writers against it. Reauthorize only intentional work after restart. There is one core writer, no clustered database or automatic failover.

## Private phone access
Connect the server and the iPhone to your private device network with restrictive owner-only ACLs. Configure Auth0 Native app as documented in ios/ArcherMobile; use the exact owner subject and native authorized party, not email or an arbitrary token. Create a hardware key on the signed iPhone and compare its full public fingerprint on both devices. Set the matching ARCHER_COMPANION_DEVICE_SHA256 in gateway.env, along with private hostname, Auth0 settings and bridge key. Set enabled=true only after reviewing this configuration. Start archer-private-gateway and check /health/live locally on 5094.

Use the mesh provider's private HTTPS reverse proxy to forward only to loopback:5094. Configure private HTTPS hostname and verify it matches the signed mobile build's Gateway.plist. For Tailscale Serve, use the current official Serve instructions to configure the local 5094 service and verify it is tailnet-only. Never use Funnel or a public reverse proxy. Default-deny firewall for 5087/5094. For desktop admin use SSH local forwarding e.g. `ssh -N -L 5087:127.0.0.1:5087 <owner-host>` (do not run a competing local Archer on port 5087). Then browse http://127.0.0.1:5087 on the desktop.

If the phone is lost, stop the gateway, revoke the Auth0 session/device, remove its pinned fingerprint, and provision a new one. Restarting the gateway erases outstanding proof challenges. The current gateway intentionally supports one pre-approved hardware key. No remote admin/token-management interface.

## Backup, rollback and health
Set up restic on the host and an owner-controlled encrypted off-host repository, with root-only backup.env and separate recovery password. Initialize and test an actual repository before enabling the optional archer-backup timer. The timer takes a per-file backup of current atomic state; for a consistent release migration/restore, deliberately stop Archer after confirming no paid work is in flight and create a verified offline backup. Verify a restore into a private separate directory before switching. Never restore over the sole live copy. Preserve version and config backups securely and independently of the state backup; the timer excludes secrets. Keep current and prior reviewed software artifacts. Stop services before rollback, verify compatible state and restart core before gateway.

Check service logs, memory/disk, backup status, provider bill and spend safeguards regularly. A rootless sandbox for untrusted generated code requires a separate disposable runner VM; do not enable it on this core/gateway host. This candidate does not yet implement HA, multi-node persistence, automatic certificate/credential recovery, remote push, a real physical-device acceptance test or independent production security review.

## Read-only preflight before accepting production data

After provisioning (and again after every server migration), run the included Go/No-Go check **on the server**, as root. It never starts services, exposes tokens or changes firewall configuration.

```bash
sudo bash deploy/linux/preflight.sh --prepared
# After core and private gateway are running:
sudo bash deploy/linux/preflight.sh --live
```

A successful preflight means only the configured runtime, service accounts, file permissions, paired bridge key, private binding and local health checks passed. **It is not a security audit, a verified public-internet firewall posture, proof of working Auth0/device pairing, or a successful offsite disaster recovery test.** Confirm no public port exposure, the owner's private network ACL, TLS, and an independently restored backup manually. Stop and correct any failure before processing live Archer business or private data.

## Downloadable, tested Linux staging package (never auto-installed)

After **Archer Build** succeeds on a trusted push to protected `main`, the separate **Archer Linux — Verified Private Staging Bundle** GitHub Actions workflow packages the **exact same tested source commit** into the owner-downloadable `Archer-Linux-Staging` artifact. This is only a software bundle: no provider credentials, database, state, approval or remote access are included. The bundle contains the compiled framework-dependent .NET 10 core and separate private gateway, service templates, a read-only readiness check and `SOURCE_COMMIT`. It expires from GitHub Actions after 14 days; download it from your private repository's Actions page when actually provisioning.

Only take the artifact from an official successful run in `GravyBets/Archer`. Verify `SOURCE_COMMIT` against the trusted workflow commit and run `sha256sum -c SHA256SUMS` **before extracting** the bundled tarball. A checksum kept beside a file detects corruption but is not independent proof of authorship; the GitHub Actions run and reviewed commit provide that identity. The outer GitHub artifact download adds another ZIP layer. Do not trust packages sent by email or public websites. Stage the release in fresh owner-restricted directories, retain the prior reviewed release, and stop old workers before migrating any state. Follow the manual systemd and private network steps above. The package does **not** provision the server, install dependencies, apply secrets, open firewall ports or deploy automatically.

The read-only `preflight.sh` now checks that private DNS, Auth0 owner/client identification and device fingerprint values match their exact required formats, not just nonempty placeholders. Even a clean result is not proof of real Auth0 login, phone enrollment, off-site restore or Internet perimeter isolation. Do those acceptance tests before enabling business operations.

## Before moving the Windows Archer history to a server

**Do not migrate or reinstall the owner state by guessing which Data folder is active.** Visual Studio Archer can use `Archer.MissionControl/Data/archer-state.json`, while the standalone installer uses `%LOCALAPPDATA%/Archer/Data/archer-state.json`. Different instances can contain different conversations, missions and approvals. Only migrate one explicitly selected verified snapshot; never overwrite a newer file with a stale copy or blindly merge JSON arrays.

At home, pull the reviewed `main` and **double-click `tools/Archer-CheckData.cmd`**. It runs the checked-in read-only PowerShell audit and leaves the results on screen. For advanced use, run `powershell -NoProfile -File tools/Check-ArcherState.ps1` from the checkout. It reads but does not print saved content, reports which data files exist and whether their histories differ, and warns if Archer appears to be listening on port 5087. It **does not** create a backup, change permissions, copy anything, or upload data to GitHub. If there is more than one different state file, stop and reconcile which is truly active before migration. Also verify the installer has not created a second data folder. The check may display local filesystem paths but not credentials or conversation text.

When ready to migrate, deliberately stop Archer and all voice/helper processes, take an **encrypted off-machine backup** of the selected original data folder, perform a test restore into a separate private location, and verify content counts before starting the new host. Never include the source state in a GitHub issue, pull request, email, chat upload or installer artifact. Running two processes against copied state is not synchronized, and the destination's startup recovery deliberately pauses potentially paid work. Keep the original snapshot until the new server is verified.

## Comparing and preserving both Windows conversation histories

If the local data check reports **different** installed and Visual Studio state files, keep both originals and private offline backups. Do not overwrite them or hand-edit JSON. The Visual Studio copy is authoritative for existing project permissions and draft development tasks; the standalone installation may contain additional historical chat.

From the reviewed repository checkout, double-click `tools/Archer-PreviewMerge.cmd` for a **read-only preview**. This compiles a local .NET utility and compares conversation-entry IDs without printing their text or uploading anything. It reports potential duplicates, discrepancies in mission records, total historical messages, and whether older messages exceed the 100-entry active chat window. A missing source or conflicting message ID stops safely.

With Archer stopped, an advanced opt-in run `dotnet run --project Archer.StateMerge/Archer.StateMerge.csproj --configuration Release -- --prepare` creates a **new** local `Archer-Merge-Review` folder on the Desktop. It refuses to overwrite an existing folder, and creates `archer-state.json` containing the Visual Studio project's state plus up to 100 newest unique conversation entries; a separate `conversation-archive.json` contains every distinct historical conversation entry. It deliberately **does not merge** differing missions, projects, coding batches, credentials, usage or approvals. The full original states remain untouched and separately backed up. This review folder is sensitive, unencrypted data: never upload it to GitHub, this chat, email, or a third-party service. Do not install the proposed file until its counts and source provenance have been checked.

This is an offline migration preparation tool only: no background paid operations, no server changes, no automatic deployment and no claim that all divergent mission details are safely merged.


## DigitalOcean first boot: core-only cold acceptance

For the initial Ubuntu 24.04 x64 Droplet (2 vCPU, 4 GB RAM, 80 GB SSD), use SSH key authentication from the owner's personal computer. Do not configure access from an employer device or bypass its network policies. Provision only after selecting a reviewed release with successful CI. Apply Ubuntu security updates and install the supported ASP.NET Core 10 runtime following Microsoft's Ubuntu instructions (https://learn.microsoft.com/dotnet/core/install/linux-ubuntu-install). Both .NET shared runtimes must be 10.0.16 or a later 10.0 security patch; the December 8 advisory GHSA-jhxf-6qff-p2jg affects earlier releases. The gateway package references explicitly pin the patched cryptography dependency. Recheck current package and runtime security advisories before going live.

Use the official GitHub staging artifact from a reviewed protected-main workflow, verify its checksum and source commit as above, and extract into a fresh private directory. Use these scripts from the same reviewed source checkout (not a different branch or untrusted generated draft). On the new personal server, with the extracted release directory containing SOURCE_COMMIT and core/:

```bash
sudo bash deploy/linux/stage-core.sh /path/to/extracted-release EXACT_REVIEWED_COMMIT_SHA
sudo bash deploy/linux/core-readiness.sh --prepared
sudo systemctl enable --now archer-core.service
sudo bash deploy/linux/core-readiness.sh --live
```

Replace both placeholders. Stop on any failure. The staging script refuses existing core directories, service identities and configuration, installs only the core into root-owned code and an empty 0700 state directory, installs the blank root-only configuration template, and reloads systemd without starting it. It does not extract archives, install software dependencies, provision infrastructure, overwrite existing state or configure a firewall. Partial installs require manual review; do not delete existing data to rerun.

The core service starts at boot and restarts on process failure. The cold check verifies blank credentials, exact service template, absence of overrides, patched runtimes, code/state permissions, loopback-only listener and local health. It deliberately does not require the private gateway, phone enrollment or restic credentials yet; these must pass the separate full preflight before production. Cold acceptance is for a fresh empty state only, never a restored owner state. From the personal Windows PC, use a key-authenticated SSH tunnel with local port 5087, or an unused port if needed (note that the current local-owner Origin guard expects port 5087 for privileged writes). Stop any competing local Archer before using port 5087. Never expose the core port or share the tunnel.

Before enabling AI credentials, verify reboot recovery, firewall rules and an encrypted backup/restore with synthetic state. For migration, stop both source and destination, confirm active Windows data and all in-flight work, retain independent encrypted copies of both state folders, and disarm existing recurring research and development authorizations before copying. Do not start restored state until explicitly reviewing all saved authorization and spending records. The cold readiness command is intentionally not a live-production gate after credentials are added. Only after these checks, configure provider keys and private phone access, run the full preflight, and separately authorize scheduled work.

The first-install and readiness shell scripts are covered by syntax and static contract checks. Their actual systemd/SSH behavior requires testing on the provisioned personal server. No managed database is required for the initial single-process test; persistent JSON state remains single-writer and is not a production HA database.

## First-dollar handoff (core only, after cold acceptance)

The verified main-only bundle now includes all three cold/activation readiness utilities in `setup/`. With the trusted archive extracted and its exact SOURCE_COMMIT verified, the cold sequence can use `sudo bash setup/stage-core.sh "$PWD" EXACT_REVIEWED_COMMIT_SHA` and `sudo bash setup/core-readiness.sh --prepared` from the extracted release root. Keep the reviewed scripts and their unit/template files together. Earlier staging bundles may lack the new scripts; use the corresponding exact source checkout instead.

After cold acceptance and before adding any credentials, select and back up the active Windows state and usage ledger. Stop both source and destination; pause/cancel old paid authorizations from the source UI before backing up and transferring the reviewed snapshot. No copying over the sole backup or deleting a usage ledger to reset a limit. Transfer private state only through the owner's private machine-to-server access with mode 0700 directory and mode 0600 files, owned by archer:archer.

For a new GeoShift-only activation, review `core-geoshift.env.example` and enter only the intended per-repository read/write credentials and dedicated API key locally into the root-only core.env. Do not share or commit them. Do not overwrite unrelated existing configurations. Keep the self-development, standalone sandbox and phone integrations disabled on the core host. Only after reviewing the intended scope and old saved authorizations set the two explicit project flags true. While the service is stopped, run:

```bash
sudo python3 setup/geoshift-activation-readiness.py
```

It reads but never prints keys or contents, checks the stopped core, exact single-repo configuration, distinct per-repo token presence, private state modes and saved active authorizations; it reports ambiguous cost history without releasing reserve. A pass does NOT verify live token permissions, actual provider costs, independent CI, true backup recovery, or firewall isolation. It does not update configuration, stop/start services, upload anything or contact a provider. Use a fresh isolated state for a first pilot only if the owner explicitly preserves existing histories and reconciles spending first.

After starting via the private SSH tunnel, open Business Dashboard > First-dollar sprint. Prepare the target date: Archer saves an inactive bounded GeoShift development objective and a separate inactive market-validation mission, without changing existing project permissions. Check local readiness, then use Developer and Mission Control to independently authorize work within the existing caps. Verify live source/CI with the existing repository verification action first. AI-budget exhaustion now defers background claims without using up new planning or research attempts; authorizations still expire and actual reservations still independently enforce request estimates. No automatic restart or extension of authorization beyond previously approved scope.

The handoff deliberately does not implement a payment integration, contact any prospect, create a GitHub issue, modify GeoShift, merge or deploy a draft. Actual customer payment must be collected and verified by the owner; manually recorded revenue is not proof of settlement.

## Archer Pocket — private iPhone Home Screen app (no Apple signing)

This is a separate, opt-in browser client for the exact same scoped companion
API, not the old GitHub Pages login-only preview. Use the current reviewed
Linux staging bundle. The source does not install or turn on anything by itself.
The native signed app is still supported by the default native-only mode.
Neither mode exposes the desktop dashboard or arbitrary core endpoints.

**Cost and trust:** No Apple Developer membership or additional web hosting
is required. The current transport uses Tailscale Serve with owner-only ACLs;
check the provider's current plan terms. The free Personal plan is for
non-commercial use, so use it only for eligible personal testing; get explicit
owner approval for any paid business networking plan before commercial use.
Never enable a paid plan, Funnel, public proxy or new public firewall port as a
shortcut. Model messages use the existing core allowance and caps.
The browser key is non-extractable WebCrypto, not attested Secure Enclave
hardware. Safari or deleting/reinstalling the Home Screen app can erase it.
Auth0 tokens stay in memory; no private data is intentionally cached offline.
No APNs/push, background voice, budget-changing UI or merge/deploy API.

### One-time personal device setup

1. Use the private device network on the server and iPhone. In the network
   administration console, ensure access is restricted to only your personal
   devices, enable HTTPS certificates, and choose the exact server
   `*.ts.net` hostname. Review current Tailscale Serve instructions
   (https://tailscale.com/docs/features/tailscale-serve); do not use Funnel.
   No general admin endpoint is proxied. Keep SSH and the existing firewall.
2. In the existing Auth0 **Archer Pocket Dev** SPA registration (not the
   Native registration), add the exact `https://YOUR_PRIVATE_HOST/` to
   Allowed Callback URLs and Allowed Logout URLs, and the exact
   `https://YOUR_PRIVATE_HOST` to Allowed Web Origins. Preserve any
   existing configuration, but never add wildcards. Confirm that the API
   audience is `https://archer.example/api/dev`, the owner account is the
   exact Auth0 database user and the SPA can request
   `conversation:read conversation:write`. No client secret in browser code.
3. On the personal server, extract the reviewed bundle into a fresh private
   directory and verify the checksum/commit as above. Run the new first-install
   helper with the exact commit. It asks for only the private hostname, SPA
   public client ID and exact owner user_id, creates a separate service
   account/config, and stages *enrollment-only* Pocket; the running core and
   all paid-operation settings are untouched.

   ```bash
   sudo bash setup/stage-pocket.sh "$PWD" EXACT_REVIEWED_COMMIT_SHA
   sudo systemctl start archer-private-gateway.service
   curl --fail http://127.0.0.1:5094/health/live
   # After confirming no other Serve configuration and private ACLs:
   sudo tailscale serve --bg http://127.0.0.1:5094
   sudo tailscale serve status
   ```

   Confirm the proxy says tailnet-only HTTPS, not public. Verify from the
   iPhone using its private network. Never forward 5087 or 5094 directly.
   From an unapproved/off-network device, the private URL must not be reachable.
4. On iPhone Safari, open the private URL, use Share → Add to Home Screen,
   then open **Archer from its Home Screen icon** before signing in.
   Tap Prepare this device after login and compare/copy the *full* raw
   P-256 SHA-256 fingerprint to the server. No data or AI access exists in
   enrollment-only mode; an Auth0 session is not approval. Do not copy the
   old GitHub Pages SPKI fingerprint into this configuration.
5. In the desktop UI verify no current paid or development work is in flight.
   Pause recurring work if needed, ensure the private state backup and recovery
   are verified, then deliberately stop the services. Run the approval helper
   from the same trusted release. It makes private, non-overwriting backups
   of both configurations and changes only the bridge key and pinned browser
   fingerprint/activation mode; it never touches state or authorizations.
   Do not put the fingerprint or credentials in public GitHub issues.

   ```bash
   sudo systemctl stop archer-private-gateway.service archer-core.service
   sudo python3 setup/approve-pocket.py
   sudo systemctl start archer-core.service
   sudo systemctl start archer-private-gateway.service
   sudo bash setup/preflight.sh --live
   ```

   Stop on failure. Full preflight includes backup configuration and does not
   prove working phone authentication or network isolation. Do not use it as
   a shortcut around missing backup/ACL checks.
6. Open Archer on the approved iPhone, tap Check connection, and confirm shared
   conversation, work progress and inbox. Start with a **read-only** refresh,
   then send one short message only if authorized under the current AI budget.
   Verify it appears in the original desktop conversation and reconcile usage.
   Check interrupted-request status instead of sending again. Confirm signing
   out clears the UI and another browser cannot read the data. Only after the
   acceptance test and review enable the gateway service for boot.
   (Cost and approval controls remain on the desktop.) Keep a known-good backup.

### Revocation

Stop the gateway promptly if the phone is lost, disable its private-network
access, revoke Auth0 sessions, and remove its approved key. Do not keep running
a gateway with stale approval or reuse a fingerprint from a different app
origin. The first-install helper intentionally refuses existing gateway paths
and accounts; replacement/re-enrollment requires a reviewed stopped-service
reconfiguration. The browser mode and native mode cannot run simultaneously
in this gateway. Review the two root-only before-pocket config backups for
rollback; never revert the usage/state ledger as a way to reset limits.

## Owner-approved update and self-development pilot

These **optional** tools are not invoked by staging, CI, Archer, the phone or a
timer. No new spend authority, sudo privilege, public port, service definition,
or repository bypass is granted. Install only after review and the independent
tests; the first actual server deployment still requires owner acceptance.

### Stage A: isolated inbox-only self-development

**Current candidate:** the previous PAT-based steps in Stage A are historical. Do not run the old activation helper against this version. See [the dedicated GitHub App identity contract](../../docs/ARCHER_GITHUB_APP_SELF_DEVELOPMENT.md); live activation is not included in this change.

Review `ARCHER_SELF_DEVELOPMENT.md`. In Development, register the protected
Archer project if it is not already registered; validate the fixed build profile
and set a conservative daily coding attempt limit (e.g. two). Confirm private
Archer main branch protection (no agent bypass; required pull request checks),
and use two distinct, Archer-only fine-grained PATs. Read token: Contents Read,
Pull requests Read, Actions Read; write token: Contents Read and write and
Pull requests Read and write, Actions Read if needed by the existing engine.
Do not grant workflow write, administration, or release-controller access.
A Contents-write credential may be able to merge if GitHub rules permit; a
token owned by the same account is not a distinct security principal. Verify
that protected main cannot be updated or merged by the worker's principal
(for enforceable separation, use a dedicated agent identity/app and owner-only
merge rules). If this cannot be independently established, leave the pilot
disabled. Review actual permissions and rules, not token names. Never copy the API or GitHub keys into a prompt.

Pause paid AI in Business Dashboard, pause/cancel all recurring authorizations,
and check no request/receipt is pending. Create and independently verify an
encrypted, off-server backup of state. From the reviewed package, stop both
services only when idle, then run:

```bash
sudo systemctl stop archer-private-gateway.service archer-core.service
sudo python3 setup/enable-self-development.py
# Follow the local private credential prompts; explicit ENABLE_INBOX_PILOT.
sudo systemctl start archer-core.service
sudo systemctl start archer-private-gateway.service
sudo bash setup/preflight.sh --live
```

If the helper rejects the existing project/configuration, don't loosen the
policy or edit state manually. Investigate the protected profile and restart
the known-good services; the helper doesn't restart them. The unchanged
original config is preserved in root-only `core.env.before-self-pilot` when
activation succeeds. Only the existing JavaScript inbox module is opted in.
There is no permission to modify core, secrets, CI, tests, updater or installer.
Other project permissions and the existing AI cap remain unchanged. Keep paid
AI paused until the owner reviews the result. For a first bounded objective,
ask Archer to improve an inbox empty-state message; review the exact diff and
CI before approving or merging. UI JavaScript can access the local owner UI,
so a path allowlist is not a sandbox or a substitute for human code review.

### Stage B: release controller (direct download, no artifact transfer per update)

One-time setup: from an **independently reviewed and hash-verified** package,
install the controller and its read-only state-parser dependency under a
root-owned directory independent of the running application. Never install
this tool from an unapproved self-development draft. Keep an independent
copy of the reviewed controller and the existing service templates.

```bash
sudo install -d -m 0700 -o root -g root /usr/local/lib/archer-release
sudo install -m 0700 -o root -g root setup/approved-release.py /usr/local/lib/archer-release/
sudo install -m 0600 -o root -g root setup/geoshift-activation-readiness.py /usr/local/lib/archer-release/
```

Before the first controlled release, install this **exact, independently
reviewed** root-owned start condition on both existing units. It does not
restart either service or grant Archer permission to change service settings.
Review any existing overrides first; do not overwrite an unrelated file.

```bash
for unit in archer-core.service archer-private-gateway.service; do
  sudo install -d -m 0755 -o root -g root "/etc/systemd/system/${unit}.d"
  printf '%s\n' '[Unit]' 'ConditionPathExists=!/opt/archer/.release-start-blocked' |
    sudo install -m 0644 -o root -g root /dev/stdin "/etc/systemd/system/${unit}.d/90-archer-release-guard.conf"
done
sudo systemctl daemon-reload
```

The controller requires this exact drop-in to be loaded, with no other
overrides or pending daemon reload. The original cold-staging readiness
script deliberately rejects all overrides; use its original cold-staging
checks before enabling this release pilot, not as a post-release acceptance
test. Do not install an override from an unreviewed candidate.

Create a **third**, separate fine-grained GitHub token for GravyBets/Archer,
Actions read only (and GitHub's implicit metadata read). No Contents write,
pull request write, workflow write, admin or deploy access. Store it only in
`/etc/archer/release-read-token` (root:root 0600) using a hidden local prompt.
Never put it in core.env or gateway.env, GitHub, chat, or command arguments.
The controller reads it solely for GitHub API metadata and the download
redirect. No API bearer is forwarded to the signed artifact URL.

For each release, review the complete merged main diff and state backward
compatibility. Reject schema migrations or incompatible changes for this pilot.
Find the exact successful **push** Archer Build run, trusted packaging run,
artifact ID and SHA256 digest in GitHub. Record the actual installed core and
gateway source IDs separately (currently may differ). Never use latest,
a draft branch, an unreviewed commit, or the agent's proposed approval.
Confirm no pending receipts or work, pause paid AI, and retain a current
independent encrypted backup. Then a root owner runs this one command with
the exact values substituted (the controller prompts for explicit approval
after retrieving and verifying the package):

```bash
sudo python3 /usr/local/lib/archer-release/approved-release.py apply \
  --commit APPROVED_MAIN_SHA --sha256 APPROVED_ARTIFACT_ZIP_SHA256 \
  --build-run BUILD_RUN_ID --package-run PACKAGING_RUN_ID --artifact ARTIFACT_ID \
  --previous-core INSTALLED_CORE_SHA --previous-gateway INSTALLED_GATEWAY_SHA
```

Downloads go directly to the server, not through Windows. The controller
checks the repository, workflow identity, build event, exact source commit,
artifact metadata/digest, outer ZIP, inner TAR digest and safe bounded archive
members. It never executes candidate setup files or replaces service units,
configs, credentials, network settings, provider budgets, state or usage
ledgers. It checks quiet state before/after stopping the two services and
requires paid AI paused. It takes a fresh local encrypted restic snapshot
and verifies a separate restore byte-for-byte, then replaces the two published
directories while both services are stopped. The controller flushes the
candidate files to disk before moving live code and durably blocks both
systemd units from starting during the directory transition. The block is
removed only after both installed source identities match the approved
commit. It starts core then gateway and checks health and exact loopback
listeners. Previous code remains under
`/opt/archer/.release-<commit>/previous-*`. A normal failed backup/install/health
check attempts to restore previous code and restart both services; **never**
restore prior usage/state automatically, since that could lose spending records
or customer data. Check phone data and two-way messaging, desktop UI, CI,
service health and the actual bill before unpausing AI. Core health is not
a functional acceptance test.

Important limits: this is a first owner-operated release pilot, not an automatic
merge, unattended deployment, signed release attestation, remote update API,
or power-failure-atomic multi-directory switch. A root-controlled transaction
marker remains after incomplete recovery, abrupt kill or power loss. The
persistent start condition prevents a mid-swap reboot from starting a mixed
or partially installed pair. After a complete pair is in place but before
health checks finish, a reboot can start that complete, owner-approved pair;
it has not yet passed acceptance. A mid-swap failure requires owner-operated
recovery, not an automatic boot-time recovery. Do not manually remove the
start block or transaction marker. Do not enable paid AI or begin another
release until resolved. If interruption
occurs before commit, use:

```bash
sudo python3 /usr/local/lib/archer-release/approved-release.py recover
```

Type RESTORE_PREVIOUS to restore the recorded previous **code only**. If
recovery itself fails, it retains the marker and backups for manual diagnosis.
Never delete the marker to bypass an incomplete transaction. Do not run root
setup from the candidate.

If the new pair passed startup checks but fails later functional acceptance,
review backward compatibility with the **current** state, pause AI, disarm
work and resolve pending receipts. The owner may explicitly revert a committed
release to the exact retained previous pair without downloading another
artifact:

```bash
sudo python3 /usr/local/lib/archer-release/approved-release.py rollback \
  --current INSTALLED_RELEASE_SHA --previous-core RETAINED_CORE_SHA \
  --previous-gateway RETAINED_GATEWAY_SHA
```

The controller verifies both currently installed source markers and both
retained source markers; it refuses changed, missing or unsafe retained files.
It copies the earlier pair into a separate root-owned rollback transaction,
preserves the original retained files, verifies a fresh encrypted backup of
current state, and uses the same guarded directory transition. A failed
rollback attempts to restore the pre-rollback pair. An interrupted rollback
uses the same owner-operated recover command. No old state or usage ledger is
automatically restored. Do not use this code-only rollback for incompatible
state migrations. Keep independent backups and manually test phone/desktop
functionality before resuming paid AI.

Local backup snapshots are not an off-server disaster recovery solution; keep
independently verified encrypted copies and the recovery password separately.
Artifact expiration, outdated credentials, provider schema changes, missing
state, incompatible unit configuration or active spend may stop the update.
No real server or live provider was used by the synthetic release tests.


### Optional Pocket review acceptance (disabled by default)

Pocket reports work and saved daily briefings without any new notification provider or permissions. The separate review button only accepts an exact, disarmed, independently verified GeoShift draft in Archer's local records. It cannot merge, deploy, activate self-development or alter spending. It requires an explicitly granted Auth0 API scope `review:accept` in addition to existing read/write and approved device proof, and `ARCHER_COMPANION_REVIEW_ENABLED=true` in **both** private service environments. Leave the flag absent unless the owner separately approves enabling this capability. Existing Pocket tokens do not gain it automatically. Test owner sign-in and denial of ungranted scope before enabling; a stale/changed draft is refused, and acceptance may allow preauthorized dependent work. No public ingress or Auth0 admin credentials are required.

### Optional local health checks

The verified release bundle includes `setup/health-probe.py`. It checks the fixed loopback core and Pocket health endpoints, their unit states, and free space on the state volume; results contain only booleans and no credentials or application data. Run `python3 setup/health-probe.py` (or add `--core-only` for a deliberately inactive Pocket). A failing probe does **not** restart services, replay a paid request, delete state, or try to repair the firewall.

For an owner-approved periodic monitor, install the root-owned probe at `/opt/archer/ops/health-probe.py` and its companion `archer-health-probe.service` and `archer-health-probe.timer` in `/etc/systemd/system/`; then explicitly enable the timer. It performs a local, unprivileged check every five minutes and records results in the systemd journal. It is intentionally not installed or enabled as part of staging or updating. Existing core/gateway units already have crash restart behavior; interrupted/uncertain paid work remains subject to the existing recovery rules.

