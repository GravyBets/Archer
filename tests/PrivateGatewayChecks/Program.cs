using Archer.PrivateGateway;
using Archer.RemoteGateway;
using System.Security.Cryptography;
using System.Security.Claims;
using System.Text;

void Check(bool condition,string name) { if(!condition) throw new Exception(name); Console.WriteLine("PASS: "+name); }
using var owner=ECDsa.Create(ECCurve.NamedCurves.nistP256);
var parameters=owner.ExportParameters(false);
var raw=new byte[]{4}.Concat(parameters.Q.X!).Concat(parameters.Q.Y!).ToArray();
var key=Convert.ToBase64String(raw);
var fingerprint=DeviceProof.Hash(raw);
var guard=new DeviceProof(fingerprint);
var now=DateTimeOffset.UtcNow;
var body=Encoding.UTF8.GetBytes("{\"message\":\"hello\"}");
DeviceProof.Challenge Begin(string path=DeviceProof.Message)=>guard.Begin("POST",path,DeviceProof.Hash(body),now)!;
string Sign(DeviceProof.Challenge c)=>Convert.ToBase64String(owner.SignData(DeviceProof.Payload(c),HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
var challenge=Begin();
Check(guard.Consume(challenge.Ticket,"POST",DeviceProof.Message,body,key,Sign(challenge),now),"approved hardware-shaped key and exact request");
Check(!guard.Consume(challenge.Ticket,"POST",DeviceProof.Message,body,key,Sign(challenge),now),"replay rejected");
challenge=Begin();
Check(!guard.Consume(challenge.Ticket,"POST",DeviceProof.Message,[1,2],key,Sign(challenge),now),"changed request body rejected");
challenge=Begin();
Check(!guard.Consume(challenge.Ticket,"POST",DeviceProof.Receipt,body,key,Sign(challenge),now),"message cannot become receipt or arbitrary route");
challenge=Begin();
Check(!guard.Consume(challenge.Ticket,"POST",DeviceProof.Message,body,key,Sign(challenge),now.AddMinutes(2)),"expired ticket rejected");
challenge=Begin();
using var attacker=ECDsa.Create(ECCurve.NamedCurves.nistP256);
var a=attacker.ExportParameters(false);
var wrong=Convert.ToBase64String(new byte[]{4}.Concat(a.Q.X!).Concat(a.Q.Y!).ToArray());
Check(!guard.Consume(challenge.Ticket,"POST",DeviceProof.Message,body,wrong,Sign(challenge),now),"unapproved device rejected");
Check(guard.Begin("POST","/api/projects",DeviceProof.Hash(body),now)==null,"no admin route proof");
Check(guard.Begin("GET",DeviceProof.Overview,DeviceProof.Hash(body),now)==null,"read proof requires empty body");

ClaimsPrincipal Scopes(string scope, bool authenticated = true) =>
    new(new ClaimsIdentity([new Claim("scope", scope)], authenticated ? "verified-owner" : null));
Check(GatewayScopes.Allows(Scopes("conversation:read"), "conversation:read"), "owner read token permits overview");
Check(!GatewayScopes.Allows(Scopes("conversation:read"), "conversation:write"), "read-only token cannot send or recover write receipts");
Check(!GatewayScopes.Allows(Scopes("conversation:write"), "conversation:read"), "write-only token cannot read overview");
Check(GatewayScopes.Allows(Scopes("conversation:write"), "conversation:write"), "write token permits bounded messages");
Check(!GatewayScopes.Allows(Scopes("conversation:read", false), "conversation:read"), "unsigned identity cannot read");
Check(!GatewayScopes.Allows(Scopes("conversation:read conversation:write"), "admin:all"), "no admin operation can be implied by owner scopes");

Check(!GatewayScopes.CanAcceptReview(Scopes("conversation:read conversation:write"), true), "chat token never grants review");
Check(!GatewayScopes.CanAcknowledge(Scopes("conversation:read")) &&
      !GatewayScopes.CanAcknowledge(Scopes("conversation:write")) &&
      GatewayScopes.CanAcknowledge(Scopes("conversation:read conversation:write")), "alert acknowledgment requires both owner conversation scopes");
Check(!GatewayScopes.CanAcceptReview(Scopes("conversation:read conversation:write review:accept"), false), "review disabled unless explicitly opted in");
Check(GatewayScopes.CanAcceptReview(Scopes("conversation:read conversation:write review:accept"), true), "distinct authenticated owner scope required");
challenge=Begin();
Check(!guard.Consume(challenge.Ticket,"POST",DeviceProof.Review,body,key,Sign(challenge),now),"message proof cannot become acceptance");
challenge=Begin(DeviceProof.Review);
Check(guard.Consume(challenge.Ticket,"POST",DeviceProof.Review,body,key,Sign(challenge),now),"review proof bound to exact route and body");
challenge=Begin(DeviceProof.Acknowledge);
Check(!guard.Consume(challenge.Ticket,"POST",DeviceProof.Review,body,key,Sign(challenge),now),"acknowledgment proof cannot become review");
challenge=Begin(DeviceProof.Acknowledge);
Check(guard.Consume(challenge.Ticket,"POST",DeviceProof.Acknowledge,body,key,Sign(challenge),now),"acknowledgment proof bound to route and body");

var config=new Dictionary<string,string>{
 ["ARCHER_PRIVATE_GATEWAY_ENABLED"]="true",["ARCHER_PRIVATE_HOST"]="archer.owner.ts.net",
 ["ARCHER_PRIVATE_AUTH0_DOMAIN"]="dev-example.us.auth0.com",["ARCHER_PRIVATE_NATIVE_CLIENT_ID"]="example_native_client",
 ["ARCHER_PRIVATE_OWNER_SUBJECT"]="auth0|fixture",["ARCHER_COMPANION_BRIDGE_KEY"]=new string('A',64),
 ["ARCHER_COMPANION_DEVICE_SHA256"]=fingerprint
};
var settings=PrivateSettings.Load(k=>config.GetValueOrDefault(k));
ClaimsPrincipal Claims(string subject,string client)=>new(new ClaimsIdentity(new[]{new Claim("sub",subject),new Claim("azp",client),new Claim("scope","conversation:read conversation:write")},"fixture"));
Check(Auth0OwnerClaimPolicy.AcceptValidatedClaims(Claims("auth0|fixture","example_native_client"),settings.Owner),"pinned owner and native OAuth client claim contract");
Check(!Auth0OwnerClaimPolicy.AcceptValidatedClaims(Claims("auth0|other","example_native_client"),settings.Owner),"wrong owner rejected");
Check(!Auth0OwnerClaimPolicy.AcceptValidatedClaims(Claims("auth0|fixture","wrong_client_id"),settings.Owner),"wrong OAuth client rejected");
config["ARCHER_PRIVATE_HOST"]="public.example.com";
try { PrivateSettings.Load(k=>config.GetValueOrDefault(k)); throw new Exception("Public hostname accepted"); } catch(InvalidOperationException) { Check(true,"private gateway hostname required"); }

config["ARCHER_PRIVATE_HOST"]="archer.owner.ts.net";
Check(PocketBoundary.Allows(settings,settings.Host,"POST",DeviceProof.Message,null,false,0),"native client accepts no-Origin requests");
Check(!PocketBoundary.Allows(settings,settings.Host,"POST",DeviceProof.Message,"https://"+settings.Host,false,0),"native client still rejects browser Origin");
config["ARCHER_PRIVATE_CLIENT_MODE"]="pocket";
config.Remove("ARCHER_PRIVATE_NATIVE_CLIENT_ID");
config["ARCHER_PRIVATE_POCKET_CLIENT_ID"]="example_pocket_client";
config["ARCHER_PRIVATE_POCKET_ENROLLMENT_ONLY"]="true";
config.Remove("ARCHER_COMPANION_DEVICE_SHA256");
var enrollment=PrivateSettings.Load(k=>config.GetValueOrDefault(k));
var origin="https://"+enrollment.Host;
Check(enrollment.Pocket&&enrollment.EnrollmentOnly,"Pocket enrollment-only is explicit");
Check(PocketBoundary.Allows(enrollment,enrollment.Host,"GET","/",null,true,300),"OAuth callback can load only Pocket shell");
Check(!PocketBoundary.Allows(enrollment,enrollment.Host,"POST","/v1/challenge",origin,false,0),"enrollment cannot obtain API challenge");
Check(!PocketBoundary.Allows(enrollment,enrollment.Host,"GET",DeviceProof.Overview,null,false,0),"enrollment cannot read core");
config["ARCHER_PRIVATE_POCKET_ENROLLMENT_ONLY"]="false";
try { PrivateSettings.Load(k=>config.GetValueOrDefault(k)); throw new Exception("Unpinned device accepted"); } catch(InvalidOperationException) { Check(true,"active Pocket must pin a device"); }
config["ARCHER_COMPANION_DEVICE_SHA256"]=fingerprint;
var pocket=PrivateSettings.Load(k=>config.GetValueOrDefault(k));
Check(Auth0OwnerClaimPolicy.AcceptValidatedClaims(Claims("auth0|fixture","example_pocket_client"),pocket.Owner),"exact SPA owner claim");
Check(!Auth0OwnerClaimPolicy.AcceptValidatedClaims(Claims("auth0|fixture","example_native_client"),pocket.Owner),"native credentials not accepted in browser mode");
Check(!PocketBoundary.Allows(pocket,pocket.Host,"POST",DeviceProof.Review,origin,false,0), "review route closed by default");
Check(PocketBoundary.Allows(pocket,pocket.Host,"POST",DeviceProof.Review,origin,false,0,true), "explicit review route opt-in");
Check(!PocketBoundary.Allows(enrollment,enrollment.Host,"POST",DeviceProof.Review,origin,false,0,true), "enrollment cannot review even if opted in");
Check(PocketBoundary.Allows(pocket,pocket.Host,"POST",DeviceProof.Acknowledge,origin,false,0), "enrolled private origin permits acknowledgment");
Check(!PocketBoundary.Allows(enrollment,enrollment.Host,"POST",DeviceProof.Acknowledge,origin,false,0) &&
      !PocketBoundary.Allows(pocket,pocket.Host,"POST",DeviceProof.Acknowledge,"https://other.example",false,0),
      "enrollment and foreign origin cannot acknowledge");
Check(PocketBoundary.Allows(pocket,pocket.Host,"POST",DeviceProof.Message,origin,false,0),"exact same-origin message");
foreach(var rejected in new string?[]{null,"null","https://evil.example","https://"+pocket.Host+".evil.example"})
    Check(!PocketBoundary.Allows(pocket,pocket.Host,"POST",DeviceProof.Message,rejected,false,0),"wrong/missing Origin rejected");
Check(!PocketBoundary.Allows(pocket,"localhost","GET",DeviceProof.Overview,null,false,0),"browser API rejects loopback Host");
Check(!PocketBoundary.Allows(pocket,pocket.Host,"POST",DeviceProof.Message,origin,true,5),"API queries rejected");
Check(!PocketBoundary.Allows(pocket,pocket.Host,"GET","/api/state",null,false,0),"no desktop admin upstream");
Check(!PocketBoundary.Allows(pocket,pocket.Host,"GET","/pocket.js",null,true,10),"assets reject queries");
Check(!PocketBoundary.Allows(pocket,pocket.Host,"GET","/",null,true,4097),"oversize callback rejected");
config["ARCHER_PRIVATE_NATIVE_CLIENT_ID"]="example_native_client";
try { PrivateSettings.Load(k=>config.GetValueOrDefault(k)); throw new Exception("Dual clients accepted"); } catch(InvalidOperationException) { Check(true,"browser and native clients cannot be combined"); }


