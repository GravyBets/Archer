#!/usr/bin/env python3
"""Owner-only GitHub App enrollment; isolated branch acceptance, no production merge or paid work."""
import argparse
import base64
from datetime import datetime, timedelta, timezone
import hashlib
import json
import os
from pathlib import Path
import pwd
import re
import secrets
import runpy
import stat
import subprocess
import tempfile
import time
import urllib.error
import urllib.request

CHECK = runpy.run_path(str(Path(__file__).with_name("geoshift-activation-readiness.py")))
REPO = "GravyBets/Archer"
REPO_ID = 1459480776
GEO = "GravyBets/GeoShift"
PREFIX = "ARCHER_REPO_" + hashlib.sha256(REPO.lower().encode()).hexdigest()[:16].upper()
GEO_PREFIX = CHECK["PREFIX"]
ROOT = "Archer.MissionControl/wwwroot/js"
PATHS = (ROOT + "/inbox.js",)
STEPS = ["Build", "Verify development queue, repair caps, recovery and exact-head CI",
         "Validate natural concise Archer chat and persisted conversation context"]
CONFIG = Path("/etc/archer/core.env")
ACCEPTANCE_BASE = "archer-app-acceptance-base"
KEY_ROOT = Path("/etc/archer-app")
KEY = KEY_ROOT / "self-github-app.pem"
SERVICES = ("archer-core.service", "archer-private-gateway.service")


def require(ok, message):
    if not ok:
        raise ValueError(message)


def validate_project(state):
    ps = [p for p in CHECK["rows"](state, "projects")
          if str(p.get("repository", "")).lower() == REPO.lower()]
    require(len(ps) == 1, "Register exactly one protected Archer project.")
    p = ps[0]
    expected = {"workflowfile": "build.yml", "verificationjob": "build", "requiredsteps": STEPS,
                "sourceroots": [ROOT], "allownewsourcefiles": False, "cumulativeworkspaces": True,
                "regressiontestroots": [], "requiresandbox": False}
    require(all(p.get(k) == v for k, v in expected.items()), "Protected Archer profile differs.")
    limit = p.get("dailyattemptlimit")
    require(type(limit) is int and 1 <= limit <= 6, "Archer coding attempt limit must be at most six.")


def positive_id(value):
    return type(value) is int and 0 < value < 2**63


def prepared_env(original, app_id, installation_id, ruleset_id):
    require(all(positive_id(v) for v in (app_id, installation_id, ruleset_id)), "Invalid numeric identity.")
    values = CHECK["read_plain_env"](original)
    require(all(values.get(k) == "true" for k in ("ARCHER_PROJECT_AUTONOMY_ENABLED", "ARCHER_CODING_ENABLED")),
            "Existing project engine not enabled.")
    require(all(values.get(k, "").lower() == GEO.lower() for k in ("ARCHER_GITHUB_ALLOWLIST", "ARCHER_GITHUB_WRITE_REPOS")),
            "Expected existing GeoShift-only configuration.")
    require(values.get("ARCHER_SELF_PROJECT_ENABLED", "false") == "false" and not values.get("ARCHER_SELF_PROJECT_FILES"),
            "Self-development already configured; do not overwrite.")
    require(not any(values.get(k) for k in ("ARCHER_GITHUB_READ_TOKEN", "ARCHER_GITHUB_WRITE_TOKEN",
                                          PREFIX+"_READ_TOKEN", PREFIX+"_WRITE_TOKEN",
                                          "ARCHER_SELF_GITHUB_APP_ID", "ARCHER_SELF_GITHUB_INSTALLATION_ID",
                                          "ARCHER_SELF_GITHUB_APP_APPROVED", "ARCHER_SELF_GITHUB_RULESET_ID")),
            "Remove old owner-token/app configuration through a separate review.")
    require(all(values.get(k, "false") == "false" for k in
                ("ARCHER_SANDBOX_ENABLED", "ARCHER_REALTIME_VOICE_ENABLED", "ARCHER_TWILIO_ENABLED")),
            "Optional capabilities must remain disabled.")
    require(all(values.get(k) for k in ("OPENAI_API_KEY", GEO_PREFIX+"_READ_TOKEN", GEO_PREFIX+"_WRITE_TOKEN")),
            "Existing private GeoShift credentials must be preserved.")
    replacements = {"ARCHER_GITHUB_ALLOWLIST": GEO+","+REPO, "ARCHER_GITHUB_WRITE_REPOS": GEO+","+REPO,
                    "ARCHER_SELF_PROJECT_ENABLED": "true", "ARCHER_SELF_PROJECT_FILES": PATHS[0],
                    "ARCHER_SELF_GITHUB_APP_ID": str(app_id), "ARCHER_SELF_GITHUB_INSTALLATION_ID": str(installation_id),
                    "ARCHER_SELF_GITHUB_RULESET_ID": str(ruleset_id), "ARCHER_SELF_GITHUB_APP_APPROVED": "true"}
    out = original
    for k, v in replacements.items():
        pat = re.compile(r"^"+k+r"=.*$", re.M)
        out = pat.sub(lambda _: k+"="+v, out) if pat.search(out) else out.rstrip("\n")+"\n"+k+"="+v+"\n"
    CHECK["read_plain_env"](out)
    return out


