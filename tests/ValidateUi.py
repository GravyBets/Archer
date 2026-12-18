#!/usr/bin/env python3
"""Static smoke test for Archer's browser UI; requires only the Python standard library."""
from html.parser import HTMLParser
from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[1] / "Archer.MissionControl" / "wwwroot"
HTML = (ROOT / "index.html").read_text(encoding="utf-8")
JS = (ROOT / "js" / "app.js").read_text(encoding="utf-8")
HOME_JS = (ROOT / "js" / "archer-home.js").read_text(encoding="utf-8")
DEVELOPER_JS = (ROOT / "js" / "developer.js").read_text(encoding="utf-8")
OPERATOR_JS = (ROOT / "js" / "operator-context.js").read_text(encoding="utf-8")
SPEND_JS = (ROOT / "js" / "spending.js").read_text(encoding="utf-8")
CODING_JS = (ROOT / "js" / "coding.js").read_text(encoding="utf-8")
DEVELOPMENT_JS = (ROOT / "js" / "development-batches.js").read_text(encoding="utf-8")
COMMUNICATIONS_JS = (ROOT / "js" / "communications.js").read_text(encoding="utf-8")
INBOX_JS = (ROOT / "js" / "inbox.js").read_text(encoding="utf-8")
MOBILE_DRAFTS_JS = (ROOT / "js" / "mobile-drafts.js").read_text(encoding="utf-8")
MOBILE_SESSIONS_JS = (ROOT / "js" / "mobile-sessions.js").read_text(encoding="utf-8")
FIELD_JS = (ROOT / "js" / "orb-field.js").read_text(encoding="utf-8")
CSS = (ROOT / "css" / "app.css").read_text(encoding="utf-8")


class Inventory(HTMLParser):
    def __init__(self):
        super().__init__()
        self.ids = []
        self.views = []
        self.scripts = []

    def handle_starttag(self, tag, attrs):
        props = dict(attrs)
        if props.get("id"):
            self.ids.append(props["id"])
        if props.get("data-view"):
            self.views.append(props["data-view"])
        if tag == "script" and props.get("src"):
            self.scripts.append(props["src"])


page = Inventory()
page.feed(HTML)
assert len(page.ids) == len(set(page.ids)), "Duplicate HTML element IDs detected"

expected_views = {"today", "archer", "dashboard", "missions", "developer", "social", "settings", "operations", "inbox", "attention", "activity"}
assert expected_views == set(page.views), f"Unexpected navigation: {page.views}"
for view in expected_views:
    assert f"{view}View" in page.ids, f"Missing {view} view"
assert "archerView" in HTML and 'id="archerView" class="view archer-home"' in HTML
assert 'id="missionsView" class="view hidden"' in HTML
assert 'data-state="idle"' in HTML

