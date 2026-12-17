'use strict';
(() => {
  const el = id => document.getElementById(id);
  const usd = n => new Intl.NumberFormat('en-US', { style:'currency', currency:'USD' }).format(n);
  const esc = value => String(value ?? '').replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
  const today = () => new Date().toISOString().slice(0,10);
  let data = {}, screens = [], selectedScreen = null, pending = false;
  const workspace = () => data.businessWorkspace || {};
  const accounts = () => workspace().socialAccounts || [];
  const cash = () => workspace().cashEntries || [];
  const project = () => (data.projects || []).find(p => p.id === el('developmentRuleProject').value);
  const blankRow = (cols, text) => '<tr><td colspan="' + cols + '">' + esc(text) + '</td></tr>';
  const put = (id, value) => { el(id).textContent = value; };
  function sum(entries, kind) { return entries.filter(e => e.kind === kind).reduce((n,e) => n + Math.round(Number(e.amountUsd)*100),0)/100; }
  function renderCash() {
    const month = el('businessMonth').value;
    const rows = cash().filter(e => e.date.startsWith(month));
    const names = [...new Set([...(data.projects || []).map(p => p.name), ...accounts().map(a => a.brand), ...cash().map(e => e.business)])].sort();
    const revenue = sum(rows,'Revenue'), expense = sum(rows,'Expense');
    put('businessRevenue',rows.length ? usd(revenue) : '—');
    put('businessExpense',rows.length ? usd(expense) : '—');
    put('businessNet',rows.length ? usd(revenue-expense) : '—');
    put('businessCount',names.length);
    el('businessBreakdown').innerHTML = names.map(name => {
      const entries = rows.filter(e => e.business === name), r = sum(entries,'Revenue'), x = sum(entries,'Expense');
      return '<tr><td>'+esc(name)+'</td><td>'+ (entries.length?usd(r):'—')+'</td><td>'+(entries.length?usd(x):'—')+'</td><td>'+(entries.length?usd(r-x):'—')+'</td></tr>';
    }).join('') || blankRow(4,'No businesses recorded.');
    el('businessEntries').innerHTML = [...rows].sort((a,b) => b.date.localeCompare(a.date)).map(e =>
      '<tr><td>'+esc(e.date)+'</td><td>'+esc(e.business)+'</td><td>'+esc(e.kind)+'</td><td>'+usd(e.amountUsd)+'</td><td>'+esc(e.note)+'</td><td><button class="button secondary" type="button" data-cash-delete="'+esc(e.id)+'">Remove</button></td></tr>'
    ).join('') || blankRow(6,'No cash records for this month.');
  }
  function loadDevelopment() {
    const p = project(), rule = (workspace().developmentRules || []).find(r => r.projectId === p?.id);
    el('developmentPriceModel').value = rule?.pricingModel || 'Unpriced';
    el('developmentPrice').value = rule?.priceUsd ?? 0;
    el('developmentRulePriority').value = p?.priority ?? 3;
    el('developmentRuleAttempts').value = p?.dailyAttemptLimit ?? 6;
    el('developmentRulesSave').disabled = !p;
  }
  function renderDevelopment() {
    const select = el('developmentRuleProject'), old = select.value;
    const options = (data.projects || []).map(p => '<option value="'+esc(p.id)+'">'+esc(p.name)+'</option>').join('');
    if (select.dataset.options !== options) {
      select.innerHTML = options || '<option value="">No registered project</option>';
      select.dataset.options = options;
      if ([...select.options].some(o => o.value === old)) select.value = old;
      loadDevelopment();
    }
    el('developmentRulesSave').disabled = !project();
  }
  function renderSocial() {
    const list = accounts(), budget = workspace().socialMonthlyBudgetUsd ?? 0;
    put('socialAccountCount',list.length); put('socialBudgetTotal',usd(budget));
    put('socialAllocated',usd(list.reduce((n,a) => n+Math.round(Number(a.monthlyBudgetUsd)*100),0)/100));
    if (!el('socialBudgetInput').dataset.edited) el('socialBudgetInput').value = budget;
    el('socialAccounts').innerHTML = list.map(a =>
      '<tr><td>'+esc(a.brand)+'</td><td>'+esc(a.platform)+'</td><td>'+esc(a.handle || '—')+'</td><td>'+esc(a.niche)+'</td><td>'+usd(a.monthlyBudgetUsd)+'</td><td>Not connected</td><td><button type="button" class="button secondary" data-social-edit="'+esc(a.id)+'">Edit</button> <button type="button" class="button secondary" data-social-delete="'+esc(a.id)+'">Remove</button></td></tr>'
    ).join('') || blankRow(7,'No account plans yet.');
    const m = (data.missions || []).find(m => m.summary === 'Social media operations: launch research v1');
    put('socialMissionStatus',m ? m.status+' · '+m.tasks.filter(t => t.status === 'Completed').length+' of '+m.tasks.length+' steps completed' : 'No mission prepared.');
    const reports = m?.artifacts || [], node = el('socialReports');
    const key = JSON.stringify(reports.map(r => [r.id,r.content]));
    if (node.dataset.key !== key) {
      const opened = new Set([...node.querySelectorAll('details[open]')].map(d => d.dataset.report));
      node.replaceChildren();
      for (const report of reports) {
        const d = document.createElement('details'), s = document.createElement('summary'), p = document.createElement('pre');
        d.className = 'artifact'; d.dataset.report = report.id; d.open = opened.has(report.id);
        s.textContent = report.title; p.className = 'report-text'; p.textContent = report.content;
        d.append(s,p); node.append(d);
      }
      node.dataset.key = key;
    }
  }
  function renderSchedules() {
    const schedules = data.researchSchedules || [], select = el('scheduleArmId'), old = select.value;
    const running = id => (data.missions || []).some(m => m.researchScheduleId === id && (m.status === 'Running' || m.autoRunEnabled));
    const options = schedules.filter(s => !s.enabled && !running(s.id)).map(s => '<option value="'+esc(s.id)+'">'+esc(s.name)+'</option>').join('');
    if (select.dataset.options !== options) {
      select.innerHTML = options || '<option value="">No eligible schedules</option>'; select.dataset.options = options;
      if ([...select.options].some(o => o.value === old)) select.value = old;
    }
    el('scheduleArmButton').disabled = !select.value;
    const date = value => value ? new Date(value).toLocaleString() : '—';
    el('scheduleRows').innerHTML = schedules.map(s =>
      '<tr><td><strong>'+esc(s.name)+'</strong><br>'+esc(s.objective)+'<br>Every '+esc(s.intervalHours)+'h · priority '+esc(s.priority)+'</td><td>'+esc(s.status)+'</td><td>'+esc(date(s.nextDueUtc))+'</td><td>'+esc(s.runsRemaining)+'</td><td>'+esc(date(s.authorizedUntilUtc))+'</td><td>'+
      (s.enabled ? '<button class="button secondary" type="button" data-schedule-pause="'+esc(s.id)+'">Pause</button>' : (!running(s.id) ? '<button class="button secondary" type="button" data-schedule-delete="'+esc(s.id)+'">Remove</button>' : 'Current request finishing'))+
      (s.lastMissionId ? ' <button type="button" class="button secondary" data-open-mission="'+esc(s.lastMissionId)+'">Latest report</button>' : '')+'</td></tr>'
    ).join('') || blankRow(6,'No recurring research schedules prepared.');
  }
  function renderMedia() {
    const schedules = data.researchSchedules || [], select = el('mediaScheduleAccount'), old = select.value;
    const options = accounts().filter(a => !schedules.some(s => s.socialAccountId === a.id)).map(a =>
      '<option value="'+esc(a.id)+'">'+esc(a.brand)+' · '+esc(a.platform)+'</option>').join('');
    if (select.dataset.options !== options) {
      select.innerHTML = options || '<option value="">No eligible accounts</option>';
      select.dataset.options = options;
      if ([...select.options].some(o => o.value === old)) select.value = old;
    }
    el('mediaSchedulePrepare').disabled = !select.value;
    const reports = (data.missions || []).filter(m => m.socialAccountId && m.status === 'Completed')
      .flatMap(m => (m.artifacts || []).map(a => ({ m, a }))).slice(0,30);
    const reviews = workspace().mediaReviews || [], node = el('mediaDrafts');
    const key = JSON.stringify(reports.map(({m,a})=>[m.id,a.id,a.content,reviews.find(r=>r.missionId===m.id && r.artifactId===a.id)?.decision]));
    if (node.dataset.key === key) return;
    node.dataset.key = key;
    const opened = new Set([...node.querySelectorAll('details[open]')].map(d=>d.dataset.report));
    node.replaceChildren();
    if (!reports.length) node.textContent = 'No completed content drafts.';
    for (const {m,a} of reports) {
      const d = document.createElement('details'), sum = document.createElement('summary'), pre = document.createElement('pre');
      const review = reviews.find(r=>r.missionId===m.id && r.artifactId===a.id);
      d.className='artifact'; d.dataset.report=a.id; d.open=opened.has(a.id);
      sum.textContent=m.title+' · '+(review?.decision || 'Awaiting editorial review');
      pre.className='report-text'; pre.textContent=a.content;
      d.append(sum,pre);
      for (const decision of ['Approved draft','Needs revision']) {
        const b = document.createElement('button'); b.type='button'; b.className='button secondary';
        b.textContent=decision; b.disabled=review?.decision===decision;
        b.addEventListener('click',()=>write('/api/business/social/review',{missionId:m.id,artifactId:a.id,decision}));
        d.append(b);
      }
      node.append(d);
    }
  }
  el('mediaScheduleForm').addEventListener('submit', async e => {
    e.preventDefault();
    if (!el('mediaScheduleAccount').value) return;
    await write('/api/business/social/schedule',{accountId:el('mediaScheduleAccount').value,intervalHours:Number(el('mediaScheduleInterval').value),priority:el('mediaSchedulePriority').valueAsNumber});
  });
  function renderSprint() {
    const sprint = workspace().revenueSprints?.[0];
    const form = el('revenueSprintForm');
    if (!sprint) { put('revenueSprintStatus','No sprint prepared.'); return; }
    const p = (data.projects || []).find(p=>p.id===sprint.projectId);
    const o = p?.objectives?.find(o=>o.id===sprint.objectiveId);
    const m = (data.missions || []).find(m=>m.id===sprint.researchMissionId);
    const start = sprint.preparedAtUtc.slice(0,10);
    const revenues = cash().filter(e=>e.business.toLowerCase()==='geoshift' && e.kind==='Revenue' && e.date>=start && e.date<=sprint.deadline && e.date<=today());
    put('revenueSprintStatus','Target '+sprint.deadline+' · Development: '+(o?.planningState || 'Objective missing')+
      ' · Research: '+(m?.status || 'Mission missing')+' · Owner-recorded GeoShift revenue: '+(revenues.length?usd(sum(revenues,'Revenue')):'not recorded'));
  }
  const sprintDate = new Date(); sprintDate.setUTCDate(sprintDate.getUTCDate()+14);
  el('revenueSprintDeadline').value = sprintDate.toISOString().slice(0,10);
  el('revenueSprintForm').addEventListener('submit', async e=>{
    e.preventDefault();
    const deadline=el('revenueSprintDeadline').value;
    if (!confirm('Prepare two inactive GeoShift work items for '+deadline+'? No AI call, GitHub write or money will be spent.')) return;
    await write('/api/business/revenue-sprint',{deadline,confirm:true});
  });
  el('revenueSprintCheck').addEventListener('click', async ()=>{
    const b=el('revenueSprintCheck');
    b.disabled=true;
    try {
      const result=await api('/api/business/revenue-sprint/readiness');
      const x=result.snapshot, missing=x.setup?.missing || [];
      put('revenueSprintReadiness',(x.registered ? 'GeoShift registered. ' : 'GeoShift not registered. ')+
        (x.workerConfigured?'Coding prerequisites configured. ':('Coding not configured. '+missing.join('; ')+'. '))+
        'Available estimated AI allowance: '+usd(result.funding.availableUsd)+'. '+result.funding.status+'. '+result.note);
    } catch(e){ put('revenueSprintReadiness','Readiness unavailable: '+e.message); }
    finally { b.disabled=false; }
  });
  function render(next) { data = next || {}; renderCash(); renderDevelopment(); renderSocial(); renderSchedules(); renderMedia(); renderSprint(); put('dailyBusinessReport',workspace().dailyReports?.[0]?.text || 'No saved daily briefing yet.'); }
  el('researchScheduleForm').addEventListener('submit',async e => {
    e.preventDefault();
    if (await write('/api/research-schedules',{name:el('scheduleName').value,objective:el('scheduleObjective').value,intervalHours:Number(el('scheduleInterval').value),priority:el('schedulePriority').valueAsNumber})) el('researchScheduleForm').reset();
  });
  el('researchArmForm').addEventListener('submit',async e => {
    e.preventDefault();
    const id=el('scheduleArmId').value, schedule=(data.researchSchedules || []).find(s=>s.id===id);
    if (!schedule || schedule.enabled) return;
    const runs=el('scheduleRuns').valueAsNumber, days=el('scheduleDays').valueAsNumber, resumeAfterRestart=el('scheduleRestart').checked;
    if (!confirm('Authorize '+schedule.name+' for up to '+runs+' paid research attempts over '+days+' days? '+(resumeAfterRestart?'Safe restart continuation enabled. ':'Stops on restart. ')+'Existing AI budget checks apply; no posting or purchases.')) return;
    await write('/api/research-schedules/'+encodeURIComponent(id)+'/arm',{confirm:true,runs,authorizationDays:days,resumeAfterRestart});
  });
  async function write(path, body, method='POST') {
    if (pending) return false;
    pending = true;
    try {
      await api(path,{method, body:method === 'DELETE' ? undefined : JSON.stringify(body)});
      await refresh(); notice('Saved to Archer’s local state.'); return true;
    } catch(e) { notice(e.message,true); return false; }
    finally { pending = false; }
  }
  el('businessMonth').value = today().slice(0,7);
  el('businessDate').value = today();
  el('businessMonth').addEventListener('change',renderCash);
  el('businessCashForm').addEventListener('submit',async e => {
    e.preventDefault();
    const date = el('businessDate').value;
    if (await write('/api/business/cash',{date,business:el('businessName').value,kind:el('businessKind').value,amountUsd:el('businessAmount').valueAsNumber,note:el('businessNote').value})) {
      el('businessAmount').value = ''; el('businessNote').value = ''; el('businessMonth').value = date.slice(0,7); renderCash();
    }
  });
  el('developmentRuleProject').addEventListener('change',loadDevelopment);
  el('developmentRulesForm').addEventListener('submit',async e => {
    e.preventDefault(); if (!project()) return;
    if (await write('/api/business/development',{projectId:project().id,pricingModel:el('developmentPriceModel').value,priceUsd:el('developmentPrice').valueAsNumber,priority:el('developmentRulePriority').valueAsNumber,dailyAttemptLimit:el('developmentRuleAttempts').valueAsNumber})) {
      loadDevelopment(); window.dispatchEvent(new Event('archer-business-rules-saved'));
    }
  });
  el('socialBudgetInput').addEventListener('input',() => { el('socialBudgetInput').dataset.edited = 'yes'; });
  el('socialBudgetForm').addEventListener('submit',async e => {
    e.preventDefault();
    if (await write('/api/business/social/budget',{monthlyBudgetUsd:el('socialBudgetInput').valueAsNumber})) {
      delete el('socialBudgetInput').dataset.edited; renderSocial();
    }
  });
  function clearSocial() { el('socialAccountForm').reset(); el('socialEditId').value=''; put('socialSaveAccount','Save account plan'); }
  el('socialCancelEdit').addEventListener('click',clearSocial);
  el('socialAccountForm').addEventListener('submit',async e => {
    e.preventDefault();
    if (await write('/api/business/social/accounts',{id:el('socialEditId').value || null,brand:el('socialBrand').value,platform:el('socialPlatform').value,handle:el('socialHandle').value,niche:el('socialNiche').value,monthlyBudgetUsd:el('socialAccountBudget').valueAsNumber})) clearSocial();
  });
  document.addEventListener('click',async e => {
    const pause=e.target.closest('[data-schedule-pause]'), remove=e.target.closest('[data-schedule-delete]');
    if (pause) await write('/api/research-schedules/'+encodeURIComponent(pause.dataset.schedulePause)+'/pause',{});
    if (remove && confirm('Remove schedule? Existing reports remain saved.')) await write('/api/research-schedules/'+encodeURIComponent(remove.dataset.scheduleDelete),null,'DELETE');
    const cashButton = e.target.closest('[data-cash-delete]'), edit = e.target.closest('[data-social-edit]'), del = e.target.closest('[data-social-delete]');
    if (cashButton && confirm('Remove this local cash record?')) await write('/api/business/cash/'+encodeURIComponent(cashButton.dataset.cashDelete),null,'DELETE');
    if (del && confirm('Remove this account plan? No platform account will be affected.')) {
      if (await write('/api/business/social/accounts/'+encodeURIComponent(del.dataset.socialDelete),null,'DELETE') && el('socialEditId').value===del.dataset.socialDelete) clearSocial();
    }
    if (edit) {
      const a = accounts().find(a => a.id === edit.dataset.socialEdit); if (!a) return;
      el('socialEditId').value=a.id; el('socialBrand').value=a.brand; el('socialPlatform').value=a.platform;
      el('socialHandle').value=a.handle; el('socialNiche').value=a.niche; el('socialAccountBudget').value=a.monthlyBudgetUsd;
      put('socialSaveAccount','Update account plan'); el('socialBrand').focus();
    }
  });

  // Browser-local presentation only. A model response never launches a page;
  // the owner must click a reference or issue an exact open-URL command.
  function safeUrl(value) {
    try {
      const u = new URL(value);
      if (u.protocol !== 'https:' || u.username || u.password || u.port ||
          !u.hostname.includes('.') || /^(?:\d|localhost$)/i.test(u.hostname) ||
          /\.(?:local|localhost|internal|test)$/i.test(u.hostname)) return null;
      return u.href;
    } catch { return null; }
  }
  async function detectDisplays() {
    if (!('getScreenDetails' in window)) { put('presentationStatus','This browser cannot enumerate screens. Open pages in a separate window and move them manually.'); return; }
    try {
      const details = await window.getScreenDetails(); screens = [...details.screens];
      const selector = el('presentationDisplay');
      selector.replaceChildren(new Option('Browser default',''));
      screens.forEach((s,i) => selector.add(new Option((s.label || 'Display '+(i+1))+(s.isPrimary?' (primary)':''),String(i))));
      selectedScreen = null;
      put('presentationStatus','Choose a display. Browser placement is best effort.');
      details.addEventListener('screenschange',() => { screens=[]; selectedScreen=null; selector.replaceChildren(new Option('Browser default','')); put('presentationStatus','Displays changed. Detect displays again.'); },{once:true});
    } catch { put('presentationStatus','Display permission unavailable. Use browser default or move the window manually.'); }
  }
  el('presentationDetect').addEventListener('click',detectDisplays);
  el('presentationDisplay').addEventListener('change',() => {
    selectedScreen = el('presentationDisplay').value === '' ? null : screens[Number(el('presentationDisplay').value)] || null;
    put('presentationStatus',selectedScreen ? 'Selected '+(selectedScreen.label || 'display')+'. Browser placement is best effort.' : 'Using browser default.');
  });
  function showSettings() {}
  function openReference(url) {
    const safe = safeUrl(url); if (!safe) return 'Only public-looking HTTPS links without credentials or custom ports are supported.';
    let features = 'popup,noopener,noreferrer';
    if (!selectedScreen) features += ',width=1100,height=760';
    if (selectedScreen) features += ',left='+Math.round(selectedScreen.availLeft)+',top='+Math.round(selectedScreen.availTop)+',width='+Math.round(selectedScreen.availWidth)+',height='+Math.round(selectedScreen.availHeight);
    // With noopener the return value may be null even for a successful open.
    // Do not claim success from that value. Provide a clickable fallback.
    window.open(safe,'_blank',features);
    return 'Requested a separate browser window. If it did not open, allow popups or use the link below.';
  }
  function fallbackLink(url) {
    const target = el('chatMessages'), box = document.createElement('div'), a = document.createElement('a');
    box.className='chat-message from-archer'; a.href=url; a.target='_blank'; a.rel='noopener noreferrer'; a.textContent=url;
    box.append(document.createTextNode('Presentation link: '),a); target.append(box); target.scrollTop=target.scrollHeight;
  }
  function referenceUrls(content) {
    return [...new Set((String(content || '').match(/https:\/\/[^\s<>"']+/g)||[]).map(s => safeUrl(s.replace(/[)\].,;!?]+$/,''))).filter(Boolean))].slice(0,5);
  }
  function tryPresentationCommand(message) {
    const direct = /^(?:(?:hey\s+)?archer[,!:]?\s+)?(?:please\s+)?(?:open|show)\s+(https:\/\/\S+?)(?:\s+on\s+(?:my\s+)?(?:other|second|presentation)\s+(?:screen|monitor|display))?$/i.exec(message);
    const contextual = /^(?:(?:hey\s+)?archer[,!:]?\s+)?(?:please\s+)?(?:open|show)\s+(?:me\s+)?(?:that|it|the\s+link|the\s+page)\s+on\s+(?:my\s+)?(?:other|second|presentation)\s+(?:screen|monitor|display)[.!?]*$/i.test(message);
    if (!direct && !contextual) return null;
    let url = direct?.[1];
    if (contextual) {
      const latest = [...(data.conversation || [])].reverse().find(e => e.role === 'assistant');
      const links = referenceUrls(latest?.content);
      if (links.length !== 1) {
        const reply = links.length ? 'There are several links in my last reply. Choose the one you want to show.' : 'My last reply has no HTTPS link. Give me the exact webpage address.';
        notice(reply); return reply;
      }
      url = links[0];
    }
    const safe = safeUrl(url); const result = openReference(url);
    notice(result,!safe); if (safe) fallbackLink(safe);
    return result;
  }
  function addReferenceButtons(container, conversation) {
    const messages = [...container.querySelectorAll('.chat-message')];
    conversation.forEach((entry,index) => {
      if (entry.role !== 'assistant') return;
      const candidates = referenceUrls(entry.content);
      if (!candidates.length || !messages[index]) return;
      const bar = document.createElement('div'); bar.className='workspace-reference-buttons';
      for (const url of candidates) {
        const button = document.createElement('button'); button.type='button'; button.className='button secondary';
        button.textContent='Show '+new URL(url).hostname; button.title=url;
        button.addEventListener('click',() => { notice(openReference(url)); }); bar.append(button);
      }
      messages[index].append(bar);
    });
  }
  window.ArcherBusinessWorkspace = {render,showSettings,tryPresentationCommand,addReferenceButtons};
  render(appState.data);
})();