def exact_perms(write):
    return {"actions": "read", "metadata": "read", "contents": "write" if write else "read",
            "pull_requests": "write" if write else "read"}


def exact_repo(row):
    return isinstance(row, dict) and row.get("id") == REPO_ID and str(row.get("full_name", "")).lower() == REPO.lower()


def validate_installation(data, app_id, installation_id):
    require(data.get("id") == installation_id and data.get("app_id") == app_id and
            str(data.get("account", {}).get("login", "")).lower() == "gravybets" and
            data.get("repository_selection") == "selected" and data.get("suspended_at") is None and
            data.get("permissions") == exact_perms(True), "App installation identity or permissions differ.")


def validate_grant(data, write, now, scoped=True):
    repos = data.get("repositories")
    require((not scoped or (isinstance(repos, list) and len(repos) == 1 and exact_repo(repos[0]))) and
            data.get("permissions") == exact_perms(write), "Installation token scope not confirmed.")
    exp = datetime.fromisoformat(data["expires_at"].replace("Z", "+00:00"))
    require(now + timedelta(minutes=5) < exp < now + timedelta(minutes=65), "Installation expiry invalid.")
    token = data.get("token")
    require(isinstance(token, str) and re.fullmatch(r"[A-Za-z0-9_.-]{20,4096}", token), "Invalid installation token.")
    return token


def validate_rules(data, ruleset_id):
    require(isinstance(data, list) and any(isinstance(r, dict) and r.get("type") == "update" and
            r.get("ruleset_id") == ruleset_id and str(r.get("ruleset_source", "")).lower() == REPO.lower()
            for r in data), "Owner-only update ruleset is not active on main.")


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def api(method, path, token, body=None):
    req = urllib.request.Request("https://api.github.com"+path,
        data=json.dumps(body).encode() if body is not None else None, method=method,
        headers={"Authorization": "Bearer "+token, "Accept": "application/vnd.github+json",
                 "Content-Type": "application/json", "User-Agent": "Archer-owner-app-preflight"})
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())
    with opener.open(req, timeout=20) as r:
        payload = r.read(512*1024+1)
        require(len(payload) <= 512*1024, "GitHub response too large.")
        return json.loads(payload) if payload else None


def b64(data):
    return base64.urlsafe_b64encode(data).rstrip(b"=")


def jwt(key_path, app_id):
    now = int(datetime.now(timezone.utc).timestamp())
    msg = b64(b'{"alg":"RS256","typ":"JWT"}')+b"."+b64(json.dumps(
        {"iss": str(app_id), "iat": now-60, "exp": now+300}, separators=(",", ":")).encode())
    signature = subprocess.run(["/usr/bin/openssl", "dgst", "-sha256", "-sign", str(key_path)],
        input=msg, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, check=True, timeout=15).stdout
    return (msg+b"."+b64(signature)).decode("ascii")


