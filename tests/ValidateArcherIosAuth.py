#!/usr/bin/env python3
"""Offline static safety contract for Archer's Auth0 iPhone login prototype.

This does not claim to validate a signed token or execute OAuth on a device.
"""
from pathlib import Path
import plistlib
import re

ROOT = Path(__file__).resolve().parents[1]
APP = ROOT / "ios" / "ArcherMobile" / "App"
SPEC = (APP.parent / "project.yml").read_text()
INFO = plistlib.loads((APP / "Info.plist").read_bytes())
AUTH = plistlib.loads((APP / "Auth0.plist").read_bytes())
CONFIG = (APP / "ArcherAuthConfiguration.swift").read_text()
SESSION = (APP / "ArcherAuthSession.swift").read_text()
DEVICE = (APP / "ArcherDeviceIdentity.swift").read_text()
NOTIFICATION = (APP / "ArcherNotificationTest.swift").read_text()
NOTIFICATION_DELEGATE = (APP / "ArcherNotificationDelegate.swift").read_text()
APP_ENTRY = (APP / "ArcherMobileApp.swift").read_text()
POCKET_CONFIG = (ROOT / "web" / "archer-pocket" / "config.js").read_text()
VIEW = (APP / "ArcherWelcomeView.swift").read_text()
README = (APP.parent / "README.md").read_text()

EXPECTED_BUNDLE = "com.gravybets.archer.dev"
EXPECTED_AUDIENCE = "https://archer.example/api/dev"
EXPECTED_DOMAIN = "dev-1l3ic41kxj7zpeb8.us.auth0.com"
checks = 0


def ensure(condition, explanation):
    global checks
    checks += 1
    assert condition, explanation


ensure("exactVersion: 3.3.1" in SPEC, "stable Auth0.swift version pinned")
ensure("https://github.com/auth0/Auth0.swift" in SPEC, "official SDK dependency")
ensure("PRODUCT_BUNDLE_IDENTIFIER: " + EXPECTED_BUNDLE in SPEC, "bundle ID pinned")
ensure("iOS: \"17.0\"" in SPEC, "iOS minimum version pinned")
scheme = INFO["CFBundleURLTypes"][0]["CFBundleURLSchemes"]
ensure(scheme == [EXPECTED_BUNDLE], "only authorized callback URL scheme registered")
ensure("REPLACE_WITH_AUTH0_NATIVE_APP_CLIENT_ID" == AUTH["ClientId"],
       "real client ID not inadvertently published")
ensure(AUTH["Domain"] == EXPECTED_DOMAIN, "tenant domain matches configured local Auth0")
ensure(EXPECTED_DOMAIN in POCKET_CONFIG, "Native Auth0 domain agrees with already-tested iPhone Pocket tenant")
ensure("dev-113ic41kxj7zpeb8.us.auth0.com" not in
       (CONFIG + SESSION + README + POCKET_CONFIG), "previous Native Auth0 domain typo is forbidden")
ensure(EXPECTED_BUNDLE in CONFIG, "bundle is checked at runtime")
ensure(EXPECTED_AUDIENCE in CONFIG, "Auth0 custom API audience is explicitly requested")
ensure(EXPECTED_DOMAIN in CONFIG, "app and tenant config must match")
ensure("offline_access conversation:read conversation:write" in CONFIG,
       "expected minimal user delegated scope request")
ensure("Auth0.webAuth()" in SESSION, "system browser Auth0 flow used")
ensure(".audience(ArcherAuthConfiguration.apiAudience)" in SESSION,
       "Native authorization request includes audience")
ensure(".scope(ArcherAuthConfiguration.requestedScope)" in SESSION,
       "scopes passed to Auth0")
ensure(".start()" in SESSION, "official Auth0 PKCE WebAuth flow")
ensure("CredentialsManager(authentication: Auth0.authentication())" in SESSION,
       "Auth0 Keychain CredentialsManager used")
ensure("credentials.store(credentials: result)" in SESSION,
       "credentials stored via official Keychain manager")
ensure("credentials.credentials(minTTL: 60)" in SESSION,
       "session renewal uses credentials manager")
ensure("credentials.clear()" in SESSION, "logout attempts Keychain clear")
ensure("Auth0.webAuth().logout()" in SESSION, "browser session logout attempted")
ensure("ArcherAuthConfiguration.configured" in SESSION,
       "sign-in disabled when local Client ID unset")
