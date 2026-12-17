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


# The first-install path intentionally does not start the service or load secrets.
stage = root / "deploy/linux/stage-core.sh"
cold = root / "deploy/linux/core-readiness.sh"
for path in (stage, cold):
    subprocess.run(["bash", "-n", str(path)], check=True)
    text = path.read_text()
    assert "set -euo pipefail" in text
    assert "Microsoft.NETCore.App Microsoft.AspNetCore.App" in text
    assert "10.0.16" in text
    for forbidden in ("systemctl start", "systemctl enable", "ufw allow", "tailscale funnel", "curl -X POST", "eval "):
        assert forbidden not in text, forbidden
stage_text = stage.read_text()
assert "SOURCE_COMMIT" in stage_text and "Release commit mismatch" in stage_text
assert "refusing to overwrite" in stage_text and "useradd --system" in stage_text
assert "-m 0700 /var/lib/archer/core" in stage_text and "-m 0600" in stage_text
assert "Service has NOT been started or enabled" in stage_text
cold_text = cold.read_text()
assert 'cmp -s "$envfile" "$template"' in cold_text
assert "127.0.0.1:5087" in cold_text and "*:5087|*:5094)" in cold_text
assert "DropInPaths" in cold_text and "AI must remain unconfigured" in cold_text
assert "systemctl daemon-reload" not in cold_text and "useradd --system" not in cold_text
print("PASS: first-install and cold readiness scripts syntax and static contracts")

# Test the actual read-only activation helpers against synthetic files, never
# a live root service or private state. No keys, subprocess side effects or network.
import os
import runpy
import tempfile
activation = root / "deploy/linux/geoshift-activation-readiness.py"
helpers = runpy.run_path(str(activation))
parse = helpers["read_plain_env"]
check_env = helpers["environment_issues"]
check_state = helpers["armed_state_issues"]
prefix = helpers["PREFIX"]
example = parse((root / "deploy/linux/core-geoshift.env.example").read_text())
assert prefix == "ARCHER_REPO_A3E179E46791E16E"
assert prefix + "_READ_TOKEN" in example and prefix + "_WRITE_TOKEN" in example
assert example["ARCHER_PROJECT_AUTONOMY_ENABLED"] == "false"
assert check_env(example), "blank template should not pass activation"
ready = dict(example, OPENAI_API_KEY="synthetic-ai", ARCHER_PROJECT_AUTONOMY_ENABLED="true", ARCHER_CODING_ENABLED="true")
ready[prefix + "_READ_TOKEN"] = "synthetic-read"
ready[prefix + "_WRITE_TOKEN"] = "synthetic-write"
assert not check_env(ready)
assert check_env(dict(ready, ARCHER_GITHUB_WRITE_REPOS="GravyBets/GeoShift,GravyBets/Archer"))
assert check_env(dict(ready, ARCHER_GITHUB_WRITE_TOKEN="synthetic-global"))
assert check_env(dict(ready, ARCHER_SELF_PROJECT_ENABLED="true"))
for text in ("KEY=1\nKEY=2", "KEY=\"quoted\"", "KEY=one two"):
    try:
        parse(text)
        raise AssertionError("Ambiguous environment accepted")
    except ValueError:
        pass
assert not check_state({})
for fixture in (
    {"missions":[{"autorunenabled": True}]},
    {"researchschedules":[{"enabled": True}]},
    {"developmentbatches":[{"armed": True}]},
    {"projects":[{"objectives":[{"planningstate":"Delegated"}]}]},
    {"communicationpreferences":{"dailysmsenabled":True}},
):
    assert check_state(fixture), "Saved active permission must not pass stopped-core activation"
assert not check_state({"missions":[{"status":"Completed","autorunenabled":False}],
                        "developmentbatches":[{"armed":False,"tasks":[{"status":"Verified"}]}]})
with tempfile.TemporaryDirectory() as temp:
    item = Path(temp) / "fixture.json"
    item.write_text('{"Missions":[{"AutoRunEnabled":true}]}')
    item.chmod(0o600)
    parsed = helpers["json_object_at"](item, os.getuid(), os.getgid())
    assert check_state(parsed), "Case-insensitive state parsing must detect active work"
    item.chmod(0o644)
    try:
        helpers["json_object_at"](item, os.getuid(), os.getgid())
        raise AssertionError("Insecure state file accepted")
    except ValueError:
        pass
workflow = (root/".github/workflows/archer-linux-staging.yml").read_text()
for script_name in ("stage-core.sh","core-readiness.sh","geoshift-activation-readiness.py"):
    assert "deploy/linux/" + script_name in workflow
print("PASS: stopped-core activation fixtures, exact GeoShift scopes, private state and bundled cold scripts")