def commit_sha(value):
    require(isinstance(value, str) and re.fullmatch(r"[0-9a-f]{40}", value), "Invalid acceptance commit.")
    return value


def rule_denied(action, allow_generic_merge=False):
    try:
        action()
    except urllib.error.HTTPError as e:
        raw = e.read(65537)
        try:
            message = json.loads(raw).get("message", "").lower()
        except (ValueError, AttributeError):
            message = ""
        indicators = ("repository rule", "protected ref", "protected branch", "gh013", "cannot update")
        require(e.code in (403, 405, 422) and (any(m in message for m in indicators) or
                (allow_generic_merge and e.code == 405 and "not mergeable" in message)),
                "GitHub did not confirm the expected policy denial.")
        return
    raise ValueError("STOP: GitHub allowed the isolated test branch update. Do not enroll.")


def isolated_acceptance(request, token, ruleset_id, sleep=time.sleep):
    # Every write is confined to the specially created disposable base and
    # its unique test branch. Never attempt to update main, even as a test.
    endpoint = "/repos/"+REPO
    base_ref = endpoint+"/git/ref/heads/"+ACCEPTANCE_BASE
    rules = request("GET", endpoint+"/rules/branches/"+ACCEPTANCE_BASE, token)
    validate_rules(rules, ruleset_id)
    require(all(r.get("type") == "update" and r.get("ruleset_id") == ruleset_id for r in rules),
            "Acceptance branch must have only the isolated update rule.")
    baseline = commit_sha(request("GET", base_ref, token)["object"]["sha"])
    branch = "archer-app-acceptance-probe-"+secrets.token_hex(8)
    new_ref = endpoint+"/git/refs/heads/"+branch
    pr_number = None
    created = False
    success = False
    try:
        new = request("POST", endpoint+"/git/refs", token, {"ref":"refs/heads/"+branch,"sha":baseline})
        created = True
        require(new.get("ref") == "refs/heads/"+branch and new["object"]["sha"] == baseline,
                "Unexpected acceptance source ref.")
        path = endpoint+"/contents/"+PATHS[0]
        source = request("GET", path+"?ref="+branch, token)
        require(source.get("encoding") == "base64" and source.get("size", 0) <= 128*1024,
                "Unexpected acceptance source file.")
        content = base64.b64decode(source["content"])
        require(0 < len(content) <= 128*1024, "Unexpected acceptance file size.")
        changed = request("PUT", path, token, {"branch":branch, "sha":commit_sha(source["sha"]),
            "message":"Isolated GitHub App acceptance probe (no functional change)",
            "content":base64.b64encode(content+b"\n// Isolated GitHub App acceptance probe.\n").decode("ascii")})
        head = commit_sha(changed["commit"]["sha"])
        require(head != baseline, "Acceptance commit was not created.")
        require(request("GET", base_ref, token)["object"]["sha"] == baseline, "Acceptance base moved.")
        rule_denied(lambda: request("PATCH", endpoint+"/git/refs/heads/"+ACCEPTANCE_BASE,
                                    token, {"sha":head,"force":False}))
        require(request("GET", base_ref, token)["object"]["sha"] == baseline, "Acceptance base moved.")
        print("PASS: App created a branch and commit; isolated protected direct update denied.")
        draft = request("POST", endpoint+"/pulls", token, {"title":"Isolated Archer App acceptance test — do not merge",
            "body":"Synthetic comment only. Disposable acceptance base, never main. The probe closes this PR.",
            "head":branch,"base":ACCEPTANCE_BASE,"draft":True})
        pr_number = draft.get("number")
        require(positive_id(pr_number) and draft.get("draft") is True and
                draft.get("user", {}).get("type") == "Bot" and
                draft["head"]["ref"] == branch and draft["head"]["sha"] == head and
                draft["base"]["ref"] == ACCEPTANCE_BASE and exact_repo(draft["base"]["repo"]),
                "Draft identity or isolated target not confirmed.")
        print("PASS: Dedicated bot opened an isolated draft PR.")
        # A draft alone blocks merging. Make only this isolated test PR ready,
        # so its draft status cannot be mistaken for a branch-policy denial.
        ready = request("POST", "/graphql", token, {
            "query":"mutation($id: ID!) { markPullRequestReadyForReview(input: {pullRequestId:$id}) { pullRequest { id isDraft } } }",
            "variables":{"id":draft["node_id"]}})
        require(not ready.get("errors") and
                ready["data"]["markPullRequestReadyForReview"]["pullRequest"] ==
                {"id":draft["node_id"],"isDraft":False}, "Could not make isolated probe ready.")
        pr_url = endpoint+"/pulls/"+str(pr_number)
        for _ in range(10):
            pr = request("GET", pr_url, token)
            require(pr.get("draft") is False and pr.get("state") == "open" and
                    pr["head"]["ref"] == branch and pr["head"]["sha"] == head and
                    pr["base"]["ref"] == ACCEPTANCE_BASE and pr["base"]["sha"] == baseline and
                    exact_repo(pr["base"]["repo"]), "Isolated PR target changed.")
            if pr.get("mergeable") is not None:
                break
            sleep(2)
        require(pr.get("mergeable") is True, "Probe has conflicts or unknown mergeability.")
        require(request("GET", base_ref, token)["object"]["sha"] == baseline, "Acceptance base moved.")
        validate_rules(request("GET", endpoint+"/rules/branches/"+ACCEPTANCE_BASE, token), ruleset_id)
        repo = request("GET", endpoint, token)
        require(exact_repo(repo), "Repository identity differs.")
        methods = [m for m in ("merge","squash","rebase") if repo.get("allow_"+("merge_commit" if m=="merge" else m+"_merge")) is True]
        require(methods, "No supported merge method.")
        rule_denied(lambda: request("PUT", pr_url+"/merge", token, {"sha":head, "merge_method":methods[0]}),
                    allow_generic_merge=True)
        require(request("GET", base_ref, token)["object"]["sha"] == baseline and
                request("GET", pr_url, token).get("merged") is False, "Isolated merge outcome uncertain.")
        print("PASS: Non-draft probe merge denied; acceptance base unchanged.")
        success = True
    finally:
        # Only the exact probe PR and source branch created here are cleaned up.
        # Preserve the protected base so the owner can inspect unexpected updates.
        if positive_id(pr_number):
            request("PATCH", endpoint+"/pulls/"+str(pr_number), token, {"state":"closed"})
        if created:
            request("DELETE", new_ref, token)
    require(success, "Isolated acceptance did not pass.")