required = {
    "archerPresence", "orbButton", "orbParticleField", "presenceStatus", "presenceActiveMissions",
    "presenceTasksToday", "presenceAttentionCount", "chatMessages", "chatForm",
    "homeDevelopmentPulse", "homeDevelopmentLabel", "homeDevelopmentDetail", "homeDevelopmentStatus",
    "homeDevelopmentProgress", "homeDevelopmentBar", "homeDevelopmentCount",
    "homeDevelopmentSetup", "homeDevelopmentSetupText", "homeDevelopmentReview",
    "homeDevelopmentSetupDetails", "homeDevelopmentSetupInstructions", "homeDevelopmentSetupRefresh",
    "homeDevelopmentSource", "homeDevelopmentSourceVerify", "homeDevelopmentSourceStatus", "homeDevelopmentAudit",
    "homeOwnerFeedback", "homeOwnerFeedbackCheck", "homeOwnerFeedbackStatus", "homeOwnerFeedbackBody",
    "homeOwnerRevision", "homeOwnerRevisionTests", "homeOwnerRevisionAuthorize",
    "homeMissionPulse", "homeMissionLabel", "homeMissionStatus", "homeMissionProgress",
    "homeMissionBar", "homeMissionCount",
    "chatText", "voiceInputButton", "voiceReadToggle", "voiceReplayButton", "voiceTestButton", "voiceCopyDiagnostics", "voiceDiagnosticStatus",
    "realtimeVoiceStart", "realtimeVoiceEnd", "realtimeVoiceStatus",
    "voiceStopButton", "voiceSupportNote", "voiceChoiceSelect", "voiceRateSlider", "voiceRateValue",
    "voiceHandsFreeToggle", "voiceWakeToggle", "voiceWakeIndicator", "voicePauseSlider", "voicePauseValue", "voiceEndConversation",
    "voiceAccentStatus", "missionList", "missionDetail",
    "usageMonthCost", "usageLifetimeCost", "attentionFailures", "attentionIssueCount",
    "developerRepository", "developerLoad", "developerFiles", "developerFilter",
    "developerSelectedCount", "developerPreviewButton", "developerReviewButton",
    "developerBranch", "developerTree", "developerPreview", "developerPreviewMeta", "developerStatus",
    "ownerPresenceStatus", "ownerPresenceActivity", "ownerPresencePlace",
    "ownerPresenceDuration", "ownerPresenceShareAi", "ownerPresenceSaveButton",
    "ownerPresenceClearButton", "ownerPresenceLocationButton", "ownerPresenceLocationStatus",
    "operationsMonitorList", "operationsIncidentList", "operationsAddForm",
    "operationsSiteName", "operationsSiteUrl", "operationsStatus", "operationsIncidentCount",
    "briefingHeading", "briefingRefreshButton", "briefingGeneratedAt", "briefingCopyButton",
    "briefingBody", "briefingMetricNotes", "briefingQuietStatus", "briefingAlertList",
    "briefingPreferencesForm", "briefingTimezone", "briefingHour", "briefingQuietStart",
    "briefingQuietEnd", "briefingCriticalOverride", "briefingPreferenceStatus",
    "spendStatus", "spendCounted", "spendRemaining", "spendUncertain",
    "spendPaused", "spendMonthly", "spendPerRequest", "spendSettingsForm",
    "spendSaveButton", "spendPauseIndicator",
    "codingHeading", "codingInstruction", "codingGenerateButton",
    "codingStatus", "codingProposalPreview", "codingPublishStatus",
    "codingPublishButton", "developmentBatchHeading", "developmentObjective", "projectRegistryHeading", "managedProjectSelect", "managedProjectStatus",
    "projectRegistryForm", "projectObjectiveForm", "projectMemoryForm", "projectObjectives", "projectMemories",
    "developmentPlanButton", "developmentRefreshButton", "developmentResumeAfterRestart",
    "developmentBatchStatus", "developmentBatchList",
    "communicationHeading", "communicationsProviderStatus", "communicationsDestination",
    "communicationsSmsTest", "communicationsCallTest", "communicationsTestStatus",
    "communicationsPreferencesForm", "communicationsDailySms",
    "communicationsUrgentCalls", "communicationsSaveButton",
    "communicationsSaveStatus", "communicationsAttempts", "mobileHeading",
    "mobileIngestStatus", "mobileIngestDescription",
    "inboxNavCount", "inboxTitle", "inboxFilter", "inboxTotals", "inboxItems", "inboxRefreshButton",
    "mobileDraftHeading", "mobileDraftConnection", "mobileDraftNote",
    "mobileDraftRefresh", "mobileDraftItems", "mobileDraftShareReply",
    "mobileSessionHeading", "mobileSessionSelect", "mobileSessionRefresh",
    "mobileSessionStatus", "mobileSessionMessages", "mobileSessionMore"
}
assert required.issubset(page.ids), f"Missing expected IDs: {required.difference(page.ids)}"

# Only check literal calls. Dynamically generated IDs are intentionally excluded.
literal_id_pattern = re.compile(r"(?:\$\(|\bel\()\s*'([A-Za-z][A-Za-z0-9-]+)'\s*\)")
referred_ids = set(literal_id_pattern.findall(JS + "\n" + HOME_JS + "\n" + FIELD_JS + "\n" + DEVELOPER_JS + "\n" + OPERATOR_JS + "\n" + SPEND_JS + "\n" + CODING_JS + "\n" + DEVELOPMENT_JS + "\n" + COMMUNICATIONS_JS + "\n" + INBOX_JS + "\n" + MOBILE_DRAFTS_JS + "\n" + MOBILE_SESSIONS_JS))
# Created dynamically in the mission-list empty state.
dynamic_ids = {"starterMission"}
missing = referred_ids.difference(page.ids).difference(dynamic_ids)
assert not missing, f"JavaScript references missing DOM IDs: {missing}"

