#!/usr/bin/env python3
"""Owner-only setup for the existing two-file Archer self-development pilot.

Does not start services, change state, grant deployment privileges, contact an
API, or approve an assignment. Run only after independent credential/CI review.
"""
import getpass
import hashlib
import os
from pathlib import Path
import pwd
import re
import runpy
import stat
import subprocess
import tempfile

CHECK = runpy.run_path(str(Path(__file__).with_name("geoshift-activation-readiness.py")))
REPO = "GravyBets/Archer"
GEO = "GravyBets/GeoShift"
PREFIX = "ARCHER_REPO_" + hashlib.sha256(REPO.lower().encode()).hexdigest()[:16].upper()
GEO_PREFIX = CHECK["PREFIX"]
ROOT = "Archer.MissionControl/wwwroot/js"
PATHS = (ROOT + "/inbox.js", ROOT + "/developer.js")
STEPS = ["Build", "Verify development queue, repair caps, recovery and exact-head CI",
         "Validate natural concise Archer chat and persisted conversation context"]


def validate_project(state):
    projects = CHECK["rows"](state, "projects")
    self_projects = [p for p in projects if str(p.get("repository", "")).lower() == REPO.lower()]
    if len(self_projects) != 1:
        raise ValueError("Register exactly one protected Archer project first.")
    project = self_projects[0]
    expected = {"workflowfile": "build.yml", "verificationjob": "build", "requiredsteps": STEPS,
                "sourceroots": [ROOT], "allownewsourcefiles": False, "cumulativeworkspaces": True,
                "regressiontestroots": [], "requiresandbox": False}
    if any(project.get(k) != v for k, v in expected.items()):
        raise ValueError("Existing self-project is not the protected pilot profile. Review it manually.")
    limit = project.get("dailyattemptlimit")
    if type(limit) is not int or not 1 <= limit <= 6:
        raise ValueError("Self-development must use a bounded daily attempt limit of at most six.")


def prepared_env(original, read_token, write_token, paths):
    values = CHECK["read_plain_env"](original)
    if any(values.get(k, "false") != "true" for k in ("ARCHER_PROJECT_AUTONOMY_ENABLED", "ARCHER_CODING_ENABLED")):
        raise ValueError("The existing project engine is not enabled.")
    if any(values.get(k, "").lower() != GEO.lower() for k in ("ARCHER_GITHUB_ALLOWLIST", "ARCHER_GITHUB_WRITE_REPOS")):
        raise ValueError("Expected the current GeoShift-only repository configuration.")
    if values.get("ARCHER_SELF_PROJECT_ENABLED", "false") != "false" or values.get("ARCHER_SELF_PROJECT_FILES"):
        raise ValueError("Self-development already configured; refusing to overwrite.")
    if values.get("ARCHER_GITHUB_READ_TOKEN") or values.get("ARCHER_GITHUB_WRITE_TOKEN"):
        raise ValueError("Global repository credentials must stay disabled.")
    if any(values.get(k) for k in (PREFIX + "_READ_TOKEN", PREFIX + "_WRITE_TOKEN")):
        raise ValueError("Existing Archer credentials must be reviewed manually.")
    if any(values.get(k, "false") != "false" for k in ("ARCHER_SANDBOX_ENABLED", "ARCHER_REALTIME_VOICE_ENABLED", "ARCHER_TWILIO_ENABLED")):
        raise ValueError("This pilot does not authorize other optional capabilities.")
    if not values.get("OPENAI_API_KEY") or not values.get(GEO_PREFIX + "_READ_TOKEN") or not values.get(GEO_PREFIX + "_WRITE_TOKEN"):
        raise ValueError("Existing GeoShift credentials must remain configured.")
    if (not paths or len(set(paths)) != len(paths) or any(p not in PATHS for p in paths)):
        raise ValueError("Only the two compiled pilot paths are eligible.")
    tokens = (read_token, write_token, values[GEO_PREFIX + "_READ_TOKEN"], values[GEO_PREFIX + "_WRITE_TOKEN"])
    if len(set(tokens)) != 4 or not all(re.fullmatch(r"github_pat_[A-Za-z0-9_]{20,250}", t) for t in tokens):
        raise ValueError("Use four distinct, fine-grained repository-scoped credentials.")
    replacements = {"ARCHER_GITHUB_ALLOWLIST": GEO + "," + REPO,
                    "ARCHER_GITHUB_WRITE_REPOS": GEO + "," + REPO,
                    "ARCHER_SELF_PROJECT_ENABLED": "true", "ARCHER_SELF_PROJECT_FILES": ",".join(paths),
                    PREFIX + "_READ_TOKEN": read_token, PREFIX + "_WRITE_TOKEN": write_token}
    out = original
    for key, value in replacements.items():
        pattern = re.compile(r"^" + re.escape(key) + r"=.*$", re.M)
        out = pattern.sub(lambda _: key + "=" + value, out) if pattern.search(out) else out.rstrip("\n") + "\n" + key + "=" + value + "\n"
    CHECK["read_plain_env"](out)
    return out