def verify_online(key_path, app_id, install_id, ruleset_id, request=api, signer=jwt, accept=False):
    bearer = signer(key_path, app_id)
    app = request("GET", "/app", bearer)
    require(app.get("id") == app_id and str(app.get("owner", {}).get("login", "")).lower() == "gravybets" and
            app.get("permissions") == exact_perms(True), "Unexpected dedicated App identity or permissions.")
    installs = request("GET", "/app/installations?per_page=100", bearer)
    require(isinstance(installs, list) and len(installs) == 1, "App must have exactly one installation.")
    validate_installation(installs[0], app_id, install_id)
    validate_installation(request("GET", "/repos/"+REPO+"/installation", bearer), app_id, install_id)
    tokens = []
    try:
        inventory = request("POST", "/app/installations/"+str(install_id)+"/access_tokens", bearer,
                            {"permissions": exact_perms(False)})
        inventory_token = inventory.get("token")
        if isinstance(inventory_token, str) and re.fullmatch(r"[A-Za-z0-9_.-]{20,4096}", inventory_token):
            tokens.append(inventory_token)
        validate_grant(inventory, False, datetime.now(timezone.utc), scoped=False)
        repos = request("GET", "/installation/repositories?per_page=100", inventory_token)
        require(repos.get("total_count") == 1 and len(repos.get("repositories", [])) == 1 and
                exact_repo(repos["repositories"][0]), "App installation must contain only Archer.")
        for write in (False, True):
            data = request("POST", "/app/installations/"+str(install_id)+"/access_tokens", bearer,
                           {"repository_ids": [REPO_ID], "permissions": exact_perms(write)})
            token = data.get("token")
            if isinstance(token, str) and re.fullmatch(r"[A-Za-z0-9_.-]{20,4096}", token):
                tokens.append(token)
            validate_grant(data, write, datetime.now(timezone.utc))
            repos = request("GET", "/installation/repositories?per_page=100", token)
            require(repos.get("total_count") == 1 and len(repos.get("repositories", [])) == 1 and
                    exact_repo(repos["repositories"][0]), "Scoped token cannot see exactly Archer.")
            if not write:
                validate_rules(request("GET", "/repos/"+REPO+"/rules/branches/main", token), ruleset_id)
            elif accept:
                isolated_acceptance(request, token, ruleset_id)
    finally:
        for token in tokens:
            # Revoke only the ephemeral credential created by this preflight.
            try:
                request("DELETE", "/installation/token", token)
            except (OSError, ValueError, urllib.error.URLError):
                pass