ensure(".disabled(!ArcherAuthConfiguration.configured)" in VIEW,
       "button disabled when Client ID is placeholder")
ensure("Gateway access still awaits" in SESSION or "gateway access still" in SESSION,
       "server authorization never inferred from client sign-in")
ensure("device enrollment" in VIEW.lower(), "device gate clearly disclosed")
ensure("Remote conversations: require approved private server" in VIEW, "server and device approval are required")
ensure("no token" in README.lower(), "readme documents token-redaction policy")
ensure("client secret" in README.lower(), "README rejects client secret")

swift_source = "\n".join(x.read_text() for x in APP.glob("*.swift"))
for prohibited in (
    "print(credentials", "print(result", "print(error", "UserDefaults",
    "UIPasteboard", "WKWebView", "client_secret", "grant_type=password",
    "clientCredentials", "http://", "localhost:5093"
):
    ensure(prohibited not in swift_source,
           "iPhone source must not expose tokens or unsupported auth: " + prohibited)
ensure('"openid profile email offline_access conversation:read conversation:write"' in CONFIG,
       "request a real ID token with openid")
for phrase in (
    "SecureEnclave.P256.Signing.PrivateKey()",
    "kSecAttrAccessibleWhenUnlockedThisDeviceOnly",
    "kSecAttrSynchronizable",
    "ARCHER_NATIVE_DEVICE_LOCAL_TEST_V1",
    "key.publicKey.isValidSignature",
    "SecItemDelete(query as CFDictionary)",
    "NOT enrolled or approved",
):
    ensure(phrase in DEVICE, "native hardware key guard: " + phrase)
for phrase in (
    "UNUserNotificationCenter.current().requestAuthorization",
    "UNTimeIntervalNotificationTrigger(timeInterval: 5",
    "UNUserNotificationCenter.current().add(request)",
    "removePendingNotificationRequests",
    "NOT remote push",
):
    ensure(phrase in NOTIFICATION, "local notification safety: " + phrase)
ensure("device.prepare()" in VIEW and "device.testLocalProof()" in VIEW and
       "device.eraseLocalKey()" in VIEW, "native hardware key setup, verify and erase UI")
ensure("notificationTest.requestPermission()" in VIEW and
       "notificationTest.sendLocalTest()" in VIEW, "notification is only requested after tap")
ensure("ArcherNotificationDelegate" in APP_ENTRY and
       "UIApplicationDelegateAdaptor" in APP_ENTRY,
       "iOS local foreground notification presenter is explicitly installed")
ensure("archer-local-owner-test" in NOTIFICATION_DELEGATE and
       "completionHandler([.banner, .sound])" in NOTIFICATION_DELEGATE and
       "completionHandler([])" in NOTIFICATION_DELEGATE,
       "only owner-requested local test is shown while foregrounded")
ensure("if session.signedIn" in VIEW and
       "Remote conversations: require approved private server" in VIEW,
       "new capabilities remain separate from unavailable remote chat")
CLIENT = (APP / "ArcherPrivateClient.swift").read_text()
CONNECTED = (APP / "ArcherConnectedView.swift").read_text()
DICTATION = (APP / "ArcherLocalDictation.swift").read_text()
ensure("RejectRedirects" in CLIENT and "completionHandler(nil)" in CLIENT, "token-bearing redirects rejected")
ensure("ARCHER_PRIVATE_V1" in CLIENT and "gatewayProof" in CLIENT, "each request has hardware proof")
ensure("URLSessionConfiguration.ephemeral" in CLIENT and "https://" in CLIENT, "HTTPS-only private client")
ensure("client.receipt" in CONNECTED and "ArcherPendingReceipt" in CONNECTED, "reconnect checks never resend message")
ensure("NSMicrophoneUsageDescription" in INFO and "NSSpeechRecognitionUsageDescription" in INFO,
       "microphone and speech permission prompts must be declared before iPhone access")
for requirement in (
    "import Speech", "import AVFoundation", "SFSpeechRecognizer.requestAuthorization",
    "requestRecordPermission", "supportsOnDeviceRecognition",
    "request.requiresOnDeviceRecognition = true",
    "SFSpeechAudioBufferRecognitionRequest()", "installTap(onBus:", "removeTap(onBus:",
    "func stop()", "activeRequest?.endAudio()", "recognitionTask?.cancel()",
):
    ensure(requirement in DICTATION, "explicit, on-device iPhone speech requirement: " + requirement)
