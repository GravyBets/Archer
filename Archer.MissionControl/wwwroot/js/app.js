'use strict';

const $ = (id) => document.getElementById(id);
const appState = { data: { missions: [], activity: [], conversation: [] }, projectReadiness: [], selectedMissionId: null, busy: false, configured: false, routing: null };

function escapeHtml(value) {
  return String(value ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}
function humanDate(value) { return value ? new Date(value).toLocaleString() : '—'; }
function setBusy(value) {
  appState.busy = value;
  document.querySelectorAll('button').forEach(button => {
    if (button.closest('.nav') || button.id === 'cancelMission' || button.dataset.allowBusy === 'true') return;
    if (value) {
      // Preserve browser-feature-disabled controls (e.g. unsupported microphones).
      button.dataset.wasDisabled = button.disabled ? 'true' : 'false';
      button.disabled = true;
    } else if (button.dataset.wasDisabled !== undefined) {
      button.disabled = button.dataset.wasDisabled === 'true';
      delete button.dataset.wasDisabled;
    }
  });
  // Some mission buttons are recreated during a refresh while busy. Rebuild
  // them after completion so they are not left artificially disabled.
  if (!value) render();
}
function notice(message, isError = false) {
  const target = $('notice');
  target.textContent = message;
  target.className = 'notice' + (isError ? ' error' : '');
  window.clearTimeout(notice.timer);
  notice.timer = window.setTimeout(() => target.classList.add('hidden'), 8500);
}
async function api(route, options = {}) {
  const res = await fetch(route, { ...options, headers: { 'Content-Type': 'application/json', ...options.headers } });
  let body;
  try { body = await res.json(); } catch { body = {}; }
  if (!res.ok) throw new Error(body.error || body.detail || `Request failed (HTTP ${res.status})`);
  return body;
}
async function refresh() {
  const [data, config, usage, projectReadiness] = await Promise.all([api('/api/state'), api('/api/config'), api('/api/usage'), api('/api/projects')]);
  appState.projectReadiness = Array.isArray(projectReadiness) ? projectReadiness : [];
  appState.data = data;
  appState.configured = config.configured;
  appState.routing = config.routing;
  $('statApi').textContent = config.configured ? 'KEY SET' : 'NO KEY';
  $('statApi').className = 'connection-state ' + (config.configured ? 'online' : 'offline');
  $('modelLabel').textContent = config.configured ? (config.routing?.mode === 'adaptive' ? 'Adaptive model routing' : config.model) : 'API key needed';
  $('connectionLabel').textContent = config.configured ? 'AI key present · unverified' : 'Local server online · AI not set up';
  const missions = data.missions;
  if (!appState.selectedMissionId && missions.length) appState.selectedMissionId = missions[0].id;
  if (appState.selectedMissionId && !missions.some(m => m.id === appState.selectedMissionId)) appState.selectedMissionId = missions[0]?.id ?? null;
  render();
  renderUsage(usage, config.routing);
  window.SpendingDashboard?.refresh();
}

function formatUsd(value) {
  if (value === null || value === undefined || !Number.isFinite(Number(value))) return 'Not priced';
  const n = Number(value);
  return '$' + n.toFixed(n > 0 && n < 0.001 ? 6 : 4);
}

function renderUsage(usage, routing) {
  const month = usage.month || {};
  const lifetime = usage.lifetime || {};
  const fmt = new Intl.NumberFormat();
  $('usageMonthCost').textContent = formatUsd(month.estimatedCostUsd || 0);
  $('usageLifetimeCost').textContent = formatUsd(lifetime.estimatedCostUsd || 0);
  const tokens = (month.inputTokens || 0) + (month.outputTokens || 0);
  $('usageMonthTokens').textContent = fmt.format(tokens);
  $('usageTokenDetail').textContent = fmt.format(month.inputTokens || 0) + ' in · ' + fmt.format(month.outputTokens || 0) + ' out';
  $('usageRequests').textContent = fmt.format(month.requests || 0);
  $('usageRequestDetail').textContent = fmt.format(month.webSearchCalls || 0) + ' web searches this month';
  $('usageModelMode').textContent = routing?.mode === 'adaptive'
    ? 'Adaptive · ' + [routing.chat, routing.research, routing.codeReview].filter(Boolean).join(' / ')
    : 'Fixed · ' + (routing?.chat || 'unknown');

  const models = usage.models || [];
  $('usageModelBreakdown').innerHTML = models.length
    ? models.map(m => '<div class="usage-model-row"><div><strong>' + escapeHtml(m.model) +
        '</strong><small>' + fmt.format(m.requests) + ' requests · ' + fmt.format(m.tokens) +
        ' tokens</small></div><strong>' + escapeHtml(formatUsd(m.estimatedCostUsd)) +
        (m.unpricedRequests ? ' + unknown' : '') + '</strong></div>').join('')
    : '<p class="usage-empty">No API usage recorded this UTC month.</p>';

  const recent = usage.recent || [];
  $('usageRecentRows').innerHTML = recent.length
    ? recent.map(item => '<tr><td>' + escapeHtml(item.operation) +
        '<small>' + escapeHtml(humanDate(item.recordedAtUtc)) +
        (item.status !== 'completed' ? ' · ' + escapeHtml(item.status) : '') +
        '</small></td><td>' + escapeHtml(item.model) + '</td><td>' +
        fmt.format((item.inputTokens || 0) + (item.outputTokens || 0)) +
        '<small>' + fmt.format(item.webSearchCalls || 0) + ' search calls</small></td><td>' +
        escapeHtml(formatUsd(item.estimatedCostUsd)) + '</td></tr>').join('')
    : '<tr><td colspan="4">No API usage recorded yet.</td></tr>';

  const unpriced = lifetime.unpricedRequests || 0;
  $('usageDisclaimer').textContent =
    'Local estimate using API-reported tokens and observed web-search calls; not your OpenAI invoice. ' +
    'Pricing snapshot: ' + (usage.priceReferenceDate || 'unknown') +
    '. Previous requests are not included. ' +
    (unpriced ? unpriced + ' unpriced request(s) excluded from estimates. ' : '') +
    'Special pricing and charges without usage data may not appear.';
}
// Deterministic read-only owner summary; never mistake a queued draft for
// merged code, or claim an AI worker is running unless task state shows it.
// Repository links must come from an expected PR in the registered project.
// Never render a user-supplied URL without checking origin, path and PR number.
function trustedReviewUrl(repository, batch) {
  if (!/^[A-Za-z0-9-]{1,39}\/[A-Za-z0-9_.-]{1,100}$/.test(String(repository || '')))
    return null;
  const number = Number(batch?.workspacePullRequestNumber);
  const lastProposal = (batch?.tasks || []).map(t => t.proposal).filter(Boolean).at(-1);
  const raw = lastProposal?.pullRequestUrl;
  if (typeof raw === 'string') {
    const match = raw.match(/^https:\/\/github\.com\/([A-Za-z0-9-]{1,39})\/([A-Za-z0-9_.-]{1,100})\/pull\/([1-9][0-9]*)$/);
    if (match && (match[1] + '/' + match[2]).toLowerCase() === repository.toLowerCase())
      return raw;
  }
  if (Number.isSafeInteger(number) && number > 0)
    return 'https://github.com/' + repository + '/pull/' + number;
  return null;
}
function paintWorkProgress(prefix, completed, total, active, planning = false, unit = 'verified') {
  const root = $(prefix + 'Progress');
  const bar = $(prefix + 'Bar');
  const count = $(prefix + 'Count');
  const hasTasks = Number.isInteger(total) && total > 0;
  const progressVisible = Boolean(active || planning || hasTasks);
  root.hidden = !progressVisible;
  root.dataset.mode = hasTasks ? 'determinate' : (active || planning ? 'indeterminate' : 'idle');
  const done = hasTasks ? Math.max(0, Math.min(total, completed || 0)) : 0;
  bar.style.width = hasTasks ? Math.round(done * 100 / total) + '%' : '0%';
  count.textContent = hasTasks ? done + ' of ' + total + ' tasks ' + unit : (active || planning ? 'Work in progress · tasks not yet known' : '');
  // Only expose a numeric meter when actual task counts are available.
  if (hasTasks) {
    root.setAttribute('role', 'progressbar');
    root.setAttribute('aria-valuemin', '0');
    root.setAttribute('aria-valuemax', String(total));
    root.setAttribute('aria-valuenow', String(done));
    root.setAttribute('aria-valuetext', count.textContent);
  } else {
    root.setAttribute('role', 'status');
    root.removeAttribute('aria-valuenow');
    root.removeAttribute('aria-valuemax');
    root.removeAttribute('aria-valuemin');
    root.removeAttribute('aria-valuetext');
  }
}
function activeMissionProgress(missions) {
  return (Array.isArray(missions) ? missions : []).filter(m =>
    m.status === 'Running' || m.autoRunEnabled ||
    (m.tasks || []).some(t => t.status === 'Running')).sort((a,b) =>
      (Date.parse(b.updatedAtUtc || '') || 0) - (Date.parse(a.updatedAtUtc || '') || 0))[0] || null;
}
function renderMissionProgress(missions) {
  const mission = activeMissionProgress(missions);
  const root = $('homeMissionPulse');
  root.hidden = !mission;
  if (!mission) return;
  $('homeMissionLabel').textContent = mission.title || 'Active mission';
  $('homeMissionStatus').textContent = mission.status === 'Running' ? 'WORKING' : 'AUTO-RUN ON';
  const tasks = Array.isArray(mission.tasks) ? mission.tasks : [];
  const completed = tasks.filter(t => t.status === 'Completed').length;
  const total = tasks.length;
  paintWorkProgress('homeMission', completed, total, true, false, 'complete');
  $('homeMissionCount').textContent = total
    ? completed + ' of ' + total + ' mission steps complete'
    : 'Planning mission · steps not yet known';
}

function developmentPulseEntries(data) {
  const projects = Array.isArray(data?.projects) ? data.projects : [];
  const batches = Array.isArray(data?.developmentBatches) ? data.developmentBatches : [];
  const entries = projects.flatMap(project =>
    (Array.isArray(project.objectives) ? project.objectives : []).map(objective => {
      const related = batches.filter(b => b.projectId === project.id && b.objectiveId === objective.id);
      const batch = related.at(-1);
      const states = (Array.isArray(batch?.tasks) ? batch.tasks : []).map(t => t.status);
      let status = 'Saved, not started', tone = 'idle';
      if (objective.acceptedAtUtc) { status = 'Accepted'; tone = 'done'; }
      else if (batch?.deliverableStatus === 'Missing evidence') {
        status = 'Requested deliverables need attention'; tone = 'alert';
      } else if (states.includes('Blocked') || objective.planningState === 'Blocked') {
        status = 'Needs attention'; tone = 'alert';
      } else if (states.includes('Testing')) {
        status = 'Checking code'; tone = 'active';
      } else if (states.some(s => s === 'Editing' || s === 'Publishing')) {
        status = 'Writing code'; tone = 'active';
      } else if (objective.continuous && objective.planningState === 'Reassessment queued') {
        status = 'Owner revision queued'; tone = 'queued';
      } else if (objective.continuous && objective.planningState === 'Planning') {
        status = 'Planning owner revision'; tone = 'active';
      } else if (states.length && states.every(s => s === 'Verified')) {
        status = batch?.deliverableStatus === 'Evidence checked'
          ? 'CI passed · draft ready for owner review'
          : batch?.deliverableStatus === 'Metadata pending'
          ? 'CI passed · checking PR description'
          : 'CI passed · deliverables not audited';
        tone = batch?.deliverableStatus === 'Metadata pending' ? 'active' : 'ready';
      } else if (batch?.armed) {
        status = 'Queued for coding'; tone = 'queued';
      } else if (batch) {
        status = 'Awaiting authorization'; tone = 'queued';
      } else if (objective.planningState === 'Planning') {
        status = 'Planning'; tone = 'active';
      } else if (objective.planningState === 'Delegated') {
        status = 'Queued for planning'; tone = 'queued';
      }
      if (project.paused && tone !== 'done' && tone !== 'ready') {
        status = 'Project paused'; tone = 'idle';
      }
      return {
        project: String(project.name || 'Project'), projectId: project.id,
        description: String(objective.description || ''),
        status, tone, accepted: Boolean(objective.acceptedAtUtc),
        created: Date.parse(objective.createdAtUtc || '') || 0,
        batch, repository: String(project.repository || ''),
        completed: states.filter(s => s === 'Verified').length, total: states.length,
        planning: objective.planningState === 'Planning',
        auditStatus: String(batch?.deliverableStatus || 'Not assessed'),
        auditDetail: String(batch?.deliverableDetail || ''),
        reviewUrl: states.length && (states.every(s => s === 'Verified') ||
          batch?.deliverableStatus === 'Missing evidence')
          ? trustedReviewUrl(project.repository, batch) : null,
        revisionEligible: states.length > 0 && states.every(s => s === 'Verified') && !batch?.armed
      };
    }));
  // Show the latest open assignment. If everything is accepted, retain the
  // most recent completed item rather than falsely claiming there is work.
  // Actual in-flight development outranks newer but inactive requests.
  entries.sort((a,b) => Number(b.tone === 'active') - Number(a.tone === 'active') ||
    Number(a.accepted) - Number(b.accepted) || b.created - a.created);
  return entries;
}
function latestDevelopmentPulse(data) {
  return developmentPulseEntries(data)[0] || null;
}
// One useful, read-only next step. Ignore historical duplicate failures only
// when a newer identical objective for the same project has verified evidence.
function ownerNextStep(data) {
  const entries = developmentPulseEntries(data);
  const recent = entries.filter(e => !(e.tone === 'alert' && entries.some(other =>
    other.projectId === e.projectId && other.description === e.description &&
    other.created > e.created && other.auditStatus === 'Evidence checked' &&
    (other.tone === 'ready' || other.tone === 'done'))));
  const draft = recent.find(e => e.tone === 'ready');
  if (draft) return {title: 'Work ready for review', detail: draft.project + ' · ' + draft.status,
    button: 'Review work', view:'developer', projectId:draft.projectId, target:'developmentWork'};
  const blocked = recent.find(e => e.tone === 'alert');
  if (blocked) return {title: 'An assignment needs attention', detail: blocked.project + ' · ' + blocked.status,
    button:'See issue', view:'developer', projectId:blocked.projectId, target:'developmentWork'};
  const failed = (data.missions || []).find(m => (m.tasks || []).some(t => t.status === 'Failed'));
  if (failed) return {title:'Research needs attention',detail:failed.title || 'A research step failed.',
    button:'See issue',view:'missions',missionId:failed.id,target:'missionDetail'};
  const active = recent.find(e => e.tone === 'active' || (e.tone === 'queued' && e.status !== 'Awaiting authorization'));
  if (active) return {title:active.tone === 'active' ? 'Archer is working' : 'Work queued',detail:active.project + ' · ' + active.status,
    button:'Check progress',view:'developer',projectId:active.projectId,target:'developmentWork'};
  const mission = activeMissionProgress(data.missions);
  if (mission) return {title:mission.status === 'Running' || (mission.tasks || []).some(t => t.status === 'Running') ? 'Research in progress' : 'Research queued',detail:mission.title || 'Active mission',
    button:'Check progress',view:'missions',missionId:mission.id,target:'missionDetail'};
  const approval = recent.find(e => e.status === 'Awaiting authorization');
  if (approval) return {title:'Work awaiting approval',detail:approval.project + ' · No execution authorized.',
    button:'Review assignment',view:'developer',projectId:approval.projectId,target:'developmentWork'};
  return {title:'No active work shown',detail:'Give Archer a direction in the conversation or create an assignment.',
    button:'View work',view:'developer',target:'projectObjectiveText'};
}
function renderOwnerNext(data) {
  const next = ownerNextStep(data);
  $('ownerNextTitle').textContent = next.title;
  $('ownerNextDetail').textContent = next.detail;
  const button = $('ownerNextButton');
  button.textContent = next.button;
  button.dataset.goView = next.view;
  button.dataset.scrollTo = next.target;
  button.dataset.projectId = next.projectId || '';
  button.dataset.missionId = next.missionId || '';
}
function developmentNeedsRefresh(data) {
  const projects = Array.isArray(data?.projects) ? data.projects : [];
  const batches = Array.isArray(data?.developmentBatches) ? data.developmentBatches : [];
  return projects.some(p => (p.objectives || []).some(o =>
    !o.acceptedAtUtc && ['Delegated','Planning','Reassessment queued'].includes(o.planningState))) ||
    batches.some(b => b.armed || b.deliverableStatus === 'Metadata pending' || (b.tasks || []).some(t =>
      ['Editing','Publishing','Testing','Repair queued'].includes(t.status)));
}
// Safe owner guidance derived exclusively from the server's read-only
// readiness diagnostics. Never read, echo, copy, or synthesize secret values.
function developmentSetupInstruction(missing, project) {
  const repo = /^[A-Za-z0-9-]+\/[A-Za-z0-9_.-]+$/.test(project?.repository || '')
    ? project.repository : 'the registered repository';
  const prefix = /^ARCHER_REPO_[A-F0-9]{16}$/.test(project?.credentialPrefix || '')
    ? project.credentialPrefix : '<repository-scoped prefix shown in Developer>';
  const help = {
    'Project is paused': 'Say "Archer, resume ' + (project?.name || 'the project') +
      ' project" when you are ready. Resuming never reauthorizes an old coding batch.',
    'Enable project autonomy': 'On your private Archer machine, set ARCHER_PROJECT_AUTONOMY_ENABLED=true and restart Archer.',
    'Configure the AI API key': 'Set OPENAI_API_KEY securely in Archer\'s private runtime environment. Do not paste it here.',
    'Enable coding': 'On your private Archer machine, set ARCHER_CODING_ENABLED=true. Review the AI spending limits first.',
    'Configure scoped GitHub read and write access': 'Create two fine-grained, repository-only GitHub tokens. Set ' +
      prefix + '_READ_TOKEN and ' + prefix + '_WRITE_TOKEN privately; never commit or paste their values.',
    'Add repository to GitHub read allowlist': 'Add ' + repo +
      ' to comma-separated ARCHER_GITHUB_ALLOWLIST in Archer\'s private environment.',
    'Add repository to GitHub write allowlist': 'Add ' + repo +
      ' to comma-separated ARCHER_GITHUB_WRITE_REPOS, then restart Archer.',
    'Configure the required isolated sandbox': 'Provision the isolated rootless Podman verifier described in ARCHER_SANDBOX.md; do not run untrusted generated code on your desktop.',
    'Enable approved Archer self-development paths': 'For the Archer pilot only: review ARCHER_SELF_DEVELOPMENT.md, the fixed file allowlist, and the ARCHER_SELF_PROJECT_ENABLED gate.'
  };
  return help[missing] || missing + ' (check the registered project and Archer configuration).';
}

function selectedDevelopmentPulse(data) {
  const selected = $('managedProjectSelect')?.value;
  return selected ? latestDevelopmentPulse({ ...data,
    projects: (data.projects || []).filter(p => p.id === selected)
  }) : latestDevelopmentPulse(data);
}
function selectedProjectReadiness(pulse) {
  const selected = $('managedProjectSelect')?.value;
  return selected ? appState.projectReadiness.find(p => p.id === selected)
    : appState.projectReadiness.find(p => p.repository === pulse?.repository);
}
function renderDevelopmentPulse(data) {
  const pulse = selectedDevelopmentPulse(data);
  const root = $('homeDevelopmentPulse');
  root.dataset.tone = pulse?.tone || 'idle';
  $('homeDevelopmentLabel').textContent = pulse?.project || 'No development assignments';
  $('homeDevelopmentDetail').textContent = pulse?.description ||
    'Tell Archer what to work on in a registered project.';
  $('homeDevelopmentStatus').textContent = pulse?.status || 'IDLE';
  const audit = $('homeDevelopmentAudit');
  audit.hidden = !pulse?.auditDetail;
  audit.textContent = pulse?.auditDetail || '';
  const active = pulse?.tone === 'active';
  paintWorkProgress('homeDevelopment', pulse?.completed || 0, pulse?.total || 0,
    active, Boolean(pulse?.planning));
  const progress = $('homeDevelopmentProgress');
  progress.hidden = !pulse || (!active && pulse.tone !== 'ready' && !(pulse.total > 0));
  const review = $('homeDevelopmentReview');
  review.hidden = !(pulse?.reviewUrl && pulse?.tone !== 'active');
  if (!review.hidden) {
    review.href = pulse.reviewUrl;
    review.textContent = pulse.auditStatus === 'Evidence checked'
      ? 'Review CI-passed draft PR' : 'Inspect draft PR and outstanding requirements';
  } else review.removeAttribute('href');
  const feedback = $('homeOwnerFeedback');
  const recordedBatch = pulse?.batch?.id;
  feedback.hidden = review.hidden || !pulse?.revisionEligible ||
    !/^[0-9a-fA-F-]{36}$/.test(recordedBatch || '');
  const identity = (pulse?.repository || '') + '/' + (recordedBatch || '');
  if (feedback.dataset.identity !== identity) {
    feedback.dataset.identity = identity;
    appState.ownerReview = null;
    $('homeOwnerRevision').hidden = true;
    $('homeOwnerRevisionTests').checked = false;
    $('homeOwnerRevisionAuthorize').disabled = true;
    $('homeOwnerFeedbackStatus').textContent = 'No review comments checked yet.';
    $('homeOwnerFeedbackBody').hidden = true;
    $('homeOwnerFeedbackBody').textContent = '';
  }
  const readiness = selectedProjectReadiness(pulse);
  const remote = $('homeDevelopmentSource');
  remote.hidden = !readiness || !/^[0-9a-fA-F-]{36}$/.test(readiness.id || '');
  $('homeDevelopmentSourceVerify').textContent = readiness ? 'Verify GitHub source · ' + readiness.name : 'Verify GitHub source';
  if (remote.dataset.repository !== (readiness?.repository || '')) {
    remote.dataset.repository = readiness?.repository || '';
    $('homeDevelopmentSourceStatus').textContent =
      'Source not checked. Compare the verified commit with your local checkout before starting coding.';
  }
  const guidance = $('homeDevelopmentSetup');
  const missing = Array.isArray(readiness?.setup?.missing) ? readiness.setup.missing : [];
  const needsSetup = Boolean(readiness && !readiness.enabled && missing.length &&
    pulse?.tone !== 'active' && pulse?.tone !== 'ready' && pulse?.tone !== 'done');
  guidance.hidden = !needsSetup;
  if (needsSetup) {
    $('homeDevelopmentSetupText').textContent = 'Not running: ' + missing.slice(0, 2).join(' · ') +
      (missing.length > 2 ? ' · ' + (missing.length - 2) + ' more checks' : '');
    $('homeDevelopmentSetupInstructions').textContent = missing
      .map((item, index) => (index + 1) + '. ' + developmentSetupInstruction(item, readiness))
      .join('\n\n');
  } else {
    $('homeDevelopmentSetupInstructions').textContent = '';
  }
}

function render() {
  const { missions, activity, conversation } = appState.data;
  // Server-persisted presentation choice works for browser and Windows
  // voice requests alike. No page reload or Developer interaction.
  $('archerView').dataset.layout = appState.data.homeLayout === 'split'
    ? 'split' : 'centered';
  renderDevelopmentPulse(appState.data);
  renderOwnerNext(appState.data);
  renderMissionProgress(missions);
  window.ArcherBusinessWorkspace?.render(appState.data);
  $('statMissions').textContent = missions.length;
  $('statCompleted').textContent = missions.reduce((n, m) => n + m.tasks.filter(t => t.status === 'Completed').length, 0);
  $('statActive').textContent = missions.filter(m => ['Ready','Paused','Running'].includes(m.status)).length;
  $('missionCount').textContent = missions.length;
  $('missionList').innerHTML = missions.length ? missions.map(m => {
    const completed = m.tasks.filter(t => t.status === 'Completed').length;
    const percent = m.tasks.length ? Math.round(completed / m.tasks.length * 100) : 0;
    return `<button type="button" class="mission-item ${m.id === appState.selectedMissionId ? 'selected' : ''}" data-mission="${escapeHtml(m.id)}">
      <div class="mission-item-head"><strong>${escapeHtml(m.title)}</strong><span class="small-status">${escapeHtml(m.status)}</span></div>
      <p>${escapeHtml(m.objective)}</p><div class="progress-track"><div class="progress-bar" style="width:${percent}%"></div></div>
      <div class="mission-meta"><span>${completed} / ${m.tasks.length} steps</span><span>${percent}%</span></div>
    </button>`;
  }).join('') : `<div class="empty-list"><div class="big-icon">⌘</div><h3>No missions yet</h3><p>Give Archer an objective to get started.</p><button class="button secondary" id="starterMission">Use starter mission</button></div>`;
  const mission = missions.find(m => m.id === appState.selectedMissionId);
  renderDetail(mission);
  renderChat(conversation);
  window.ArcherPresence?.update(appState.data);
  $('activityList').innerHTML = activity.length ? activity.map(e => `<div class="activity-entry"><span class="activity-dot ${e.level === 'Success' ? 'success' : e.level === 'Warning' ? 'warning' : ''}"></span><div><strong>${escapeHtml(e.message)}</strong><small>${escapeHtml(humanDate(e.createdAtUtc))}</small></div></div>`).join('') : `<div class="empty-list"><p>No activity yet. Your real mission actions will appear here.</p></div>`;
}
function renderDetail(m) {
  const detail = $('missionDetail');
  const badge = $('missionBadge');
  if (!m) {
    $('detailHeading').textContent = 'Mission overview';
    $('detailSubheading').textContent = 'Select a mission to view its progress';
    badge.className = 'status-badge hidden';
    detail.innerHTML = '<div class="empty-detail"><div class="big-icon">◎</div><h3>Mission awaiting command</h3><p>Create your first mission to begin.</p></div>';
    return;
  }
  $('detailHeading').textContent = m.title;
  $('detailSubheading').textContent = `Created ${humanDate(m.createdAtUtc)}`;
  badge.textContent = m.status;
  badge.className = 'status-badge ' + (m.status === 'Completed' ? 'done' : '');
  const complete = m.tasks.filter(t => t.status === 'Completed').length;
  const pending = m.tasks.filter(t => t.status === 'Pending').length;
  let html = `<div class="objective-card"><div class="eyebrow">MISSION OBJECTIVE</div><p>${escapeHtml(m.objective)}</p></div>`;
  if (!m.tasks.length) {
    html += `<div class="unplanned"><div class="big-icon">⌬</div><h3>Ready to develop a plan?</h3><p>Archer will break your objective into bounded, executable research and analysis tasks.</p><button class="button primary" data-action="plan" ${appState.busy ? 'disabled' : ''}>✧ Generate Mission Plan</button></div>`;
  } else {
    html += `<div class="section-label">MISSION PLAN <span>${complete}/${m.tasks.length} COMPLETE</span></div>`;
    if (m.summary) html += `<p class="mission-summary">${escapeHtml(m.summary)}</p>`;
    html += '<div class="task-list">' + m.tasks.map((t, idx) => `<div class="task"><div class="task-number ${t.status === 'Completed' ? 'complete' : ''}">${t.status === 'Completed' ? '✓' : idx + 1}</div><div class="task-content"><div class="task-line"><strong>${escapeHtml(t.title)}</strong><span class="task-tag">${escapeHtml(t.status)}</span></div><p>${escapeHtml(t.description)}</p>${t.lastError ? `<div class="task-error">${escapeHtml(t.lastError)} ${t.status === 'Failed' && !m.researchScheduleId ? `<button class="text-button" data-action="retry" data-task="${escapeHtml(t.id)}">Retry</button>` : ''}</div>` : ''}</div></div>`).join('') + '</div>';
    if (m.researchScheduleId) {
      html += '<div class="run-actions"><button class="button secondary" data-go-view="operations">Manage recurring schedule</button></div>';
    } else if (m.autoRunEnabled) {
      html += `<div class="run-actions"><button class="button secondary" data-action="autorun" data-enabled="false">⏸ Pause automatic execution</button><span class="mission-summary">Automatic mode active · ${m.autoRunTasksRemaining ?? 0} task attempt(s) remaining. Current work may finish after pausing.</span></div>`;
    } else if (pending && m.status !== 'Running' && m.status !== 'Archived') {
      html += `<div class="run-actions"><button class="button primary" data-action="run" data-steps="1">▶ Run next step</button><button class="button secondary" data-action="run" data-steps="3">▶ Run up to 3 steps</button></div>`;
      if (!m.tasks.some(t => t.status === 'Failed')) {
        html += `<div class="run-actions"><button class="button secondary" data-action="autorun" data-enabled="true">✦ Auto-run up to 3 tasks</button><span class="mission-summary">Runs on Archer's server while it is online · no automatic retries.</span></div>`;
      }
    }
  }
  if (m.artifacts.length) {
    html += `<div class="section-label artifacts-heading">DELIVERABLES <span>${m.artifacts.length}</span></div>`;
    html += m.artifacts.slice().reverse().map(a => `<details class="artifact"><summary><span>▤</span> ${escapeHtml(a.title)} <small>${escapeHtml(humanDate(a.createdAtUtc))}</small></summary><div class="report-text" id="artifact-${escapeHtml(a.id)}"></div></details>`).join('');
  }
  const openArtifacts = Array.from(detail.querySelectorAll('details.artifact[open]')).map(el => {
    const report = el.querySelector('.report-text');
    return { id: report?.id, scrollTop: report?.scrollTop ?? 0 };
  }).filter(x => x.id);
  detail.innerHTML = html;
  m.artifacts.forEach(a => { const el = $(`artifact-${a.id}`); if (el) el.textContent = a.content; });
  for (const old of openArtifacts) {
    const report = $(old.id);
    if (!report) continue;
    const details = report.closest('details');
    if (details) details.open = true;
    report.scrollTop = old.scrollTop;
  }
}
function renderChat(conversation) {
  const container = $('chatMessages');
  const wasNearBottom = (container.scrollHeight - container.scrollTop - container.clientHeight) < 80;
  const oldScroll = container.scrollTop;
  container.innerHTML = conversation.length ? conversation.map(e => `<div class="chat-message ${e.role === 'user' ? 'from-user' : 'from-archer'}"><div class="chat-speaker">${e.role === 'user' ? 'YOU' : 'ARCHER'}</div><div class="chat-content">${escapeHtml(e.content)}</div><small>${escapeHtml(humanDate(e.createdAtUtc))}</small></div>`).join('') : '<div class="chat-intro"><h3>Archer is standing by.</h3><p>Ask a question, discuss a mission, or make a decision together.</p></div>';
  window.ArcherBusinessWorkspace?.addReferenceButtons(container, conversation);
  container.scrollTop = wasNearBottom ? container.scrollHeight : oldScroll;
}
async function action(run, success) {
  if (appState.busy) return;
  setBusy(true);
  try {
    const result = await run();
    const message = typeof success === 'function' ? success(result) : success;
    await refresh();
    notice(message);
    return result;
  } catch (error) {
    notice(error.message, true);
    return null;
  } finally {
    setBusy(false);
    window.ArcherPresence?.settle();
  }
}
// Navigation only. Jump links never authorize a mission or paid work.
function scrollToOwnerSection(targetId, view) {
  const node = targetId && $(targetId);
  if (!node || !$(view + 'View').contains(node)) return;
  if (node.tagName === 'DETAILS') node.open = true;
  for (let parent = node.parentElement; parent; parent = parent.parentElement)
    if (parent.tagName === 'DETAILS') parent.open = true;
  node.scrollIntoView({ block: 'start' });
  if (!node.matches('input, textarea, select, button, a, summary')) {
    node.tabIndex = -1;
  }
  (node.tagName === 'DETAILS' ? node.querySelector('summary') : node).focus({ preventScroll: true });
}
async function refreshOwnerNumbers() {
  const button = $('overviewRefresh');
  if (button.disabled || appState.busy) return;
  button.disabled = true;
  try { renderUsage(await api('/api/usage'), appState.routing); await window.SpendingDashboard?.refresh(); }
  catch (error) { notice('Could not refresh usage: ' + error.message, true); }
  finally { button.disabled = false; }
}
$('overviewRefresh').addEventListener('click', refreshOwnerNumbers);
let todayLoading = false, todayLastFetch = 0;
function todayMoney(value, decimals = 2) {
  return typeof value === 'number' && Number.isFinite(value) ? '$' + value.toFixed(decimals) : 'Not recorded';
}
function todayList(id, items, empty) {
  const container = $(id); container.replaceChildren();
  if (!items.length) { const p = document.createElement('p'); p.className = 'today-empty'; p.textContent = empty; container.append(p); return; }
  for (const item of items) {
    const row = document.createElement('div'); row.className = 'today-work-item';
    const label = document.createElement('strong'); label.textContent = item.project;
    const title = document.createElement('p'); title.textContent = item.title;
    const status = document.createElement('small'); status.textContent = item.status + (item.total > 0 ? ' · ' + item.verified + ' of ' + item.total + ' steps' : '');
    row.append(label, title, status);
    const button = document.createElement('button'); button.type = 'button'; button.className = 'button secondary';
    button.textContent = 'Open'; button.dataset.goView = item.destination === 'research' ? 'missions' : 'developer';
    if (item.destination === 'research') { button.dataset.missionId = item.id; button.dataset.scrollTo = 'missionDetail'; }
    else { button.dataset.scrollTo = 'developmentWork'; button.dataset.projectId = item.projectId || ''; }
    row.append(button); container.append(row);
  }
}
function renderToday(d) {
  if (!d || !Array.isArray(d.active) || !Array.isArray(d.decisions) || !Array.isArray(d.backlog)) throw Error('Invalid summary');
  $('todayStatus').textContent = 'Updated ' + humanDate(d.asOfUtc) + ' · private server';
  $('todayCompleted').textContent = d.researchCompleted24Hours;
  $('todayRunning').textContent = d.activeCount + ' / ' + d.queuedCount;
  $('todayAiCost').textContent = typeof d.estimatedAi24HoursUsd === 'number' ? todayMoney(d.estimatedAi24HoursUsd, 4) : 'Unknown';
  $('todayAiNote').textContent = d.unpricedAi24Hours > 0 ? d.unpricedAi24Hours + ' unpriced requests not counted' : 'Local estimates, not an invoice';
  $('todayRevenue').textContent = todayMoney(d.recordedRevenueUsd);
  $('todayExpenses').textContent = 'Expenses: ' + todayMoney(d.recordedExpensesUsd) + ' · ' + d.cashMonthUtc;
  $('todayAction').textContent = d.recommendedAction;
  $('todayActionDetail').textContent = d.reviewCount + ' to review · ' + d.blockedCount + ' blocked · ' + d.alertCount + ' open alerts';
  const button = $('todayActionButton');
  const target = d.unresolvedMessages > 0 ? 'archer' : d.reviewCount || d.blockedCount ? (d.decisions[0]?.destination === 'research' ? 'missions' : 'developer') : d.alertCount ? 'inbox' : 'developer';
  button.textContent = target === 'archer' ? 'Open conversation' : target === 'inbox' ? 'Open inbox' : target === 'missions' ? 'Open research' : 'View work';
  button.dataset.goView = target; button.dataset.scrollTo = target === 'developer' ? 'developmentWork' : '';
  $('todayDecisionsCount').textContent = d.reviewCount + ' review · ' + d.blockedCount + ' blocked · ' + d.alertCount + ' inbox alerts';
  $('todayBacklogCount').textContent = d.queuedCount + ' authorized queue · ' + d.savedCount + ' saved or waiting';
  todayList('todayActive',d.active,'No currently running assignments.');
  todayList('todayDecisions',d.decisions,'No recorded work decisions waiting.');
  todayList('todayBacklog',d.backlog,'No saved or queued work.');
  $('todayContent').hidden = false;
}
async function refreshToday() {
  if (todayLoading) return;
  todayLoading = true; todayLastFetch = Date.now(); $('todayRefresh').disabled = true;
  try { renderToday(await api('/api/today')); }
  catch { $('todayContent').hidden = true; $('todayStatus').textContent = 'Could not load current records. Try Refresh.'; }
  finally { todayLoading = false; $('todayRefresh').disabled = false; }
}
$('todayRefresh').addEventListener('click', refreshToday);
function showView(view) {
  const allowed = ['today', 'archer', 'dashboard', 'missions', 'developer', 'social', 'settings', 'operations', 'inbox', 'attention', 'activity'];
  if (!allowed.includes(view)) view = 'archer';
  const returning = view === 'archer' && $('archerView').classList.contains('hidden');
  if (view !== 'archer') window.ArcherPresence?.stopListening();
  document.querySelectorAll('.view').forEach(section => section.classList.toggle('hidden', section.id !== `${view}View`));
  document.querySelectorAll('.nav-link').forEach(link => {
    const active = link.dataset.view === view;
    link.classList.toggle('active', active);
    if (active) link.setAttribute('aria-current', 'page'); else link.removeAttribute('aria-current');
  });
  // Reveal a secondary destination when reached through a direct shortcut.
  const activeLink = document.querySelector('.nav-link.active');
  if (activeLink?.closest('#moreNavigation')) $('moreNavigation').open = true;
  window.scrollTo(0, 0);
  if (view === 'dashboard') refreshOwnerNumbers();
  if (view === 'today') void refreshToday();
  $('breadcrumb').textContent = ({ today: 'TODAY', archer: 'CONVERSATION', dashboard: 'BUSINESS OVERVIEW', missions: 'RESEARCH MISSIONS', developer: 'DEVELOPMENT', social: 'SOCIAL MEDIA', settings: 'SETTINGS', operations: 'OPERATIONS', inbox: 'INBOX', attention: 'NEEDS ATTENTION', activity: 'ACTIVITY LOG' })[view];
  if (returning) window.ArcherPresence?.returnToConversation?.();
  if (view === 'operations' || view === 'archer' || view === 'settings')
    window.OperatorContext?.refresh().catch(error => console.warn('Context refresh failed:', error.message));
  if (view === 'inbox')
    window.ArcherInbox?.refresh().catch(error => console.warn('Inbox refresh failed:', error.message));
}
document.addEventListener('click', async event => {
  const link = event.target.closest('[data-view]');
  if (link) { showView(link.dataset.view); return; }
  const navLink = event.target.closest('[data-go-view]');
  if (navLink) {
    const view = navLink.dataset.goView;
    const sprint = appState.data.businessWorkspace?.revenueSprints?.[0];
    if (navLink.hasAttribute('data-open-sprint-research') && sprint) {
      if (appState.data.missions.some(m => m.id === sprint.researchMissionId))
        appState.selectedMissionId = sprint.researchMissionId;
    }
    const targetMission = navLink.dataset.missionId;
    if (targetMission && appState.data.missions.some(m => m.id === targetMission))
      appState.selectedMissionId = targetMission;
    showView(view);
    if (targetMission) render();
    if (navLink.dataset.projectId && view === 'developer') {
      const picker = $('managedProjectSelect');
      if ([...picker.options].some(o => o.value === navLink.dataset.projectId)) {
        if (picker.value !== navLink.dataset.projectId) {
          picker.value = navLink.dataset.projectId;
          picker.dispatchEvent(new Event('change'));
        }
      } else {
        notice('The project list is still loading. Refresh Work and select the project.');
        return;
      }
    }
    if (navLink.hasAttribute('data-open-sprint-development') && sprint) {
      const picker = $('managedProjectSelect');
      if ([...picker.options].some(o => o.value === sprint.projectId)) {
        if (picker.value !== sprint.projectId) {
          picker.value = sprint.projectId;
          picker.dispatchEvent(new Event('change'));
        }
      } else notice('Select GeoShift in the project picker when it loads.');
    }
    if (navLink.hasAttribute('data-open-sprint-research')) render();
    if (navLink.dataset.scrollTo) scrollToOwnerSection(navLink.dataset.scrollTo, view);
    return;
  }
  const issue = event.target.closest('[data-open-mission]');
  if (issue) {
    appState.selectedMissionId = issue.dataset.openMission;
    showView('missions');
    render();
    return;
  }
  const card = event.target.closest('[data-mission]');
  if (card) { appState.selectedMissionId = card.dataset.mission; render(); return; }
  if (event.target.closest('#starterMission')) { await createStarterMission(); return; }
  const act = event.target.closest('[data-action]');
  if (!act || appState.busy) return;
  const id = appState.selectedMissionId;
  if (act.dataset.action === 'plan') {
    await action(() => api(`/api/missions/${id}/plan`, { method: 'POST' }), 'Mission plan ready. Review the tasks, then run a step.');
  } else if (act.dataset.action === 'run') {
    const steps = Number(act.dataset.steps);
    await action(() => api(`/api/missions/${id}/run`, { method: 'POST', body: JSON.stringify({ maxSteps: steps }) }),
      result => result.error ? `Completed ${result.stepsCompleted} task(s). Last task failed: ${result.error}` : `Completed ${result.stepsCompleted} task(s). Open Deliverables to inspect actual results.`);
  } else if (act.dataset.action === 'autorun') {
    const enabled = act.dataset.enabled === 'true';
    await action(() => api(`/api/missions/${id}/autorun`, { method: 'POST', body: JSON.stringify({ enabled }) }),
      result => result.message);
  } else if (act.dataset.action === 'retry') {
    await action(() => api(`/api/missions/${id}/tasks/${act.dataset.task}/retry`, { method: 'POST' }), 'Task queued for retry.');
  }
});
// Read-only refresh: this button never changes settings, starts a worker, or
// submits text to an AI model. It is safe even if coding is not configured.
$('homeDevelopmentSetupRefresh').addEventListener('click', async () => {
  const button = $('homeDevelopmentSetupRefresh');
  if (button.disabled) return;
  button.disabled = true;
  try {
    const projects = await api('/api/projects');
    appState.projectReadiness = Array.isArray(projects) ? projects : [];
    renderDevelopmentPulse(appState.data);
    notice('Development prerequisites rechecked. No work was started.');
  } catch (error) {
    notice('Could not refresh development checks: ' + error.message, true);
  } finally {
    button.disabled = false;
  }
});
// An explicit read-only verification of real GitHub default-branch files and
// the independent CI workflow. The owner must compare the commit to their
// unpublished local edits; this never executes or publishes source.
// Owner-triggered, read-only GitHub PR comment intake. A comment is data,
// not permission to spend, rerun coding or change the PR.
$('homeOwnerFeedbackCheck').addEventListener('click', async () => {
  const button = $('homeOwnerFeedbackCheck');
  const pulse = selectedDevelopmentPulse(appState.data);
  const project = selectedProjectReadiness(pulse);
  const batchId = pulse?.batch?.id;
  if (button.disabled || !project || !/^[0-9a-fA-F-]{36}$/.test(project.id || '') ||
      !/^[0-9a-fA-F-]{36}$/.test(batchId || '') || pulse?.tone !== 'ready') return;
  button.disabled = true;
  const status = $('homeOwnerFeedbackStatus'), body = $('homeOwnerFeedbackBody');
  status.textContent = 'Checking the recorded draft and owner comments…';
  body.hidden = true;
  try {
    const result = await api('/api/projects/' + project.id + '/batches/' + batchId + '/owner-feedback');
    if (selectedDevelopmentPulse(appState.data)?.batch?.id !== batchId) return;
    status.textContent = result.detail || 'Review check finished. No work started.';
    const reviewFound = result.status === 'review-requested' && typeof result.body === 'string';
    body.textContent = reviewFound ? result.body.slice(0, 3000) : '';
    body.hidden = !reviewFound;
    const reviewIdentity = reviewFound && Number.isSafeInteger(result.commentId) &&
      /^[a-fA-F0-9]{40}$/.test(result.headSha || '') &&
      project.repository.toLowerCase() === 'gravybets/geoshift';
    appState.ownerReview = reviewIdentity ? {
      projectId: project.id, batchId, commentId: result.commentId,
      headSha: result.headSha
    } : null;
    $('homeOwnerRevision').hidden = !reviewIdentity;
    $('homeOwnerRevisionTests').checked = false;
    $('homeOwnerRevisionAuthorize').disabled = true;
  } catch {
    status.textContent = 'Could not retrieve owner feedback. No changes or paid work started.';
  } finally {
    button.disabled = false;
  }
});
$('homeOwnerRevisionTests').addEventListener('change', () => {
  $('homeOwnerRevisionAuthorize').disabled =
    !$('homeOwnerRevisionTests').checked || !appState.ownerReview;
});
$('homeOwnerRevisionAuthorize').addEventListener('click', async () => {
  const approval = appState.ownerReview;
  const button = $('homeOwnerRevisionAuthorize');
  if (!approval || button.disabled || !$('homeOwnerRevisionTests').checked ||
      selectedDevelopmentPulse(appState.data)?.batch?.id !== approval.batchId) return;
  button.disabled = true;
  try {
    const response = await api('/api/projects/' + approval.projectId +
      '/batches/' + approval.batchId + '/authorize-owner-revision', {
        method: 'POST',
        body: JSON.stringify({
          confirm: true,
          allowAdditiveRegressionTest: true,
          commentId: approval.commentId,
          expectedHeadSha: approval.headSha
        })
      });
    appState.ownerReview = null;
    $('homeOwnerRevision').hidden = true;
    await refresh();
    notice(response.message || 'One review revision queued. No merge or deployment authorized.');
  } catch (error) {
    $('homeOwnerFeedbackStatus').textContent =
      'Revision not queued: ' + (error.message || 'check authorizations and refresh comment');
    button.disabled = false;
  }
});
$('homeDevelopmentSourceVerify').addEventListener('click', async () => {
  const button = $('homeDevelopmentSourceVerify');
  if (button.disabled) return;
  const pulse = selectedDevelopmentPulse(appState.data);
  const project = selectedProjectReadiness(pulse);
  if (!project || !/^[0-9a-fA-F-]{36}$/.test(project.id || '')) return;
  button.disabled = true;
  const label = $('homeDevelopmentSourceStatus');
  label.textContent = 'Checking GitHub source and independent CI registration…';
  try {
    const result = await api('/api/projects/' + project.id + '/verify-source');
    if (selectedProjectReadiness(selectedDevelopmentPulse(appState.data))?.id !== project.id) return;
    if (result.status === 'source-readable' && /^[a-fA-F0-9]{40}$/.test(result.commitSha || '')) {
      label.textContent = 'GitHub ' + result.branch + ' @ ' + result.commitSha.slice(0, 12) +
        ' · ' + result.eligibleSourceFiles + ' eligible source files · workflow active. ' +
        'Compare this commit with your local checkout. No code or tests were run.';
    } else {
      label.textContent = result.detail || 'Repository not yet verified. No coding was started.';
    }
  } catch {
    if (selectedProjectReadiness(selectedDevelopmentPulse(appState.data))?.id !== project.id) return;
    label.textContent = 'GitHub preflight unavailable. Check local Archer and repository access; no coding was started.';
  } finally {
    button.disabled = false;
  }
});
$('newMissionButton').addEventListener('click', () => $('missionDialog').showModal());
$('cancelMission').addEventListener('click', () => $('missionDialog').close());
$('missionForm').addEventListener('submit', async event => {
  event.preventDefault();
  if (appState.busy) return;
  const title = $('missionTitle').value;
  const objective = $('missionObjective').value;
  await action(() => api('/api/missions', { method: 'POST', body: JSON.stringify({ title, objective }) }), result => {
    appState.selectedMissionId = result.id;
    $('missionDialog').close();
    $('missionForm').reset();
    return 'Mission created. Generate a plan to begin.';
  });
});
async function createStarterMission() {
  await action(() => api('/api/missions', { method: 'POST', body: JSON.stringify({
    title: 'Build $1,000/month in recurring revenue',
    objective: 'Research real customer needs and identify a practical path toward $1,000/month in recurring revenue. Prioritize opportunities related to GeoShift and geographic data migration, and compare alternatives using evidence. No purchases, deployment, or customer outreach without permission.'
  }) }), result => { appState.selectedMissionId = result.id; return 'Starter mission created. Generate its plan to begin.'; });
}
$('chatForm').addEventListener('submit', async event => {
  event.preventDefault();
  const message = $('chatText').value.trim();
  if (!message || appState.busy) return;
  // Mission voice commands use a strict local parser. Never submit them
  // to the model or authorize execution via natural-language "yes".
  const missionCommand = window.ArcherVoiceMissions?.parse?.(message);
  // A deliberate hands-free voice turn may resume listening AFTER Archer
  // finishes speaking. Typed/manual sends end the microphone session.
  const voiceMode = window.ArcherPresence?.prepareSend?.() === true;
  window.ArcherPresence?.stopSpeech();
  const presentation = window.ArcherBusinessWorkspace?.tryPresentationCommand(message);
  if (presentation) {
    $('chatText').value = '';
    window.ArcherPresence?.reply(presentation);
    return;
  }
  if (missionCommand) {
    setBusy(true);
    let spoken = '';
    try {
      const result = missionCommand.kind === 'list'
        ? await window.ArcherVoiceMissions.list()
        : await window.ArcherVoiceMissions.propose(
            missionCommand.title, missionCommand.objective);
      spoken = window.ArcherVoiceMissions.describe(result);
      $('chatText').value = '';
      await refresh();
      notice(spoken);
    } catch (error) {
      spoken = 'I could not complete that mission request. ' +
        (error?.message || 'Please try again.');
      notice(spoken, true);
    } finally {
      setBusy(false);
    }
    // Reply only after releasing UI busy state so opt-in voice can resume.
    if (spoken) window.ArcherPresence?.reply(spoken);
    return;
  }
  // Only ordinary chat can share a manually selected phone draft.
  const mobileSource = window.ArcherMobileDrafts?.beginChat(message);
  window.ArcherPresence?.setState('thinking', 'Archer is considering your message.');
  const result = await action(
    () => api('/api/chat', { method: 'POST', body: JSON.stringify({ message, voiceMode, directOwnerInput: !mobileSource }) }),
    'Archer replied.');
  if (result && typeof result.answer === 'string') {
    $('chatText').value = '';
    $('chatMessages').scrollTop = $('chatMessages').scrollHeight;
    window.ArcherMobileDrafts?.chatCompleted(mobileSource);
    window.ArcherPresence?.reply(result.answer);
  } else {
    window.ArcherPresence?.failure('The response could not be completed. Check the error banner above.');
  }
});
// When an on-screen approved voice command creates a local mission draft,
 // select it in the existing dashboard without executing its plan.
window.ArcherOnMissionDraftCreated = async id => {
  if (typeof id !== 'string') return;
  appState.selectedMissionId = id;
  await refresh();
};
showView('archer');
refresh().catch(error => {
  $('connectionLabel').textContent = 'Local server unavailable';
  notice(`Cannot connect to Archer: ${error.message}`, true);
});

// Refresh while authorized background work is active, without interfering
// with user operations. Completed reports can still be read while updating.
window.setInterval(() => {
  if (appState.busy) return;
  if (document.hidden) return;
  if (!$('todayView').classList.contains('hidden') && Date.now() - todayLastFetch >= 45000) void refreshToday();
  const running = Boolean(activeMissionProgress(appState.data.missions));
  if (running || (appState.data.researchSchedules || []).some(s => s.enabled)) {
    refresh().catch(error => console.warn('Archer refresh failed:', error.message));
  } else if (developmentNeedsRefresh(appState.data)) {
    // Read-only status polling; no AI request, GitHub write, or approval.
    api('/api/state').then(data => { appState.data = data; render(); })
      .then(refreshOwnerNumbers)
      .catch(error => console.warn('Development pulse refresh failed:', error.message));
  }
}, 5000);