def private_file(path):
    meta = path.lstat()
    if not stat.S_ISREG(meta.st_mode) or meta.st_uid != 0 or meta.st_gid != 0 or stat.S_IMODE(meta.st_mode) != 0o600 or meta.st_nlink != 1:
        raise ValueError("Root-owned mode-0600 configuration required.")
    return path.read_text(encoding="utf-8")


def main():
    if os.geteuid() != 0:
        raise ValueError("Run as root.")
    os.umask(0o077)
    config = Path("/etc/archer/core.env")
    parent = config.parent.lstat()
    if not stat.S_ISDIR(parent.st_mode) or parent.st_uid != 0 or parent.st_mode & 0o022:
        raise ValueError("Protected configuration directory required.")
    for service in ("archer-core.service", "archer-private-gateway.service"):
        if subprocess.check_output(["/usr/bin/systemctl", "show", "-p", "ActiveState", "--value", service],
                                   text=True, timeout=10).strip() != "inactive":
            raise ValueError("Stop both services after reviewing paid work.")
    account = pwd.getpwnam("archer")
    data = Path("/var/lib/archer/core")
    meta = data.lstat()
    if not stat.S_ISDIR(meta.st_mode) or meta.st_uid != account.pw_uid or meta.st_gid != account.pw_gid or stat.S_IMODE(meta.st_mode) != 0o700:
        raise ValueError("Private state directory required.")
    state = CHECK["json_object_at"](data / "archer-state.json", account.pw_uid, account.pw_gid)
    usage = CHECK["json_object_at"](data / "archer-usage.json", account.pw_uid, account.pw_gid)
    if state is None or usage is None or CHECK["armed_state_issues"](state) or CHECK["usage_warnings"](usage):
        raise ValueError("Review inactive authorizations and reconciled usage before enabling the pilot.")
    if usage.get("spendsettings", {}).get("paused") is not True:
        raise ValueError("Pause paid AI in the owner dashboard before changing configuration.")
    if any(r.get("status") == "Pending" for r in CHECK["rows"](state, "companionreceipts")):
        raise ValueError("Resolve pending phone receipts first.")
    validate_project(state)
    original = private_file(config)
    read = getpass.getpass("Paste Archer-only READ token: ")
    write = getpass.getpass("Paste Archer-only WRITE token: ")
    # First pilot: inbox only, deliberately not the developer controls.
    updated = prepared_env(original, read.strip(), write.strip(), [PATHS[0]])
    if input("Confirm separate tokens, protected main, CI, and verified backup; type ENABLE_INBOX_PILOT: ") != "ENABLE_INBOX_PILOT":
        raise ValueError("Owner did not approve.")
    backup = config.with_name("core.env.before-self-pilot")
    with backup.open("x", encoding="utf-8") as f:
        f.write(original)
        f.flush()
        os.fsync(f.fileno())
    fd, temporary = tempfile.mkstemp(prefix=".self-pilot-", dir=config.parent)
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as f:
            f.write(updated)
            f.flush()
            os.fsync(f.fileno())
        os.replace(temporary, config)
    finally:
        if os.path.exists(temporary):
            os.unlink(temporary)
    print("Inbox-only self-development enabled in private configuration. Existing GeoShift settings and state preserved.")
    print("Services remain stopped. Restart core then gateway, verify readiness, and authorize a separate bounded assignment only after review.")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, TypeError, subprocess.SubprocessError, EOFError, KeyboardInterrupt):
        # Error values from configuration and subprocesses may contain secrets.
        raise SystemExit("Self-development setup stopped. No automatic restart. Review private profile/configuration and backup locally.")
