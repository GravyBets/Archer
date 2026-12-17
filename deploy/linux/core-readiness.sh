#!/usr/bin/env bash
# Read-only cold staging gate; not a production security audit.
set -euo pipefail
mode="${1:---prepared}"
die(){ printf 'FAIL: %s\n' "$*" >&2; exit 1; }
pass(){ printf 'PASS: %s\n' "$*"; }
[[ $# -le 1 && ( "$mode" == --prepared || "$mode" == --live ) ]] || die 'Use --prepared or --live.'
[[ $EUID == 0 ]] || die 'Run as root.'
for tool in dotnet systemctl ss curl stat; do command -v "$tool" >/dev/null || die "$tool missing."; done
for framework in Microsoft.NETCore.App Microsoft.AspNetCore.App; do
  dotnet --list-runtimes | awk -v f="$framework" '$1==f {split($2,v,"."); if(v[1]==10 && v[2]==0 && v[3]~/^[0-9]+$/ && v[3]>=16) ok=1} END {exit !ok}' || die "$framework 10.0.16 or newer 10.0 patch required."
done
pass 'Patched shared runtimes installed'
getent passwd archer >/dev/null || die 'Dedicated service user missing.'
[[ -d /var/lib/archer/core && ! -L /var/lib/archer/core && "$(stat -c '%U:%G:%a' /var/lib/archer/core)" == archer:archer:700 ]] || die 'Private state directory ownership or mode incorrect.'
[[ -d /opt/archer/core && ! -L /opt/archer/core ]] || die 'Core release missing.'
# Inspect release ownership and modes explicitly (find expressions must print all failures).
bad_files="$(find /opt/archer/core \( ! -user root -o ! -group root -o -perm /022 -o ! -type d ! -type f \) -print -quit)"
[[ -z "$bad_files" ]] || die 'Release contains writable, non-root-owned or special files.'
[[ -f /opt/archer/core/Archer.MissionControl.dll && -f /opt/archer/core/SOURCE_COMMIT ]] || die 'Incomplete core release.'
[[ "$(cat /opt/archer/core/SOURCE_COMMIT)" =~ ^[0-9a-f]{40}$ ]] || die 'Missing exact release identity.'
envfile=/etc/archer/core.env
[[ -f "$envfile" && ! -L "$envfile" && "$(stat -c '%U:%G:%a' "$envfile")" == root:root:600 ]] || die 'Private core env permissions incorrect.'
# Cold acceptance permits only the reviewed blank credential template. Never source or print it.
template="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)/core.env.example"
cmp -s "$envfile" "$template" || die 'Cold staging requires unchanged blank credential template.'
pass 'Private paths and blank credentials verified'
systemctl cat archer-core.service >/dev/null 2>&1 || die 'Core systemd unit missing.'
[[ "$(systemctl show -p FragmentPath --value archer-core.service)" == /etc/systemd/system/archer-core.service ]] || die 'Unexpected service unit location.'
[[ -z "$(systemctl show -p DropInPaths --value archer-core.service)" ]] || die 'Unexpected systemd override; review manually.'
unit="$(dirname -- "$template")/archer-core.service"
cmp -s "$unit" /etc/systemd/system/archer-core.service || die 'Service unit differs from reviewed template.'
addresses="$(ss -lntH | awk '{print $4}')"
seen=0
while IFS= read -r address; do
  case "$address" in
    127.0.0.1:5087) seen=1;;
    *:5087|*:5094) die 'Unexpected Archer listener; do not expose the core or start the gateway.';;
  esac
done <<< "$addresses"
if [[ "$mode" == --prepared ]]; then
  (( seen == 0 )) || die 'Core already listening during prepared check.'
  if systemctl is-active --quiet archer-core.service; then die 'Core already running.'; fi
else
  (( seen == 1 )) || die 'Core loopback listener missing.'
  systemctl is-active --quiet archer-core.service || die 'Core service not active.'
  curl --silent --show-error --fail --max-time 5 http://127.0.0.1:5087/api/health >/dev/null || die 'Local core health failed.'
  curl --silent --show-error --fail --max-time 5 http://127.0.0.1:5087/api/config | grep -Eq '"configured"[[:space:]]*:[[:space:]]*false' || die 'AI must remain unconfigured during cold acceptance.'
fi
pass 'Core service and local-only network checks'
printf 'Cold staging %s passed. Verify firewall, SSH access, state backup and restore separately. No production approval implied.\n' "$mode"