assert [src.split("?")[0] for src in page.scripts[-16:]] == ["/js/mission-voice.js", "/js/app.js", "/js/archer-home.js", "/js/desktop-voice.js", "/js/realtime-voice.js", "/js/orb-field.js", "/js/developer.js", "/js/operator-context.js", "/js/spending.js", "/js/coding.js", "/js/development-batches.js", "/js/communications.js", "/js/inbox.js", "/js/mobile-drafts.js", "/js/mobile-sessions.js", "/js/business-workspace.js"]
assert "/js/desktop-voice.js?v=20261120-native1" in page.scripts
assert 'desktop-voice-status.json' in (ROOT.parent / "Services" / "ArcherDesktopVoiceStatus.cs").read_text(encoding="utf-8")
assert "Archer-Voice.ps1" in (ROOT.parents[1] / "tools" / "Start-Archer.ps1").read_text(encoding="utf-8")
NATIVE_VOICE = (ROOT.parents[1] / "tools" / "Archer-Voice.ps1").read_text(encoding="utf-8")
assert "directOwnerInput=$true" in NATIVE_VOICE, "Native wake-session must route explicit work through owner gate"
SERVER = (ROOT.parent / "Program.cs").read_text(encoding="utf-8")
CHAT = SERVER.split('app.MapPost("/api/chat"', 1)[1].split("// Dedicated local companion bridge.", 1)[0]
assert CHAT.index("ConversationAssignments.LooksLikeAssignment") < CHAT.index("if (!ai.IsConfigured) return MissingApiKey();"), "Local commands must not require a chat API key"
assert "ConversationOperatorControls.IsRequest(message)" in SERVER, "Owner project controls must use deterministic local routing"
assert "ConversationOperatorControls.Answer(state, message, ai.IsConfigured" in SERVER, "Owner status and pause must use verified saved state"
assert "ConversationOperatorControls.Answer(s, message, ai.IsConfigured" in SERVER, "Authenticated phone bridge must have same safe owner controls"
assert "ConversationOperatorControls.SetPaused(s, p, request.Paused)" in SERVER, "Voice and Developer pause share one revocation policy"

assert "!System.Net.IPAddress.IsLoopback(peer)" in SERVER, "Owner actions must only originate from a loopback peer"
assert 'context.Request.Headers.ContainsKey("X-Forwarded-For")' in SERVER, "Forwarded requests must not bypass local owner scope"

assert "/js/archer-home.js?v=20261122-half-second-pause1" in page.scripts
assert "no-store, max-age=0" in (ROOT.parent / "Program.cs").read_text(encoding="utf-8")
assert "/api/mobile/sessions" in MOBILE_SESSIONS_JS
assert "/api/mobile/session-history" in MOBILE_SESSIONS_JS
assert "textContent" in MOBILE_SESSIONS_JS
assert "api('/api/chat'" not in MOBILE_SESSIONS_JS
assert "/api/mobile/conversation-preview" in MOBILE_DRAFTS_JS
assert "/api/mobile/reply-publish" in MOBILE_DRAFTS_JS
assert "window.confirm(" in MOBILE_DRAFTS_JS
assert "window.ArcherMobileDrafts?.chatCompleted(mobileSource)" in JS
assert "pendingShare" in MOBILE_DRAFTS_JS
assert "composer.value = message.content" in MOBILE_DRAFTS_JS
assert "api('/api/chat'" not in MOBILE_DRAFTS_JS
assert 'api("/api/chat"' not in MOBILE_DRAFTS_JS
assert "fetch('/api/chat'" not in MOBILE_DRAFTS_JS
assert 'fetch("/api/chat"' not in MOBILE_DRAFTS_JS
assert "/api/inbox" in INBOX_JS
assert "acknowledge" in INBOX_JS
assert "textContent" in INBOX_JS
assert "/api/communications" in COMMUNICATIONS_JS
assert "/api/mobile/capabilities" in COMMUNICATIONS_JS
assert "window.confirm(" in COMMUNICATIONS_JS
assert "/api/development/code-proposals" in CODING_JS
assert "window.confirm(" in CODING_JS
assert "publish" in CODING_JS
assert "/api/development/batches" in DEVELOPMENT_JS
assert "/api/projects" in DEVELOPMENT_JS
assert "projectId: p.id" in DEVELOPMENT_JS
assert "window.confirm(" in DEVELOPMENT_JS
assert "textContent" in DEVELOPMENT_JS and "innerHTML" not in DEVELOPMENT_JS
assert "/api/spending" in SPEND_JS
assert '/api/spending/funding' in SPEND_JS
for field in ("fundingOverallCeiling", "overallCostStatus"):
    assert field in page.ids and field in SPEND_JS
