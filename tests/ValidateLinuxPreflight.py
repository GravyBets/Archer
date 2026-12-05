#!/usr/bin/env python3
"""Static contract: the staging preflight must be read-only and fail closed."""
from pathlib import Path
import subprocess

root = Path(__file__).resolve().parents[1]
script = root / "deploy/linux/preflight.sh"
source = script.read_text()
core = (root / "deploy/linux/archer-core.service").read_text()
gateway = (root / "deploy/linux/archer-private-gateway.service").read_text()
for text in (
    "set -euo pipefail", "case \"$local_address\" in", "127.0.0.1:5087",
    "127.0.0.1:5094", "ARCHER_PRIVATE_GATEWAY_ENABLED=true",
    "ARCHER_COMPANION_BRIDGE_KEY", "stat -c '%a'", "tailscale status",
    "restic", "--live", "--prepared", "test restore", "Funnel"
):
    assert text in source, text
for forbidden in (
    "source /etc/archer", "eval ", "ufw allow", "iptables -A", "systemctl start",
    "systemctl enable", "curl -X POST", "echo $core_key", "echo $gateway_key",
    "tailscale funnel"
):
    assert forbidden not in source, forbidden
assert "EnvironmentFile=/etc/archer/core.env" in core
assert "EnvironmentFile=/etc/archer/gateway.env" in gateway
assert "ReadWritePaths=/var/lib/archer/core" in core
assert "User=archer" in core and "User=archergateway" in gateway
subprocess.run(["bash", "-n", str(script)], check=True)
# Exercise the actual shell function, not a reimplementation, using synthetic
# listener rows. No root, host configuration, network, or service changes.
start = source.index("check_listener_addresses() {")
end = source.index("\nif command -v ss", start)
classifier = source[start:end]
def inspect(mode, rows):
    harness = 'set -euo pipefail\nfailures=0\npass(){ :; }\nfail(){ failures=$((failures+1)); }\nmode="$1"\n' + classifier + '\ncheck_listener_addresses\nexit "$failures"\n'
    return subprocess.run(["bash", "-c", harness, "test", mode],
                          input="\n".join(rows) + "\n", text=True).returncode
assert inspect("--live", ["127.0.0.1:5087", "[::1]:5094"]) == 0
assert inspect("--live", ["127.0.0.1:5087"]) == 1
assert inspect("--live", []) == 2
assert inspect("--live", ["127.0.0.1:5087", "127.0.0.1:5094", "0.0.0.0:5087"]) == 1
assert inspect("--prepared", []) == 0
assert inspect("--prepared", ["*:5094"]) == 1
assert "Cannot inspect Archer network listeners" in source
assert '[[ -L "$path" || ! -f "$path" ]]' in source
print("PASS: Linux preflight syntax, fail-closed listener fixtures and private service checks")