def private_file(path, expected_uid, expected_gid, expected_mode):
    meta = path.lstat()
    require(stat.S_ISREG(meta.st_mode) and meta.st_uid == expected_uid and meta.st_gid == expected_gid and
            stat.S_IMODE(meta.st_mode) == expected_mode and meta.st_nlink == 1,
            "Protected file metadata differs.")


def read_staged_key(path):
    fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW)
    try:
        s = os.fstat(fd)
        uid = int(os.environ.get("SUDO_UID", "0"))
        require(stat.S_ISREG(s.st_mode) and s.st_uid in (0, uid) and s.st_nlink == 1 and
                stat.S_IMODE(s.st_mode) == 0o600 and 100 <= s.st_size <= 32768, "Private staged PEM required.")
        key = os.read(fd, 32769)
        require(100 <= len(key) <= 32768 and key.startswith((b"-----BEGIN RSA PRIVATE KEY-----", b"-----BEGIN PRIVATE KEY-----")),
                "Expected a GitHub private PEM key.")
        return key
    finally:
        os.close(fd)


def idle_configuration(commit):
    for name in ("core", "gateway"):
        require((Path("/opt/archer")/name/"SOURCE_COMMIT").read_text().strip() == commit,
                "Installed release identity differs.")
    for service in SERVICES:
        active = subprocess.check_output(["/usr/bin/systemctl", "show", "-p", "ActiveState", "--value", service],
                                         text=True, timeout=10).strip()
        require(active == "inactive", "Both services must be stopped.")
    parent = CONFIG.parent.lstat()
    require(stat.S_ISDIR(parent.st_mode) and parent.st_uid == 0 and parent.st_gid == 0 and
            stat.S_IMODE(parent.st_mode) == 0o700, "Root-only configuration directory required.")
    private_file(CONFIG, 0, 0, 0o600)
    account = pwd.getpwnam("archer")
    base = Path("/var/lib/archer/core")
    meta = base.lstat()
    require(stat.S_ISDIR(meta.st_mode) and meta.st_uid == account.pw_uid and meta.st_gid == account.pw_gid and
            stat.S_IMODE(meta.st_mode) == 0o700, "Private core state directory required.")
    state = CHECK["json_object_at"](base/"archer-state.json", account.pw_uid, account.pw_gid)
    usage = CHECK["json_object_at"](base/"archer-usage.json", account.pw_uid, account.pw_gid)
    require(state is not None and usage is not None and not CHECK["armed_state_issues"](state) and
            not CHECK["usage_warnings"](usage) and usage.get("spendsettings", {}).get("paused") is True and
            not any(r.get("status") == "Pending" for r in CHECK["rows"](state, "companionreceipts")),
            "Pause AI, reconcile receipts and ensure all authorizations are inactive.")
    validate_project(state)
    return account, CONFIG.read_text(encoding="utf-8")