assert "overallCostCeilingUsd" in SPEND_JS and "overallCommittedUsd" in SPEND_JS and "overallRemainingUsd" in SPEND_JS
assert "/api/presence" in OPERATOR_JS
assert "/api/operations" in OPERATOR_JS
assert "/api/briefing" in OPERATOR_JS
assert "/api/briefing/preferences" in OPERATOR_JS
assert "briefingText" in OPERATOR_JS
assert "getCurrentPosition(" in OPERATOR_JS
assert "watchPosition(" not in OPERATOR_JS
assert "/api/development/repository" in DEVELOPER_JS
assert "/api/development/preview" in DEVELOPER_JS
assert "SOURCE FILES:" in DEVELOPER_JS
assert "showModal()" in DEVELOPER_JS
assert "showView('archer');" in JS
assert "window.ArcherPresence?.update(appState.data)" in JS
assert "window.ArcherPresence?.reply(result.answer)" in JS
assert (ROOT / "js" / "mission-voice.js").is_file()
VOICE_BRIDGE_JS = (ROOT / "js" / "mission-voice.js").read_text(encoding="utf-8")
assert "window.confirm(" in VOICE_BRIDGE_JS
assert "/api/missions" in VOICE_BRIDGE_JS and "/api/voice/mission-list" in VOICE_BRIDGE_JS
assert "/api/state" not in VOICE_BRIDGE_JS
assert "headers: {'Content-Type': 'application/json'}" in VOICE_BRIDGE_JS
assert "/run" not in VOICE_BRIDGE_JS and "/plan" not in VOICE_BRIDGE_JS
assert "ArcherVoiceMissions?.parse?.(message)" in JS
assert "window.ArcherVoiceMissions.propose(" in JS
assert "list_local_missions" in (ROOT.parent / "Services" / "RealtimeVoiceCoordinator.cs").read_text(encoding="utf-8")
assert "propose_local_mission" in (ROOT.parent / "Services" / "RealtimeVoiceCoordinator.cs").read_text(encoding="utf-8")
assert (ROOT / "js" / "realtime-voice.js").is_file()
REALTIME_JS = (ROOT / "js" / "realtime-voice.js").read_text(encoding="utf-8")
assert "getUserMedia" in REALTIME_JS and "RTCPeerConnection" in REALTIME_JS
assert "Start realtime conversation" in HTML
assert "window.confirm(" in REALTIME_JS
assert "stopSession(" in REALTIME_JS
assert "getTracks().forEach(track => track.stop())" in REALTIME_JS
assert "document.addEventListener('visibilitychange'" in REALTIME_JS
assert "/api/realtime-voice/call" in REALTIME_JS
assert "const SESSION_LIMIT_MS = 4 * 60 * 1000" in REALTIME_JS
assert "Authorization:" not in REALTIME_JS and "Bearer " not in REALTIME_JS

