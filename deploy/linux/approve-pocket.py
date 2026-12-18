#!/usr/bin/env python3
"""Approve one Pocket browser key while both services are stopped.

Never edits Archer state, starts services, enables paid work, prints secrets or
changes firewall settings. A failed second write leaves Pocket enrollment-only.
"""
import getpass
import os
from pathlib import Path
import re
import stat
import subprocess
import tempfile

CORE = Path("/etc/archer/core.env")
GATEWAY = Path("/etc/archer/gateway.env")

def private_text(path):
    st = path.lstat()
    if not stat.S_ISREG(st.st_mode) or st.st_uid != 0 or stat.S_IMODE(st.st_mode) != 0o600 or st.st_nlink != 1:
        raise ValueError("A root-owned, mode 0600 regular configuration is required.")
    return path.read_text()

def plain_env(text):
    values = {}
    for line in text.splitlines():
        if not line.strip() or line.lstrip().startswith("#"):
            continue
        match = re.fullmatch(r"([A-Z][A-Z0-9_]*)=([^\s'\x22\\]*)", line)
        if not match or match[1] in values:
            raise ValueError("Ambiguous configuration; review locally without printing credentials.")
        values[match[1]] = match[2]
    return values

def replace_line(text, name, value):
    pattern = re.compile(r"^" + re.escape(name) + r"=.*$", re.M)
    if pattern.search(text):
        return pattern.sub(lambda _: name + "=" + value, text)
    return text.rstrip("\n") + "\n" + name + "=" + value + "\n"

def prepare(core, gateway, fingerprint):
    c, g = plain_env(core), plain_env(gateway)
    if not re.fullmatch(r"[0-9A-Fa-f]{64}", fingerprint):
        raise ValueError("Expected the full 64-character browser fingerprint.")
    required = {"ARCHER_PRIVATE_GATEWAY_ENABLED":"true", "ARCHER_PRIVATE_CLIENT_MODE":"pocket",
                "ARCHER_PRIVATE_POCKET_ENROLLMENT_ONLY":"true", "ARCHER_COMPANION_DEVICE_SHA256":""}
    if any(g.get(k) != v for k,v in required.items()) or g.get("ARCHER_PRIVATE_NATIVE_CLIENT_ID",""):
        raise ValueError("Only first enrollment may be approved by this helper.")
    for name, pattern in [
        ("ARCHER_PRIVATE_HOST",r"[a-z0-9][a-z0-9.-]+\.ts\.net"),
        ("ARCHER_PRIVATE_AUTH0_DOMAIN",r"dev-1l3ic41kxj7zpeb8\.us\.auth0\.com"),
        ("ARCHER_PRIVATE_POCKET_CLIENT_ID",r"[A-Za-z0-9_-]{12,128}"),
        ("ARCHER_PRIVATE_OWNER_SUBJECT",r"auth0\|[A-Za-z0-9_-]{1,120}"),
        ("ARCHER_COMPANION_BRIDGE_KEY",r"[0-9a-fA-F]{64}"),
    ]:
        value = g.get(name, "")
        if not re.fullmatch(pattern, value) or value.startswith("REPLACE_"):
            raise ValueError("Invalid gateway field: " + name)
    key = g["ARCHER_COMPANION_BRIDGE_KEY"]
    if c.get("ARCHER_COMPANION_BRIDGE_KEY","") not in ("", key):
        raise ValueError("Existing unrelated core bridge key; refusing to overwrite.")
    return (replace_line(core, "ARCHER_COMPANION_BRIDGE_KEY", key),
            replace_line(replace_line(gateway, "ARCHER_COMPANION_DEVICE_SHA256", fingerprint.upper()),
                         "ARCHER_PRIVATE_POCKET_ENROLLMENT_ONLY", "false"))

def write_private(path, text):
    fd, temporary = tempfile.mkstemp(prefix=".pocket-", dir=path.parent)
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as f:
            f.write(text); f.flush(); os.fsync(f.fileno())
        os.replace(temporary, path)
    finally:
        if os.path.exists(temporary): os.unlink(temporary)

def main():
    os.umask(0o077)
    parent = CORE.parent.lstat()
    if os.geteuid() != 0 or not stat.S_ISDIR(parent.st_mode) or parent.st_uid != 0 or stat.S_IMODE(parent.st_mode) & 0o022:
        raise ValueError("Run as root in the existing protected configuration directory.")
    for unit in ("archer-core.service","archer-private-gateway.service"):
        result = subprocess.run(["systemctl","show","-p","ActiveState","--value",unit], text=True, capture_output=True, check=True)
        if result.stdout.strip() != "inactive":
            raise ValueError("Stop both services after verifying no active or paid work before approval.")
    original_core, original_gateway = private_text(CORE), private_text(GATEWAY)
    fingerprint = getpass.getpass("Paste the full public fingerprint shown on your own Home Screen Archer app: ").strip()
    new_core, new_gateway = prepare(original_core, original_gateway, fingerprint)
    if input("Type APPROVE_PHONE to pin this one browser and update the private bridge: ") != "APPROVE_PHONE":
        raise ValueError("Approval cancelled; no files changed.")
    for path, content in ((CORE,original_core),(GATEWAY,original_gateway)):
        backup = path.with_name(path.name+".before-pocket")
        with backup.open("x", encoding="utf-8") as f:
            f.write(content); f.flush(); os.fsync(f.fileno())
    write_private(CORE,new_core)
    write_private(GATEWAY,new_gateway)
    print("Approved one browser fingerprint. Services remain stopped; core state and all other settings preserved.")
    print("Verify private network/firewall/backup and full preflight, then start core before gateway. On-device testing is still required.")

if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, subprocess.SubprocessError):
        # Never emit raw exceptions containing configuration or provider data.
        raise SystemExit("Pocket approval stopped. No automatic service restart. Review configuration/backup locally.")
