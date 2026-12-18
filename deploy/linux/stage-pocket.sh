#!/usr/bin/env bash
# First Pocket installation only. No core state/config change, paid request,
# firewall edit, network install, service start, or API credential exposure.
set -euo pipefail
umask 077
die(){ printf 'FAIL: %s\n' "$*" >&2; exit 1; }
[[ $# == 2 && $EUID == 0 ]] || die 'Usage: sudo bash stage-pocket.sh REVIEWED_RELEASE EXACT_COMMIT'
release="$(realpath -e -- "$1")"; commit="$2"
[[ "$commit" =~ ^[0-9a-f]{40}$ && -f "$release/SOURCE_COMMIT" && "$(cat "$release/SOURCE_COMMIT")" == "$commit" ]] || die 'Reviewed release commit mismatch.'
setup="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
[[ -f "$setup/archer-private-gateway.service" ]] || die 'Reviewed gateway service template missing.'
for tool in dotnet systemctl ss useradd install openssl; do command -v "$tool" >/dev/null || die "$tool missing."; done
for f in Microsoft.NETCore.App Microsoft.AspNetCore.App; do
  dotnet --list-runtimes | awk -v f="$f" '$1==f {split($2,v,"."); if(v[1]==10 && v[2]==0 && v[3]~/^[0-9]+$/ && v[3]>=16) ok=1} END {exit !ok}' || die "$f 10.0.16 or newer 10.0 patch required."
done
for path in /opt/archer /etc/archer; do
  [[ -d "$path" && ! -L "$path" && "$(stat -c '%u' "$path")" == 0 ]] || die "Existing root-owned parent required: $path"
  mode="$(stat -c '%a' "$path")"; (( (8#$mode & 022) == 0 )) || die "Unsafe permissions: $path"
done
[[ -f /etc/archer/core.env && ! -L /etc/archer/core.env && "$(stat -c '%u:%a' /etc/archer/core.env)" == 0:600 ]] || die 'Existing private core configuration required.'
[[ -f /opt/archer/core/SOURCE_COMMIT && ! -L /opt/archer/core/SOURCE_COMMIT ]] || die 'Core release identity missing.'
current="$(cat /opt/archer/core/SOURCE_COMMIT)"
[[ "$current" == 2f620724739a3f06fb9ccffd70d2f42a0e00bd80 || "$current" == "$commit" ]] || die 'Current core protocol compatibility has not been checked.'
for path in /opt/archer/gateway /etc/archer/gateway.env /etc/systemd/system/archer-private-gateway.service; do
  [[ ! -e "$path" && ! -L "$path" ]] || die "Existing gateway at $path; refusing to overwrite."
done
! getent passwd archergateway >/dev/null || die 'Existing gateway user; review manually.'
! getent group archergateway >/dev/null || die 'Existing gateway group; review manually.'
[[ -z "$(ss -lntH | awk '$4 ~ /:5094$/')" ]] || die 'Gateway port already occupied.'
[[ -z "$(ss -lntH | awk '$4 ~ /:5087$/ && $4 !~ /^(127\.0\.0\.1|\[::1\]):5087$/')" ]] || die 'Core must be loopback-only.'
[[ -d "$release/gateway" && ! -L "$release/gateway" ]] || die 'Gateway artifact missing.'
[[ -z "$(find "$release/gateway" ! -type d ! -type f -print -quit)" ]] || die 'Unexpected gateway link or special file.'
[[ -z "$(find "$release/gateway" -type f -links +1 -print -quit)" ]] || die 'Unexpected gateway hard link.'
for f in Archer.PrivateGateway.dll Archer.PrivateGateway.runtimeconfig.json pocket/index.html pocket/pocket.js pocket/private-client.js pocket/device-keys.js pocket/pocket.css pocket/manifest.webmanifest pocket/archer-icon.svg pocket/auth0-spa-js.production.js; do
  [[ -s "$release/gateway/$f" ]] || die "Missing reviewed asset: $f"
done
printf 'Pocket setup (enrollment only). No access to core data until device approval.\n'
read -r -p 'Exact private HTTPS hostname (without https://): ' host
read -r -p 'Auth0 Pocket SPA Client ID (not a secret): ' client
read -r -s -p 'Exact Auth0 owner user_id (auth0|…): ' owner; printf '\n'
[[ "$host" =~ ^[a-z0-9][a-z0-9.-]+\.ts\.net$ && ${#host} -le 180 ]] || die 'Invalid private hostname.'
[[ "$client" =~ ^[A-Za-z0-9_-]{12,128}$ && "$client" != REPLACE_* ]] || die 'Invalid SPA client.'
[[ "$owner" =~ ^auth0\|[A-Za-z0-9_-]{1,120}$ ]] || die 'Invalid owner subject.'
key="$(openssl rand -hex 32)"
[[ "$key" =~ ^[a-f0-9]{64}$ ]] || die 'Bridge key generation failed.'
useradd --system --user-group --no-create-home --home-dir /nonexistent --shell /usr/sbin/nologin archergateway
install -d -o root -g root -m 0755 /opt/archer/gateway
cp -R -- "$release/gateway/." /opt/archer/gateway/
chown -R root:root /opt/archer/gateway
chmod -R u=rwX,go=rX /opt/archer/gateway
install -o root -g root -m 0644 "$release/SOURCE_COMMIT" /opt/archer/gateway/SOURCE_COMMIT
# With umask 077, write once to a new root-only file. Never print keys.
set -C
{
  printf 'ARCHER_PRIVATE_GATEWAY_ENABLED=true\nARCHER_PRIVATE_CLIENT_MODE=pocket\nARCHER_PRIVATE_POCKET_ENROLLMENT_ONLY=true\n'
  printf 'ARCHER_PRIVATE_HOST=%s\nARCHER_PRIVATE_AUTH0_DOMAIN=dev-1l3ic41kxj7zpeb8.us.auth0.com\n' "$host"
  printf 'ARCHER_PRIVATE_NATIVE_CLIENT_ID=\nARCHER_PRIVATE_POCKET_CLIENT_ID=%s\n' "$client"
  printf 'ARCHER_PRIVATE_OWNER_SUBJECT=%s\nARCHER_COMPANION_DEVICE_SHA256=\nARCHER_COMPANION_BRIDGE_KEY=%s\n' "$owner" "$key"
} > /etc/archer/gateway.env
set +C
unset owner key
install -o root -g root -m 0644 "$setup/archer-private-gateway.service" /etc/systemd/system/archer-private-gateway.service
systemctl daemon-reload
printf 'Pocket staged in enrollment-only mode. Core unchanged; gateway NOT started.\n'
printf 'Start gateway only after configuring the owner-only private network. Verify HTTPS, install the Home Screen app, sign in and prepare its key.\n'