# Guard the server's SDP gate against accidentally comparing literal
# backslash-r/backslash-n text instead of WebRTC's real CRLF/LF line endings.
# This previously made every legitimate browser offer fail before the API call.
REALTIME_COORDINATOR = (ROOT.parent / "Services" / "RealtimeVoiceCoordinator.cs").read_text(encoding="utf-8")
for expected_sdp_literal in (
    r'offer.StartsWith("v=0\r\n"',
    r'offer.StartsWith("v=0\n"',
    r'offer.Contains("\nm=audio "',
    r'offer.Contains("\r\nm=audio "',
    r'body.StartsWith("v=0\r\n"',
    r'body.StartsWith("v=0\n"',
):
    assert expected_sdp_literal in REALTIME_COORDINATOR, (
        f"Expected real SDP line ending validator missing: {expected_sdp_literal}"
    )
for invalid_sdp_literal in (
    r'"v=0\\r\\n"', r'"v=0\\n"', r'"\\nm=audio "', r'"\\r\\nm=audio "'
):
    assert invalid_sdp_literal not in REALTIME_COORDINATOR, (
        f"SDP validator wrongly matches a literal backslash sequence: {invalid_sdp_literal}"
    )

assert "SpeechRecognitionCtor" in HOME_JS
assert "speechSynthesis" in HOME_JS
assert "prefers-reduced-motion" in CSS
assert "prefers-reduced-motion" in FIELD_JS
assert "requestAnimationFrame" in FIELD_JS
assert "IntersectionObserver" in FIELD_JS
assert "visibilitychange" in FIELD_JS
assert "getContext" in FIELD_JS
assert "pointer-events:none" in CSS
assert '[data-state="listening"]' in CSS
assert '[data-state="thinking"]' in CSS
assert '[data-state="speaking"]' in CSS

print(f"PASS: {len(page.ids)} unique IDs, all literal JS element references and presence states")

assert "getVoices()" in HOME_JS
assert "voicePicker.addEventListener" in HOME_JS
assert "archer.voice.rate" in HOME_JS
assert "utterance.rate = Math.min(1.65, Math.max(0.80" in HOME_JS
assert 'id="voiceRateSlider"' in HTML
assert 'value="1.25"' in HTML
assert 'id="voiceRateValue"' in HTML
assert 'id="voiceHandsFreeToggle"' in HTML
assert 'id="voiceWakeToggle"' in HTML
assert 'id="voiceWakeIndicator"' in HTML
assert "'Awake · talk normally'" in HOME_JS
assert "'Standby · say “Hey Archer”'" in HOME_JS
assert "'Microphone starting / reconnecting'" in HOME_JS
assert "recognition.maxAlternatives = 3" in HOME_JS
assert 'Say “Hey Archer” to wake' in HTML and 'id="voiceAutoStandbyToggle"' in HTML
assert "desktopVoice?.running" in HOME_JS
assert "mic.hidden = nativeActive" in HOME_JS
assert "setDesktopVoiceStatus" in HOME_JS
assert 'WAKE_IDLE_MS = 2 * 60 * 1000' in HOME_JS
assert 'wakeConversationActive' in HOME_JS
assert 'resetWakeInactivityTimer()' in HOME_JS
assert 'id="voicePauseSlider"' in HTML
assert 'min="0.5" max="30" step="0.5" value="1.5"' in HTML
assert '<details class="archer-voice-more">' in HTML
assert '<details class="archer-extra-tools">' in HTML
assert HTML.index('class="archer-voice-more"') < HTML.index('class="realtime-voice-box"')
assert 'archer.voice.wake' in HOME_JS
assert 'Hey Archer' in HTML
assert 'Math.max(0.5, raw)' in HOME_JS
assert 'Math.round(Math.min(30' in HOME_JS
assert '/api/desktop-voice/preferences' in HOME_JS
assert 'ArcherDesktopVoicePreferences.Valid(request.PauseSeconds)' in SERVER
assert 'Refresh-QuietSeconds' in NATIVE_VOICE
assert 'Get-Event -SourceIdentifier' in NATIVE_VOICE
assert 'class="archer-home-primary"' in HTML
assert 'class="archer-presence-column"' in HTML
def pane(name):
    return re.split(r'<section id="[A-Za-z]+View"', HTML.split(f'id="{name}View"', 1)[1], maxsplit=1)[0]

