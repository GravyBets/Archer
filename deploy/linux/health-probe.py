#!/usr/bin/env python3
"""Read-only local health probe. No credentials, retries of work, or service changes."""
import json
import shutil
import subprocess
import urllib.request

def probe():
    checks = {}
    for service, port, path in (
        ("archer-core", 5087, "/api/health"),
        ("archer-private-gateway", 5094, "/health/live"),
    ):
        try:
            result = subprocess.run(["systemctl", "is-active", "--quiet", service],
                                    timeout=5, check=False, capture_output=True)
            checks[service + ":active"] = result.returncode == 0
        except (OSError, subprocess.TimeoutExpired):
            checks[service + ":active"] = False
        try:
            opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())
            with opener.open(f"http://127.0.0.1:{port}{path}", timeout=5) as response:
                checks[service + ":http"] = response.status == 200
        except (OSError, ValueError):
            checks[service + ":http"] = False
    try:
        disk = shutil.disk_usage("/var/lib/archer/core")
        checks["state-disk:free"] = disk.free >= max(256 * 1024 * 1024, disk.total // 20)
    except OSError:
        checks["state-disk:free"] = False
    return checks

class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None

if __name__ == "__main__":
    checks = probe()
    print(json.dumps({"healthy": all(checks.values()), "checks": checks}, sort_keys=True))
    raise SystemExit(0 if all(checks.values()) else 1)
