#!/usr/bin/env python3
"""Read-only, stopped-core check for the first personal GeoShift activation.

Never source env files, print credentials, mutate state, contact a provider,
install software or start services. A pass is NOT proof of token access/CI,
payment settlement, backups or firewall configuration.
"""
import hashlib
import json
import os
from pathlib import Path
import pwd
import re
import stat
import subprocess

REPO = "GravyBets/GeoShift"
PREFIX = "ARCHER_REPO_" + hashlib.sha256(REPO.lower().encode()).hexdigest()[:16].upper()


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        key = key.lower()
        if key in result:
            raise ValueError("duplicate JSON key")
        result[key] = value
    return result


def json_object_at(path, uid, gid):
    if path.is_symlink():
        raise ValueError("symlink")
    if not path.exists():
        return None
    meta = path.stat()
    if (not stat.S_ISREG(meta.st_mode) or meta.st_uid != uid or meta.st_gid != gid
            or meta.st_mode & 0o077 or meta.st_size > 100 * 1024 * 1024):
        raise ValueError("private state file requirements")
    result = json.loads(path.read_text(encoding="utf-8"), object_pairs_hook=unique_object)
    if not isinstance(result, dict):
        raise ValueError("expected JSON object")
    return result


def rows(obj, key):
    result = obj.get(key, [])
    if not isinstance(result, list) or not all(isinstance(row, dict) for row in result):
        raise ValueError("invalid collection")
    return result


def armed_state_issues(state):
    if state is None:
        return []
    issues = []
    missions = rows(state, "missions")
    if any(m.get("autorunenabled") is True or m.get("autoruntasksremaining", 0) > 0
           or m.get("status") == "Running" or any(t.get("status") == "Running" for t in rows(m, "tasks")) for m in missions):
        issues.append("Saved mission automatic authorization or running task; review and disarm before activation.")
    if any(s.get("enabled") is True or s.get("runsremaining", 0) > 0 for s in rows(state, "researchschedules")):
        issues.append("Saved recurring research authorization; review and pause before activation.")
    if any(b.get("armed") is True or any(t.get("status") in ("Editing", "Publishing") for t in rows(b, "tasks"))
           for b in rows(state, "developmentbatches")):
        issues.append("Saved armed or interrupted coding batch; review and pause before activation.")
    for project in rows(state, "projects"):
        if any(o.get("planningstate") in ("Delegated", "Planning", "Reassessment queued")
               or (o.get("planningstate") == "Batch created" and o.get("continuous") is True
                   and o.get("delegateduntilutc"))
               for o in rows(project, "objectives")):
            issues.append("Saved project delegation; review and cancel before activation.")
            break
    prefs = state.get("communicationpreferences", {})
    if not isinstance(prefs, dict):
        raise ValueError("invalid preferences")
    if prefs.get("dailysmsenabled") is True or prefs.get("urgentcallsenabled") is True:
        issues.append("Saved external delivery consent; review and disable before activation.")
    return issues


def read_plain_env(text):
    result = {}
    for line in text.splitlines():
        if not line.strip() or line.lstrip().startswith("#"):
            continue
        key, sep, value = line.partition("=")
        if not sep or not re.fullmatch(r"[A-Z][A-Z0-9_]*", key) or key in result:
            raise ValueError("ambiguous env syntax")
        # Deliberately support only simple, unquoted one-line settings. Shell
        # execution is never used; reject quoting/escapes to avoid parser drift.
        if value != value.strip() or any(char.isspace() or char in "\"'\\`" for char in value):
            raise ValueError("ambiguous env value syntax")
        result[key] = value
    return result


def environment_issues(env):
    issues = []
    for key in ("OPENAI_API_KEY", PREFIX + "_READ_TOKEN", PREFIX + "_WRITE_TOKEN"):
        if not env.get(key):
            issues.append("Missing required setting: " + key)
    if env.get(PREFIX + "_READ_TOKEN") and env.get(PREFIX + "_READ_TOKEN") == env.get(PREFIX + "_WRITE_TOKEN"):
        issues.append("Use separate scoped read and write credentials.")
    for key in ("ARCHER_GITHUB_ALLOWLIST", "ARCHER_GITHUB_WRITE_REPOS"):
        if env.get(key, "").lower() != REPO.lower():
            issues.append(key + " must contain only the exact GeoShift repository for this first boot.")
    for key in ("ARCHER_PROJECT_AUTONOMY_ENABLED", "ARCHER_CODING_ENABLED"):
        if env.get(key) != "true":
            issues.append("Owner activation flag is not true: " + key)
    for key in ("ARCHER_SELF_PROJECT_ENABLED", "ARCHER_SANDBOX_ENABLED",
                "ARCHER_REALTIME_VOICE_ENABLED", "ARCHER_TWILIO_ENABLED"):
        if env.get(key, "false").lower() != "false":
            issues.append("Separate capability must stay disabled for this first core activation: " + key)
    if env.get("ARCHER_GITHUB_READ_TOKEN") or env.get("ARCHER_GITHUB_WRITE_TOKEN"):
        issues.append("Do not use global GitHub credentials; use project-scoped tokens.")
    return issues


def usage_warnings(usage):
    if usage is None:
        return ["No usage ledger found; verify this is a new installation or that no historical costs were omitted."]
    warnings = []
    if rows(usage, "reservations"):
        warnings.append("Retained in-flight estimates require invoice review; do not delete the usage ledger.")
    if rows(usage, "unobservedcharges"):
        warnings.append("Uncertain cost reserves remain in the ledger and continue to count against AI limits.")
    if any(item.get("estimatedcostusd") is None for item in rows(usage, "items")):
        warnings.append("Unpriced historical usage will block paid AI requests; reconcile before assigning work.")
    return warnings


def main():
    if os.geteuid() != 0:
        print("FAIL: Run as root on the stopped personal server.")
        return 1
    try:
        status = subprocess.run(["systemctl", "show", "-p", "ActiveState", "--value", "archer-core.service"],
                                capture_output=True, text=True, timeout=10, check=True).stdout.strip()
        if status != "inactive":
            print("FAIL: Stop the core and confirm inactive before reviewing saved state.")
            return 1
        env_path = Path("/etc/archer/core.env")
        data = Path("/var/lib/archer/core")
        arch = pwd.getpwnam("archer")
        for path, uid, gid, mode in ((env_path, 0, 0, 0o600), (data, arch.pw_uid, arch.pw_gid, 0o700)):
            meta = path.lstat()
            if stat.S_ISLNK(meta.st_mode) or meta.st_uid != uid or meta.st_gid != gid or stat.S_IMODE(meta.st_mode) != mode:
                raise ValueError("private path requirements")
        if not env_path.is_file() or not data.is_dir():
            raise ValueError("unexpected path type")
        env = read_plain_env(env_path.read_text(encoding="utf-8"))
        state = json_object_at(data / "archer-state.json", arch.pw_uid, arch.pw_gid)
        usage = json_object_at(data / "archer-usage.json", arch.pw_uid, arch.pw_gid)
        issues = environment_issues(env) + armed_state_issues(state)
        for note in usage_warnings(usage):
            print("REVIEW: " + note)
        for issue in issues:
            print("FAIL: " + issue)
        if issues:
            return 1
        print("PASS: Stopped core, private files, first-boot GeoShift settings and inactive saved authorizations checked.")
        print("No credentials or state content printed. Verify backup restore, firewall, actual provider budgets, scoped source access and CI separately.")
        return 0
    except (OSError, ValueError, TypeError, KeyError, subprocess.SubprocessError):
        print("FAIL: Private files, state format or stopped service could not be verified. Nothing was changed.")
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
