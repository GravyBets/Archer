#!/usr/bin/env bash
# First installation ONLY. Run from a trusted reviewed release, not a draft.
# No network calls, credentials, migration, service startup, or firewall changes.
set -euo pipefail
umask 077
die(){ printf 'FAIL: %s\n' "$*" >&2; exit 1; }
[[ $# == 2 ]] || die 'Usage: sudo bash stage-core.sh EXTRACTED_RELEASE_DIRECTORY EXPECTED_COMMIT'
[[ $EUID == 0 ]] || die 'Run as root on the new personal server.'
release="$(realpath -e -- "$1")"
commit="$2"
[[ "$commit" =~ ^[0-9a-f]{40}$ ]] || die 'Expected commit must be the exact reviewed GitHub SHA.'
[[ -f "$release/SOURCE_COMMIT" && "$(cat "$release/SOURCE_COMMIT")" == "$commit" ]] || die 'Release commit mismatch.'
[[ -d "$release/core" && -f "$release/core/Archer.MissionControl.dll" && -f "$release/core/Archer.MissionControl.runtimeconfig.json" ]] || die 'Core artifacts missing.'
bad_files="$(find "$release/core" ! -type d ! -type f -print -quit)"
[[ -z "$bad_files" ]] || die 'Unexpected symlink or special file in core release.'
hard_links="$(find "$release/core" -type f -links +1 -print -quit)"
[[ -z "$hard_links" ]] || die 'Unexpected hard-linked file in core release.'
source_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
[[ -f "$source_dir/archer-core.service" && -f "$source_dir/core.env.example" ]] || die 'Reviewed service templates missing.'
for tool in dotnet systemctl ss useradd install; do command -v "$tool" >/dev/null || die "$tool missing."; done
# Both shared frameworks must contain a patched 10.0 runtime (December 2026 advisory).
for framework in Microsoft.NETCore.App Microsoft.AspNetCore.App; do
  dotnet --list-runtimes | awk -v f="$framework" '$1==f {split($2,v,"."); if(v[1]==10 && v[2]==0 && v[3]~/^[0-9]+$/ && v[3]>=16) ok=1} END {exit !ok}' || die "$framework 10.0.16 or newer 10.0 patch required."
done
listeners="$(ss -lntH | awk '$4 ~ /:(5087|5094)$/')"
[[ -z "$listeners" ]] || die 'An Archer port is already listening.'
for path in /opt/archer/core /var/lib/archer/core /etc/archer/core.env /etc/systemd/system/archer-core.service; do
  [[ ! -e "$path" && ! -L "$path" ]] || die "Existing installation or state at $path; refusing to overwrite."
done
for path in /opt/archer /var/lib/archer /etc/archer; do
  [[ ! -L "$path" ]] || die "Unexpected symbolic directory: $path."
  if [[ -e "$path" ]]; then
    [[ -d "$path" && "$(stat -c %u "$path")" == 0 ]] || die "Parent must be root-owned: $path."
    mode="$(stat -c %a "$path")"; (( (8#$mode & 022) == 0 )) || die "Parent is group/world writable: $path."
  fi
done
if getent passwd archer >/dev/null; then die 'Service account archer already exists; use manual reviewed migration.'; fi
if getent group archer >/dev/null; then die 'Service group archer already exists; use manual reviewed migration.'; fi
useradd --system --user-group --no-create-home --home-dir /nonexistent --shell /usr/sbin/nologin archer
install -d -o root -g root -m 0755 /opt/archer/core
install -d -o archer -g archer -m 0700 /var/lib/archer/core
install -d -o root -g root -m 0700 /etc/archer
cp -R -- "$release/core/." /opt/archer/core/
chown -R root:root /opt/archer/core
chmod -R u=rwX,go=rX /opt/archer/core
install -o root -g root -m 0644 "$release/SOURCE_COMMIT" /opt/archer/core/SOURCE_COMMIT
install -o root -g root -m 0600 "$source_dir/core.env.example" /etc/archer/core.env
install -o root -g root -m 0644 "$source_dir/archer-core.service" /etc/systemd/system/archer-core.service
systemctl daemon-reload
printf 'Core staged at reviewed commit %s. Service has NOT been started or enabled.\n' "$commit"
printf 'Use the core-only readiness check before starting. Keep credentials blank until cold-start acceptance passes.\n'
