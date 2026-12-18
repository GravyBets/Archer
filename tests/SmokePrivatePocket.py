"""Local HTTP acceptance with synthetic owner IDs; no AI, repo or Auth0 calls."""
from pathlib import Path
import os
import subprocess
import time
import urllib.request
import urllib.error

root=Path(__file__).resolve().parents[1]
gateway=root/"Archer.PrivateGateway/bin/Release/net10.0/Archer.PrivateGateway.dll"
env={**os.environ,"ARCHER_PRIVATE_GATEWAY_ENABLED":"true",
     "ASPNETCORE_ENVIRONMENT":"Production","ARCHER_PRIVATE_CLIENT_MODE":"pocket",
     "ARCHER_PRIVATE_HOST":"archer.fixture.ts.net","ARCHER_PRIVATE_AUTH0_DOMAIN":"dev-example.us.auth0.com",
     "ARCHER_PRIVATE_NATIVE_CLIENT_ID":"","ARCHER_PRIVATE_POCKET_CLIENT_ID":"fixture_pocket_client",
     "ARCHER_PRIVATE_OWNER_SUBJECT":"auth0|fixture","ARCHER_COMPANION_BRIDGE_KEY":"A"*64}
host="archer.fixture.ts.net"
def req(path, method="GET", hostname=host, origin=None):
    headers={"Host":hostname}
    if origin is not None: headers["Origin"]=origin
    data=None
    if method=="POST":
        headers["Content-Type"]="application/json";data=b"{}"
    request=urllib.request.Request("http://127.0.0.1:5094"+path,headers=headers,data=data,method=method)
    try:
        with urllib.request.urlopen(request,timeout=3) as response:
            return response.status, response.headers, response.read()
    except urllib.error.HTTPError as response:
        return response.code, response.headers, response.read()
def test(enroll):
    configuration={**env,"ARCHER_PRIVATE_POCKET_ENROLLMENT_ONLY":"true" if enroll else "false",
                    "ARCHER_COMPANION_DEVICE_SHA256":"" if enroll else "B"*64}
    proc=subprocess.Popen(["dotnet",str(gateway)],env=configuration,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
    try:
        for _ in range(60):
            if proc.poll() is not None: raise AssertionError("Gateway stopped before readiness")
            try:
                if req("/health/live",hostname="127.0.0.1")[0]==200:break
            except OSError:pass
            time.sleep(.15)
        else:raise AssertionError("Gateway did not become ready")
        status,headers,body=req("/?code=synthetic&state=synthetic")
        assert status==200 and b"Connect your iPhone" in body
        assert headers.get("Cache-Control")=="no-store" and "frame-ancestors 'none'" in headers.get("Content-Security-Policy","")
        assert req("/pocket-config.json")[0]==200
        assert req("/auth0-spa-js.production.js")[0]==200
        assert req("/api/state")[0]==403
        assert req("/v1/overview",hostname="localhost")[0]==403
        assert req("/v1/overview?anything=1")[0]==403
        assert req("/v1/message","POST",origin="https://not-owner.example")[0]==403
        assert req("/v1/message","POST")[0]==403
        assert req("/v1/overview")[0]==(403 if enroll else 401)
        assert req("/v1/challenge","POST",origin="https://"+host)[0]==(403 if enroll else 401)
    finally:
        proc.terminate()
        try:proc.wait(5)
        except subprocess.TimeoutExpired:proc.kill();proc.wait()
test(True);test(False)
print("PASS: Real Pocket gateway starts loopback-only; enrollment-only blocks every core operation; active mode enforces owner auth, host/origin, no-store and asset boundaries.")