ensure("URLSession" not in DICTATION and "UserDefaults" not in DICTATION and
       "AVAudioRecorder" not in DICTATION,
       "private dictation must not upload or persist raw recorded audio")
ensure("ownerDictateButton" in CONNECTED and "ownerDictationStatus" in CONNECTED and
       "dictationPrefix + recognized" in CONNECTED,
       "dictation fills editable chat text from a dedicated user button")
ensure("if next == .background || (next == .inactive && dictation.isListening)" in CONNECTED and
       ".onDisappear" in CONNECTED and "dictation.stop()" in CONNECTED,
       "dictation stops on background and navigation without cancelling normal permission sheets")
ensure("isStarting" in DICTATION and "currentStartAttempt = nil" in DICTATION and
       DICTATION.count("currentStartAttempt == attempt") >= 3 and
       "UIApplication.shared.applicationState == .active" in DICTATION,
       "background and canceled permission requests cannot start a late microphone session")
ensure("for _ in 0..<20" in DICTATION and DICTATION.count("await awaitForeground(attempt)") == 2 and
       "UIApplication.shared.applicationState != .background" in DICTATION and
       "!Task.isCancelled" in DICTATION and "Tap Dictate again when the app is active" in DICTATION,
       "permission-sheet foreground recovery is bounded, cancellable and never leaves a stale requesting state")
ensure("Cancel dictation" in CONNECTED and "!dictation.isStarting" in CONNECTED,
       "owner may cancel permission prompts and cannot auto-send during startup")
ensure("!dictation.isListening" in CONNECTED and
       "queuedRequest != nil || dictation.isListening" in CONNECTED,
       "send requires a distinct tap after dictation ends")
ensure("await dictation.start()" in CONNECTED and
       ".disabled(working || queuedRequest != nil || !auth.signedIn" in CONNECTED,
       "microphone cannot start before an authenticated and prepared app workspace")

ensure("let verifiedTasks: Int?" in CLIENT and "let totalTasks: Int?" in CLIENT and
       "let overnightSummary: String?" in CLIENT, "read-only work counts and overnight summary decode even with older gateways")
ensure("recordedReviewURL" in CLIENT and 'parts.host == "github.com"' in CLIENT and
       '"https"' in CLIENT, "review-only GitHub links require exact HTTPS origin")
ensure("ProgressView(value: Double(done), total: Double(total))" in CONNECTED and
       "item.recordedReviewURL" in CONNECTED, "iPhone work tab displays actual verified progress and review link")
ensure("let deliverableDetail: String?" in CLIENT and "let inspectionUrl: String?" in CLIENT and
       'guard status == "needs attention"' in CLIENT and "validatedGitHubPR(inspectionUrl)" in CLIENT and
       "item.recordedInspectionURL" in CONNECTED and "ownerDeliverableEvidence" in CONNECTED,
       "blocked owner work has bounded evidence and inspection-only link, without approval or merge")
ensure('DisclosureGroup("Recorded work · last 12 hours")' in CONNECTED,
       "iPhone can show recorded local overnight work with no push")
ensure(".onChange(of: scenePhase)" in CONNECTED and "await reload()" in CONNECTED and
       "ArcherPrivateClient.configuredHost != nil" in CONNECTED,
       "iPhone refreshes read-only status on foreground only after owner/device setup")
ensure("Timer.publish" not in CONNECTED and "BGTaskScheduler" not in CONNECTED,
       "iPhone must not claim unauthorized background refresh or scheduled monitoring")

ensure("REPLACE_WITH_APPROVED_PRIVATE_TS_HOST" in (APP / "Gateway.plist").read_text(), "private host is not committed")
for text in (DEVICE, NOTIFICATION):
    for forbidden in ("http://", "https://", "URLSession", "APNs", "getToken", "sendMessage",
                      "OPENAI_API_KEY", "client_secret"):
        if forbidden == "APNs" and "APNs" in NOTIFICATION:
            # The user-facing status must explicitly disclose APNs is unavailable.
            continue
        ensure(forbidden not in text, "native local-only feature must not call external services: "+forbidden)
print(f"PASS: {checks} offline iOS owner-login, Secure Enclave, notifications and scope gates")