assert 'id="chatMessages"' in pane("archer")
assert 'id="homeDevelopmentPulse"' in pane("developer")
assert 'id="homeMissionPulse"' in pane("missions")
assert 'id="businessCashForm"' in pane("dashboard")
assert 'id="developmentRulesForm"' in pane("developer")
assert 'id="socialAccountForm"' in pane("social")
assert 'id="voiceHandsFreeToggle"' in pane("settings")
for moved in ("homeDevelopmentPulse", "homeMissionPulse", "presenceActiveMissions", "voiceHandsFreeToggle"):
    assert f'id="{moved}"' not in pane("archer"), f"{moved} should not clutter conversation"
BUSINESS_JS = (ROOT / "js" / "business-workspace.js").read_text(encoding="utf-8")
business_ids = set(re.findall(r"(?:el|put)\('([A-Za-z][A-Za-z0-9-]+)'", BUSINESS_JS))
assert business_ids.issubset(page.ids), f"Missing workspace IDs: {business_ids.difference(page.ids)}"
for path in ("/api/business/cash", "/api/business/development", "/api/business/social/accounts", "/api/business/social/budget"):
    assert path in BUSINESS_JS and path in SERVER
assert "window.open(safe," in BUSINESS_JS and "noopener,noreferrer" in BUSINESS_JS
assert "addReferenceButtons" in JS and "tryPresentationCommand(message)" in JS
assert 'renderDevelopmentPulse(appState.data)' in JS, "Development pane must render persisted coding progress"
assert "renderMissionProgress(missions)" in JS, "Active research missions have actual progress"
assert "paintWorkProgress(" in JS, "Progress comes from task counts"
assert "trustedReviewUrl(" in JS and "github\\.com" in JS, "Review links are limited to trusted PR locations"
assert 'id="homeDevelopmentProgress"' in HTML and 'id="homeMissionProgress"' in HTML
assert 'id="homeDevelopmentReview"' in HTML and 'rel="noopener noreferrer"' in HTML
assert "setup = ProjectSetupReadiness.Evaluate(p, ai.IsConfigured)" in SERVER, "Readiness comes from server facts"
assert 'id="homeDevelopmentSetupDetails"' in HTML and 'id="homeDevelopmentSetupRefresh"' in HTML
assert "developmentSetupInstruction(" in JS and "homeDevelopmentSetupInstructions').textContent" in JS, "Actionable setup must render as inert text"
assert "const projects = await api('/api/projects')" in JS and "No work was started." in JS, "Setup refresh must read only"
assert "Add repository to GitHub write allowlist" in JS and "ARCHER_GITHUB_WRITE_REPOS" in JS
assert "ARCHER_REPO_" in JS and "_READ_TOKEN" in JS and "_WRITE_TOKEN" in JS, "Owner sees exact scoped credential variable names"
assert 'id="homeDevelopmentSourceVerify"' in HTML and 'Verify GitHub source' in HTML
assert "app.MapGet(\"/api/projects/{id:guid}/verify-source\"" in SERVER, "Read-only source preflight exists"
source_route = SERVER.split('app.MapGet("/api/projects/{id:guid}/verify-source"',1)[1].split('app.MapPost("/api/projects"',1)[0]
assert "LocalDevelopmentRequest(context)" in source_route, "GitHub source preflight must be owner-local"
assert "fresh: true" in source_route and "ProjectPolicy.Eligible(project" in source_route, "Report exact default-branch inventory and configured source roots"
assert "ci.ReadyAsync(project, ct)" in source_route, "Check independent workflow activation, not arbitrary generated tests"
assert "PlanDevelopmentAsync" not in source_route and "ArmAsync" not in source_route and "GitHubDraftPrPublisher" not in source_route, "Preflight must not spend, write or enable coding"
assert "api('/api/projects/' + project.id + '/verify-source')" in JS, "Source check starts only after owner button click"
assert "app.MapGet(\"/api/projects/{id:guid}/batches/{batchId:guid}/owner-feedback\"" in SERVER, "Owner feedback is a read-only, exact batch route"
review_route = SERVER.split('app.MapGet("/api/projects/{id:guid}/batches/{batchId:guid}/owner-feedback"',1)[1].split('app.MapPost("/api/projects"',1)[0]
assert "LocalDevelopmentRequest(context)" in review_route, "Review inbox must be loopback-owner only"
assert "PlanDevelopmentAsync" not in review_route and "ArmAsync" not in review_route and "PublishWorkspaceAsync" not in review_route, "Review check never triggers paid work or PR writes"
assert "homeOwnerFeedbackCheck" in JS and "owner-feedback" in JS and "homeOwnerFeedbackBody').textContent" in JS, "Owner feedback must be read-only and rendered as text"
assert 'id="homeOwnerRevisionTests"' in HTML and 'id="homeOwnerRevisionAuthorize"' in HTML, "Review revision requires separate owner opt-in"
assert 'app.MapPost("/api/projects/{id:guid}/batches/{batchId:guid}/authorize-owner-revision"' in SERVER, "Owner review approval route must be exact-project/PR scoped"
revision_route = SERVER.split('app.MapPost("/api/projects/{id:guid}/batches/{batchId:guid}/authorize-owner-revision"',1)[1].split('app.MapPost("/api/projects"',1)[0]
assert "LocalDevelopmentRequest(context)" in revision_route and "request.Confirm" in revision_route and "request.AllowAdditiveRegressionTest" in revision_route, "Review authorization must be deliberate and owner-local"
assert "ci.InspectAsync(project, published, ct, requireDraft: true)" in revision_route and "feedback.LatestAsync(project, batch, ct)" in revision_route, "Approval must revalidate real owner comment, draft head and CI"
assert "OwnerDraftRevisionPolicy.TryAuthorize" in revision_route and "PublishWorkspaceAsync" not in revision_route, "Approval only queues bounded work; worker owns source publication"
WORKER = (ROOT.parent / "Services" / "GeoShiftDevelopmentWorker.cs").read_text(encoding="utf-8")
AI = (ROOT.parent / "Services" / "ArcherAiService.cs").read_text(encoding="utf-8")
MODELS = (ROOT.parent / "Domain" / "Models.cs").read_text(encoding="utf-8")
assert "DevelopmentDeliverableGate.Check(" in WORKER, "CI completion checks owner deliverable artifacts"
assert 'b.DeliverableStatus = !audit.EvidencePresent' in WORKER and '"Missing evidence"' in WORKER, "Deliverable readiness comes from evidence, not only green CI"
assert "DevelopmentBatchPolicy.CompleteCi(b, t, \"Blocked\"" in WORKER, "Missing requested artifacts fail closed without another paid attempt"
assert "DeliverableStatus" in MODELS, "Persisted state contains the audit outcome"
POLICY = (ROOT.parent / "Services" / "ProjectPolicy.cs").read_text(encoding="utf-8")
planning_outcome = POLICY.split("public static ProjectPlanDraft ValidatePlanningOutcome(", 1)[1].split("public static bool SameInitialPlanningClaim(", 1)[0]
assert "ProjectPolicy.ValidatePlanningOutcome(" in AI and "DevelopmentDeliverableGate.RequirePlannedEvidence(" in planning_outcome, "Planning rejects omitted explicit regression work through the shared outcome validator"
assert "homeDevelopmentAudit" in JS and "deliverableStatus === 'Missing evidence'" in JS, "Home UI displays missing deliverables distinctly"

