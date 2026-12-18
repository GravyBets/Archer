# Private desktop access — owner experience and security boundaries

## User experience

The server is the sole source of truth. Open **Archer (Server)** on a personal
Windows workstation to see the existing full Archer interface and shared history.
Use **Archer (Disconnect)** to close the managed desktop connection without
stopping Archer's server or authorized background work.

This first stage automates the already-established SSH port forward; it is not a
new application login or a production Auth0 desktop session. Windows OpenSSH's
agent manages the existing owner credential. No passphrase, API key, GitHub
token or Auth0 token is stored in the launcher/configuration. The local HTTP UI
remains available to software with access to the trusted workstation while the
tunnel is connected; do not use it on shared machines.

### One-time setup (owner only)

Use the existing verified SSH identity, approved hostname/IP and owner
username. Verify the server host key independently before accepting it for
the first time. Never disable host-key verification. If the Windows OpenSSH
Client is missing, provision it through Windows Optional Features first.

If Windows' ssh-agent has not been started, the owner may opt in using
Administrator PowerShell:

```powershell
Set-Service -Name ssh-agent -StartupType Automatic
Start-Service ssh-agent
```

Then use ordinary PowerShell under the **personal Windows user account**:

```powershell
ssh-add PATH_TO_EXISTING_OWNER_KEY
```

Enter the key's existing passphrase in ssh-add's local prompt. The Windows
account-bound agent handles the credential; if the key is no longer loaded,
unlock it again. Do not put a passphrase into scripts or shortcuts. Keep an
independently protected backup and avoid enabling the agent on shared devices.

From the independently reviewed copy of the two scripts, run the installer:

```powershell
.\tools\Install-ArcherRemoteShortcut.ps1 -SshHost APPROVED_HOST -SshUser OWNER_USERNAME -IdentityFile PATH_TO_EXISTING_KEY
```

This creates two per-user desktop shortcuts and settings containing only the
host, username and identity-file path. It does not modify SSH config, authorize
new keys, transfer data, open the server firewall, modify credentials, launch a
second local Archer core or install a server release. It refuses to overwrite
existing shortcuts or settings. The launch command uses the normal desktop
port 5087 because the core checks that exact origin for many owner actions.
A different local port would not reproduce full desktop functionality.

Close a prior manual tunnel or old local Archer instance first. The launcher
does not kill unrelated processes. It verifies the SSH process executable,
exact arguments, owner identity, start time, exclusive localhost listener and
Archer health response before opening the browser. No direct HTTP fallback.
The Disconnect action only stops its own matching local SSH process, not the
server; background authorized work is unaffected. A machine or local process
with the owner's Windows privileges is already in the workstation trust
boundary, so these checks are not protection from a compromised Windows account.

The independent Windows CI performs offline PowerShell 5.1 parsing, creates
actual temporary shortcuts, verifies public connection metadata and tests
rejection of mismatched listeners, processes and arguments. A real workstation
connection, host key/agent compatibility and browser acceptance are still
required. It does not make a paid AI call or contact a live server. Exact
runtime command-line formatting may vary between SSH/Windows versions; the
launcher deliberately fails closed if it cannot recognize the process.

## Next stage: real app login, remembered session, full desktop capabilities

The current server binds its full desktop core to loopback only. Pocket's
authenticated gateway is a deliberately narrower owner/device-scoped API.
Do NOT forward the entire desktop UI or raw /api/state through Pocket, and do
not turn the Tailscale endpoint into a public ingress. Adding a web login screen
alone is insufficient: every forwarded operation must independently authorize
the owner, device, scope and exact request. No raw forwarding to a user-supplied
path, URL or method.

Inspection of the consolidated Archer release candidate
6f887784215eadbf7adc09c50496fb28b4e08839 found 88 literal core HTTP endpoint
declarations (31 GET, 52 POST, 5 DELETE). The number is an inventory of source
declarations, not an assertion that each route is active or safe to expose.
Several GETs are local administration or state access, not just innocent
display data. The existing gateway's fixed companion routes are not equivalent
to the full desktop application. Build the authenticated desktop capability
surface from explicit operations instead of treating the local UI as safe
wholesale.

A dedicated private desktop sign-in adapter must eventually support:

| Area | Required design / acceptance gate |
| --- | --- |
| Sign-in | Dedicated approved desktop OAuth client and private HTTPS origin; verify issuer, audience, signature, expiry, exact owner subject and authorized client. Authorization code flow/PKCE; no secret in the browser; no persistent bearer tokens. A server-managed secure HttpOnly session is an alternative only with validated CSRF and session revocation. |
| Remembered session | Remember sign-in only with explicit owner choice, safe bounded session lifetime and reauthentication for sensitive operations. Clear personal data, local proof state and tokens on sign-out. No plain-text password storage. |
| Device | Separate approved desktop device and independent revocation; never replace the phone's key, accept a valid token alone or silently trust a new desktop browser. Nonexportable device key and strictly request-bound anti-replay proof if following existing Pocket protocol. |
| Read views | Start with existing scoped Today/Work/Inbox/conversation overview. Return purpose-built bounded projections, not raw state/config/secrets. Existing device and client limitations stay intact until separately reviewed. |
| Assignments | Exact operation-specific routes with authorization, confirmation and input validation. Spending/dependency/expiry checks remain in the core; no automatic paid retry. |
| Privileged actions | Explicitly exclude credentials, firewall, service settings, raw configuration/activity data, arbitrary repository operations, payment-provider and deployment control from the first desktop adapter. Add only after separate review and a demonstrated need. |
| Browser security | Strict private origin/host, TLS, CSRF or proof binding, no external redirects, no wildcard CORS, no automatic caching of private data, bounded rate/body sizes, minimal logs. |
| Verification | Wrong owner, wrong client, expired/wrong-audience/invalid signature, missing/wrong device, replay, body/path/method tampering, cross-origin/CSRF, unapproved routes, query injection and device revocation fail closed. Phone behavior remains unchanged. |
| Release | Independent exact-head CI, owner-approved device admission and real browser testing over the private network; no server config or identity-provider changes until explicitly authorized. |

User-facing acceptance: double-click an installed desktop icon, use a normal
login with optional remembered session, land on Archer's dashboard, and access
conversation, work, inbox, projects and explicitly permitted actions. Sign-out
revokes the session without stopping background work. Connection failures give
a clear actionable explanation, not a terminal. A broad unauthenticated core
proxy does not meet this requirement even if hidden behind a login splash.