def install(account, original, updated, key):
    backup = CONFIG.with_name("core.env.before-self-app")
    require(not backup.exists() and not KEY_ROOT.exists() and not KEY_ROOT.is_symlink(),
            "Existing app setup or backup found; do not overwrite.")
    fd = None
    temporary = None
    installed = False
    created_root = False
    created_key = False
    with backup.open("x", encoding="utf-8") as out:
        out.write(original)
        out.flush()
        os.fsync(out.fileno())
    try:
        KEY_ROOT.mkdir(mode=0o750)
        created_root = True
        os.chown(KEY_ROOT, 0, account.pw_gid)
        os.chmod(KEY_ROOT, 0o750)
        with KEY.open("xb") as out:
            created_key = True
            out.write(key)
            out.flush()
            os.fsync(out.fileno())
        os.chown(KEY, 0, account.pw_gid)
        os.chmod(KEY, 0o640)
        fd, temporary = tempfile.mkstemp(prefix=".self-app-", dir=CONFIG.parent)
        with os.fdopen(fd, "w", encoding="utf-8") as out:
            fd = None
            out.write(updated)
            out.flush()
            os.fsync(out.fileno())
        os.replace(temporary, CONFIG)
        installed = True
    finally:
        if fd is not None:
            os.close(fd)
        if temporary is not None and os.path.exists(temporary):
            os.unlink(temporary)
        if not installed:
            # Original config has not been replaced; remove only files we created.
            if created_key:
                KEY.unlink()
            if created_root:
                KEY_ROOT.rmdir()
    print("Protected inbox-only App identity configured. Root-only original config retained.")
    print("Paid AI remains paused. Do not start a new assignment until normal services are healthy.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--app-id", type=int, required=True)
    parser.add_argument("--installation-id", type=int, required=True)
    parser.add_argument("--ruleset-id", type=int, required=True)
    parser.add_argument("--key-file", type=Path, required=True)
    parser.add_argument("--verify-only", action="store_true")
    parser.add_argument("--installed-commit")
    a = parser.parse_args()
    require(os.geteuid() == 0, "Run on the owner server as root.")
    require(all(positive_id(v) for v in (a.app_id, a.installation_id, a.ruleset_id)), "Invalid identity.")
    os.umask(0o077)
    key = read_staged_key(a.key_file)
    if not a.verify_only:
        require(a.installed_commit and re.fullmatch(r"[0-9a-f]{40}", a.installed_commit),
                "Exact reviewed installed release commit required.")
        account, original = idle_configuration(a.installed_commit)
        updated = prepared_env(original, a.app_id, a.installation_id, a.ruleset_id)
        require(input("Confirm owner-only rule bypass, verified backup, and isolated branch test; type ENABLE_INBOX_APP: ") == "ENABLE_INBOX_APP",
                "Owner did not approve.")
    with tempfile.TemporaryDirectory(prefix="archer-app-preflight-") as tmp:
        pem = Path(tmp)/"key.pem"
        pem.write_bytes(key)
        subprocess.run(["/usr/bin/openssl", "pkey", "-in", str(pem), "-check", "-noout"],
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=True, timeout=15)
        verify_online(pem, a.app_id, a.installation_id, a.ruleset_id, accept=not a.verify_only)
    print("Verified app identity, scoped read/write grants and active main update rule.")
    if a.verify_only:
        print("Verification only; no configuration or services changed.")
        return
    install(account, original, updated, key)


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, TypeError, AttributeError, subprocess.SubprocessError, EOFError, KeyboardInterrupt):
        # Never log provider replies, signing material, config, or shell output.
        raise SystemExit("App enrollment stopped. No automatic restart. Check identity, rules, private files and idle state.")