assert "allowAdditiveRegressionTest: true" in JS and "expectedHeadSha: approval.headSha" in JS, "Browser must send explicit test scope and immutable expected head"





assert "developmentNeedsRefresh(appState.data)" in JS, "Active coding assignments should auto-refresh from read-only state"
assert "api('/api/state').then(data => { appState.data = data; render(); })" in JS, "Live coding progress must not invoke an AI model or mutate work"

# Orb and chat stay vertically ordered in one centered column on desktop.
assert "grid-template-columns:minmax(0,1fr);" in CSS.split("/* v1.17", 1)[1].split(".archer-home-primary .archer-presence-column", 1)[0]
assert HTML.index('class="archer-presence-column"') < HTML.index('class="panel archer-conversation"')
assert "max-width:1120px;" in CSS.split("/* v1.17", 1)[1]
assert "dataset.layout = appState.data.homeLayout" in JS
assert '#archerView[data-layout="split"] .archer-home-primary' in CSS
assert 'ConversationHomeLayout.IsLocallyHandled(message)' in (ROOT.parent / "Program.cs").read_text(encoding="utf-8")
assert 'ConversationHomeLayout.Answer(state, message)' in (ROOT.parent / "Program.cs").read_text(encoding="utf-8")
assert 'public string HomeLayout { get; set; } = "centered";' in (ROOT.parent / "Domain" / "Models.cs").read_text(encoding="utf-8")


