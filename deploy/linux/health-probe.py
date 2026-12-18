#!/usr/bin/env python3
"""Read-only local health probe. No credentials, paid retries, or service changes."""
import argparse
import json
import shutil
import subprocess
import urllib.request

CHECKS = (
    ("archer-core.service", 5087, "/api/health"),
    ("archer-private-gateway.service", 5094, "/health/live"),
)

class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None

def probe(core_only=False):
    checks = {}
    for service, port, path in CHECKS[:1] if core_only else CHECKS:
        try:
            result = subprocess.run(["systemctl", "is-active", "--quiet", service],
                                    timeout=5, check=False, capture_output=True)
            checks[service + ":active"] = result.returncode == 0
        except (OSError, subprocess.TimeoutExpired):
            checks[service + ":active"] = False
        try:
            opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())
            with opener.open(f"http://127.0.0.1:{port}{path}", timeout=5) as response:
                raw = response.read(4097)
                body = json.loads(raw) if len(raw) <= 4096 else None
                checks[service + ":http"] = (response.status == 200 and
                    isinstance(body, dict) and body.get("status") == "ok" and
                    (service != "archer-core.service" or body.get("application") == "Archer"))
        except (OSError, ValueError, UnicodeError):
            checks[service + ":http"] = False
    try:
        disk = shutil.disk_usage("/var/lib/archer/core")
        checks["state-disk:free"] = disk.free >= max(256 * 1024 * 1024, disk.total // 20)
    except OSError:
        checks["state-disk:free"] = False
    return checks

if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--core-only", action="store_true", help="when Pocket is intentionally not activated")
    args = parser.parse_args()
    checks = probe(args.core_only)
    print(json.dumps({"healthy": all(checks.values()), "checks": checks}, sort_keys=True))
    raise SystemExit(0 if all(checks.values()) else 1)
