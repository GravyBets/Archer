#!/usr/bin/env bash
# Package a local copy of the official, exact Auth0 SPA SDK. No npm scripts,
# runtime CDN execution or floating dependency. Version/integrity from the
# official auth0/auth0-react package-lock.json. Renew only after review.
set -euo pipefail
[[ $# == 1 ]] || { echo 'Usage: fetch-pocket-sdk.sh OUTPUT_DIRECTORY' >&2; exit 2; }
out="$1"
mkdir -p "$out"
temp="$(mktemp -d)"
trap 'rm -rf -- "$temp"' EXIT
curl --proto '=https' --tlsv1.2 --fail --silent --show-error --max-time 60 \
  'https://registry.npmjs.org/@auth0/auth0-spa-js/-/auth0-spa-js-2.31.0.tgz' -o "$temp/sdk.tgz"
python3 - "$temp/sdk.tgz" "$out" <<'PY'
import base64, hashlib, pathlib, sys, tarfile
archive, output = pathlib.Path(sys.argv[1]), pathlib.Path(sys.argv[2])
expected = "/9HaDEuJtOm15IB1EyXMyvYr1b2IMzg6TvnVKgB0B592h9or2SH9/6w4vJnR2NkKoKYLk7aL9fQrTVIfHhHSNQ=="
if base64.b64encode(hashlib.sha512(archive.read_bytes()).digest()).decode() != expected:
    sys.exit("Auth0 SDK package integrity mismatch; refusing to stage.")
with tarfile.open(archive, "r:gz") as bundle:
    for src, dst in [("package/dist/auth0-spa-js.production.js", "auth0-spa-js.production.js"),
                     ("package/LICENSE", "Auth0-SDK-LICENSE.txt")]:
        member = bundle.getmember(src)
        if not member.isfile() or not 0 < member.size <= 4 * 1024 * 1024:
            sys.exit("Unexpected SDK archive member")
        (output / dst).write_bytes(bundle.extractfile(member).read())
print("Pinned Auth0 SPA SDK 2.31.0 package integrity verified.")
PY