assert 'id="voicePauseValue"' in HTML
assert 'id="voiceEndConversation"' in HTML
assert "voiceSessionActive = handsFreeToggle.checked" in HOME_JS
assert "recognition.continuous = voiceSessionActive" in HOME_JS
assert "recognitionRestarts >= 200" in HOME_JS  # still bounded; supports long hotword standby
assert "sendAfterRecognitionEnd = true" in HOME_JS
assert "el('chatForm').requestSubmit()" in HOME_JS
assert "window.ArcherPresence?.prepareSend?.()" in JS
assert "JSON.stringify({ message, voiceMode, directOwnerInput: !mobileSource })" in JS
assert "document.addEventListener('visibilitychange'" in HOME_JS

assert "en-gb" in HOME_JS.lower()

# Owner experience: common work should not require opening advanced tools.
assert HTML.index('id="ownerSpending"') < HTML.index('id="usageDetails"')
assert HTML.index('id="spendSaveButton"') < HTML.index('id="cashRecords"')
dev = pane("developer")
assert dev.index('id="managedProjectSelect"') < dev.index('id="projectObjectiveText"') < dev.index('id="developmentBatchList"')
assert dev.index('id="projectObjectives"') < dev.index('id="manualPlanDetails"') < dev.index('id="developmentSettings"')
assert 'id="projectRecovery"' in dev
assert "recoveryList.append(recovery)" in DEVELOPMENT_JS
assert 'Full objective' in DEVELOPMENT_JS, "Do not discard the owner's actual requested scope"
for target in re.findall(r'data-scroll-to="([^"]+)"', HTML):
    assert target in page.ids, f"Broken quick link: {target}"
assert "function scrollToOwnerSection" in JS
assert "sprint.researchMissionId" in JS and "sprint.projectId" in JS
assert "link.setAttribute('aria-current', 'page')" in JS
assert "then(refreshOwnerNumbers)" in JS and "renderUsage(await api('/api/usage')" in JS
OWNER_CSS = (ROOT / "css" / "business-workspace.css").read_text(encoding="utf-8")
assert ".workspace-form input[type=checkbox]" in OWNER_CSS
assert "#fundingForm .voice-toggle" in OWNER_CSS
assert ".view .archer-work-pulse" in CSS
print("PASS: owner navigation, visible assignments, budget placement and read-only refresh checks")

nav=HTML.split('<nav class="nav"',1)[1].split('</nav>',1)[0]
primary=nav.split('<details class="nav-more"',1)[0]
assert re.findall(r'data-view="([^"]+)"',primary)==['today','archer','developer','inbox','dashboard','settings']
assert 'data-go-view="missions">Research</button>' in HTML and 'data-go-view="developer">Development</button>' in HTML
assert 'ownerNextButton' in page.ids and 'renderOwnerNext(appState.data)' in JS
print("PASS: Six primary destinations, reachable advanced tools and next-action shortcut")


assert all(x in page.ids for x in ("todayView","todayContent","todayAction","todayDecisions","todayActive","todayBacklog"))
assert "api('/api/today')" in JS and "function renderToday(d)" in JS
assert 'app.MapGet("/api/today"' in SERVER and 'app.MapPost("/api/today"' not in SERVER
assert "todayLoading" in JS and "45000" in JS
print("PASS: Owner Today overview is read only and preserves ordinary conversation navigation")
