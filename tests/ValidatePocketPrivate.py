from pathlib import Path
import importlib.util
import subprocess
import json
import re

root=Path(__file__).resolve().parents[1]
gateway=root/"Archer.PrivateGateway"
pocket=gateway/"pocket"
program=(gateway/"Program.cs").read_text()
boundary=(gateway/"PocketBoundary.cs").read_text()
app=(pocket/"pocket.js").read_text()
client=(pocket/"private-client.js").read_text()
html=(pocket/"index.html").read_text()
sdk=(root/"tools/fetch-pocket-sdk.sh").read_text()
assert "settings.Pocket" in program and "PocketBoundary.Allows" in program
assert "frame-ancestors 'none'" in program and 'script-src \'self\'' in program
assert "Microsoft.AspNetCore.Hosting.Diagnostics" in program
assert "settings.EnrollmentOnly" in boundary
assert 'origin == "https://" + settings.Host' in boundary
assert "UseStaticFiles" not in program and "/api/state" not in program
assert "cdn.auth0.com" not in html and "https://" not in html
assert 'cacheLocation:\'memory\'' in app and 'useRefreshTokens:false' in app
assert "innerHTML" not in app and "localStorage" not in app and "localStorage" not in client
assert 'await api.pending(\'add\',id)' in app and 'await client.send(message,id)' in app
assert app.index("await api.pending('add',id)") < app.index("await client.send(message,id)")
assert "archive.read_bytes()" in sdk and "hashlib.sha512" in sdk and "extractall" not in sdk
manifest=json.loads((pocket/"manifest.webmanifest").read_text())
assert manifest["display"]=="standalone" and manifest["start_url"]=="/"
ids=re.findall(r'\bid="([^"]+)"',html)
assert len(ids)==len(set(ids))
for element in re.findall(r"\$\('([^']+)'\)",app): assert element in ids,element
for file in (pocket/"pocket.js",pocket/"private-client.js"):
    subprocess.run(["node","--check",str(file)],check=True)
for script in ("stage-pocket.sh",):
    subprocess.run(["bash","-n",str(root/"deploy/linux"/script)],check=True)
subprocess.run(["bash","-n",str(root/"tools/fetch-pocket-sdk.sh")],check=True)
spec=importlib.util.spec_from_file_location("approval",root/"deploy/linux/approve-pocket.py")
approval=importlib.util.module_from_spec(spec);spec.loader.exec_module(approval)
core="OPENAI_API_KEY=synthetic\nARCHER_COMPANION_BRIDGE_KEY=\nARCHER_CODING_ENABLED=true\n"
gateway_env="""ARCHER_PRIVATE_GATEWAY_ENABLED=true
ARCHER_PRIVATE_CLIENT_MODE=pocket
ARCHER_PRIVATE_POCKET_ENROLLMENT_ONLY=true
ARCHER_PRIVATE_HOST=archer.owner.ts.net
ARCHER_PRIVATE_AUTH0_DOMAIN=dev-1l3ic41kxj7zpeb8.us.auth0.com
ARCHER_PRIVATE_NATIVE_CLIENT_ID=
ARCHER_PRIVATE_POCKET_CLIENT_ID=fixture_spa_client
ARCHER_PRIVATE_OWNER_SUBJECT=auth0|fixture
ARCHER_COMPANION_DEVICE_SHA256=
ARCHER_COMPANION_BRIDGE_KEY="""+"a"*64+"\n"
c,g=approval.prepare(core,gateway_env,"b"*64)
assert c==core.replace("ARCHER_COMPANION_BRIDGE_KEY=\n","ARCHER_COMPANION_BRIDGE_KEY="+"a"*64+"\n")
assert approval.plain_env(g)["ARCHER_COMPANION_DEVICE_SHA256"]=="B"*64
assert approval.plain_env(g)["ARCHER_PRIVATE_POCKET_ENROLLMENT_ONLY"]=="false"
for ce,ge,fp in [(core,gateway_env,"bad"),(core,gateway_env.replace("ONLY=true","ONLY=false"),"B"*64),
                 (core.replace("BRIDGE_KEY=\n","BRIDGE_KEY="+"c"*64+"\n"),gateway_env,"B"*64),
                 (core+"OPENAI_API_KEY=duplicate\n",gateway_env,"B"*64)]:
    try: approval.prepare(ce,ge,fp)
    except ValueError: continue
    raise AssertionError("Unsafe approval accepted")
print("PASS: Pocket browser-only boundary and static UI, no persistent tokens, pinned dependency, no automatic messages, config-only approval with original core flags preserved")

assert 'work-summary' in ids and 'work-count' in ids and 'pending-title' in ids
assert '45_000' in app and "selectedTab==='chat'" in app and "selectedTab='today'" in app
assert 'Review and decisions' in app and 'Completed work history' in app
print("PASS: Owner-first Pocket hierarchy, bounded read-only work refresh and explicit message state")


assert 'today-content' in ids and 'today-open' in ids
assert "renderToday(view.today)" in app and "selectTab(todayDestination)" in app
assert '/api/today' not in program, "Desktop route not forwarded by Pocket"
print("PASS: Phone Today is a read-only overview of recorded state")

