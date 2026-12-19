'use strict';
(() => {
  const $ = id => document.getElementById(id);
  const keys = globalThis.ArcherPocketDeviceKeys, api = globalThis.ArcherPrivatePocket;
  const terminal = new Set(['Completed','Interrupted','Limit reached','Conflict']);
  let auth, client, config, device, busy=false, connected=false, signedIn=false, pendingId=null, canWrite=false, canReview=false, canAcknowledge=false, assigning=false, sending=false, selectedTab='today';
  let rendered={}, todayDestination='work', projectOptions=[], historyOpen={};
  const say = text => { $('notice').textContent=text; };
  function controls() {
    $('logout').hidden=!signedIn; $('logout').disabled=busy;
    $('refresh').hidden=!connected; $('refresh').disabled=busy;
    $('login').hidden=signedIn || !auth; $('login').disabled=busy;
    $('prepare').hidden=!signedIn || !!device; $('prepare').disabled=busy;
    $('pairing').hidden=!signedIn || !device || connected;
    $('connect').disabled=busy; $('copy').disabled=busy;
    $('workspace').hidden=!connected; $('setup').hidden=connected;
    $('pending').hidden=!pendingId;
    $('pending-title').textContent=sending?'Sending message…':'Message status unknown';
    $('send').textContent=sending?'Sending…':assigning?'Assign':'Send';
    $('assign-toggle').disabled=busy||!connected||!canWrite||!!pendingId;
    $('new-work').disabled=$('assign-toggle').disabled;
    $('assign-toggle').textContent=assigning?'Back to chat':'Assign work';
    $('assign-toggle').setAttribute('aria-pressed',String(assigning));
    $('assignment-mode').hidden=!assigning;
    $('assignment-project').disabled=busy||!canWrite||!!pendingId;
    $('message').placeholder=assigning?'What should Archer accomplish?':'Message Archer…';
    $('message').maxLength=assigning?1000:3000;
    $('send').disabled=busy || !connected || !canWrite || !!pendingId || (assigning&&!projectOptions.length);
    $('message').disabled=busy || !canWrite || !!pendingId;
    $('receipt').disabled=busy || !connected || !canWrite;
    $('write-help').hidden=!connected || canWrite;
    // Local recovery never reissues a request. A read-only sign-in cannot
    // inspect the write-scoped receipt, but may explicitly clear local status.
    if(connected&&pendingId&&!canWrite&&!sending)$('discard').hidden=false;
    $('discard').disabled=busy;
  }
  function clearPrivate(preserveDraft=false) {
    connected=false;canWrite=false;canReview=false;canAcknowledge=false;rendered={};projectOptions=[];$('assignment-project').replaceChildren();
    if(!preserveDraft){assigning=false;historyOpen={};}
    $('work-summary').textContent='';$('work-count').hidden=true;$('work-count').textContent='';
    $('inbox-count').hidden=true;$('inbox-count').textContent='';$('daily-report-panel').hidden=true;
    for (const id of ['messages','assignments','research','alerts','briefing','work-digest','daily-report-date','daily-report-text','receipt-status']) $(id).replaceChildren();
    $('today-content').hidden=true;$('today-time').textContent='Not connected';
    for (const id of ['today-action','today-detail','today-completed','today-running','today-cost','today-cost-note','today-revenue','today-expense','today-queue','today-decisions','today-active','today-backlog']) $(id).replaceChildren();
    if(!preserveDraft)$('message').value='';
    if(preserveDraft)$('setup-message').textContent='Connection interrupted. Reconnect to continue; unsent text stays in this app session.';
    $('connection').textContent='Not connected';
    controls();
  }
  function item(parent, tag, text, cls) {
    const el=document.createElement(tag);el.textContent=typeof text==='string'?text:'';
    if(cls)el.className=cls;parent.append(el);return el;
  }
  function link(parent,candidate,label) {
    if(typeof candidate!=='string' || !/^https:\/\/github\.com\/[A-Za-z0-9-]{1,39}\/[A-Za-z0-9_.-]{1,100}\/pull\/[1-9][0-9]*$/.test(candidate))return;
    const a=item(parent,'a',label);a.href=candidate;a.target='_blank';a.rel='noopener noreferrer';
  }
  function shortTitle(value) {
    const full=typeof value==='string'?value.trim():'';
    if(!full)return 'Untitled assignment';
    const first=full.match(/^.*?[.!?](?=\s|$)/)?.[0]||full;
    return first.length<=112?first:first.slice(0,109).replace(/\s+\S*$/,'')+'…';
  }
  const statusLabels={
    'ready for review':'Ready for review','needs attention':'Needs attention',
    'CI passed; deliverables not yet confirmed':'Review evidence',
    'paused or awaiting approval':'Paused or awaiting approval',
    'checking PR description':'Checking review details','checking work':'Checking work',
    working:'Working',planning:'Planning',queued:'Queued',reassessing:'Reassessing',
    accepted:'Accepted',saved:'Saved'
  };
  function groupFor(status) {
    if(['ready for review','needs attention','paused or awaiting approval','CI passed; deliverables not yet confirmed'].includes(status))return 'review';
    if(['working','planning','queued','checking work','checking PR description','reassessing'].includes(status))return 'active';
    return 'history';
  }
  function changed(key, value) {
    const signature=JSON.stringify(value);
    if(Object.hasOwn(rendered,key)&&rendered[key]===signature)return false;
    rendered[key]=signature;return true;
  }
  const guid=x=>typeof x==='string'&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(x);
  function archive(parent,key,label) {
    const d=item(parent,'details','','history');d.open=historyOpen[key]===true;
    item(d,'summary',label);d.addEventListener('toggle',()=>{historyOpen[key]=d.open;});return d;
  }
  function openAssignment(id) {
    selectTab('work');
    if(guid(id))document.getElementById('assignment-'+id)?.scrollIntoView?.({block:'start'});
  }
  function assignmentCard(parent,a) {
      const el=item(parent,'article','','assignment');
      if(guid(a.id))el.id='assignment-'+a.id;
      const meta=item(el,'div','','assignment-meta');
      item(meta,'span',a.project,'muted');item(meta,'span',statusLabels[a.status]||a.status||'Unknown','status');
      const title=shortTitle(a.title);
      item(el,'h3',title);
      if(Number.isInteger(a.totalTasks)&&a.totalTasks>0&&Number.isInteger(a.verifiedTasks)&&a.verifiedTasks>=0&&a.verifiedTasks<=a.totalTasks) {
        const p=document.createElement('progress');p.max=a.totalTasks;p.value=a.verifiedTasks;p.setAttribute('aria-label','Verified tasks');el.append(p);
        item(el,'p',a.verifiedTasks+' of '+a.totalTasks+' tasks verified','muted');
      }
      if(a.status==='ready for review')link(el,a.reviewUrl,'Open draft on GitHub');
      const c=a.reviewCandidate;
      if(canReview&&a.status==='ready for review'&&c&&c.objectiveId===a.id&&
        [c.projectId,c.objectiveId,c.batchId].every(guid)&&/^[0-9a-f]{40}$/i.test(c.headSha)&&
        Number.isInteger(c.pullRequestNumber)&&c.pullRequestNumber>0&&['GeoShift','Archer'].some(repo=>a.reviewUrl==='https://github.com/GravyBets/'+repo+'/pull/'+c.pullRequestNumber)){
        const button=item(el,'button','Accept reviewed work','review-accept');
        button.addEventListener('click',()=>doWork(async()=>{
          if(!connected||!canReview)return;
          if(!window.confirm('Have you reviewed the exact GitHub draft? This marks the assignment accepted in Archer. It does not merge or deploy. Dependent work may become eligible under existing authorizations.'))return;
          const result=await client.acceptReview(c);
          if(result.status!=='Accepted')throw Error('Review unavailable');
          await refresh();say('Accepted in Archer. No code was merged or deployed.');
        },'Review status unavailable. Refresh before trying again.'));
      }else if(a.status==='ready for review'){
        item(el,'p',!canReview?'Phone acceptance is not enabled. Review the draft, then accept on the desktop.':
          'This draft is not eligible for phone acceptance. Check its evidence on the desktop.','muted');
      }
      if(a.status==='needs attention')link(el,a.inspectionUrl,'Inspect on GitHub');
      if(a.deliverableDetail||title!==a.title){
        const d=item(el,'details','');item(d,'summary','Assignment details');
        if(title!==a.title)item(d,'p',a.title);
        if(a.deliverableDetail)item(d,'p',a.deliverableDetail);
      }
  }
  const money=(v,n=2)=>typeof v==='number'&&Number.isFinite(v)?'$'+v.toFixed(n):'Not recorded';
  function renderToday(d) {
    if(!d||!Array.isArray(d.active)||!Array.isArray(d.decisions)||!Array.isArray(d.backlog)){
      $('today-content').hidden=true;$('today-time').textContent='Today summary unavailable. Open Work or Inbox.';return;
    }
    $('today-content').hidden=false;
    const when=new Date(d.asOfUtc);
    $('today-time').textContent=Number.isNaN(when.valueOf())?'Saved server records':'Updated '+when.toLocaleTimeString([],{hour:'numeric',minute:'2-digit'});
    $('today-action').textContent=d.recommendedAction;
    $('today-detail').textContent=d.reviewCount+' to review · '+d.blockedCount+' blocked · '+d.alertCount+' alerts';
    $('today-completed').textContent=String(d.researchCompleted24Hours);
    $('today-running').textContent=d.activeCount+' / '+d.queuedCount;
    $('today-cost').textContent=typeof d.estimatedAi24HoursUsd==='number'?money(d.estimatedAi24HoursUsd,4):'Unknown';
    $('today-cost-note').textContent=d.unpricedAi24Hours>0?d.unpricedAi24Hours+' unpriced requests':'Local estimate';
    $('today-revenue').textContent=money(d.recordedRevenueUsd);
    $('today-expense').textContent='Expenses: '+money(d.recordedExpensesUsd);
    $('today-queue').textContent=d.queuedCount+' authorized · '+d.savedCount+' saved or waiting';
    todayDestination=(pendingId||d.unresolvedMessages>0)?'chat':(d.reviewCount||d.blockedCount)?'work':d.alertCount?'inbox':'work';
    $('today-open').textContent=todayDestination==='chat'?'Open conversation':todayDestination==='inbox'?'Open inbox':'View work';
    function list(id,rows,empty) {
      const parent=$(id);parent.replaceChildren();
      if(!rows.length){item(parent,'p',empty,'muted');return;}
      for(const row of rows){
        const card=item(parent,'article','','today-row');
        const meta=item(card,'div','','assignment-meta');item(meta,'span',row.project,'muted');item(meta,'span',row.status,'status');
        item(card,'h3',shortTitle(row.title));
        if(Number.isInteger(row.total)&&row.total>0&&Number.isInteger(row.verified)&&row.verified>=0&&row.verified<=row.total){
          const bar=document.createElement('progress');bar.max=row.total;bar.value=row.verified;bar.setAttribute('aria-label','Recorded completed steps');card.append(bar);
          item(card,'p',row.verified+' of '+row.total+' steps','muted');
        }
        const b=item(card,'button','Open assignment','secondary');b.addEventListener('click',()=>openAssignment(row.id));
      }
    }
    list('today-decisions',d.decisions,'No recorded work decisions waiting.');
    list('today-active',d.active,'No running assignments recorded.');
    list('today-backlog',d.backlog,'No saved or queued work.');
  }
  function render(data) {
    if(!['conversation','assignments','research','alerts'].every(k=>Array.isArray(data?.[k])))throw Error('Invalid overview');
    if(changed('projects',data.projects??[])){
      const previous=$('assignment-project').value;
      projectOptions=(Array.isArray(data.projects)?data.projects:[]).filter(p=>typeof p.name==='string'&&p.name.trim()&&!p.paused);
      $('assignment-project').replaceChildren();
      for(const project of projectOptions){const opt=item($('assignment-project'),'option',project.name);opt.value=project.name;}
      if(projectOptions.some(p=>p.name===previous))$('assignment-project').value=previous;
      else $('assignment-project').value=projectOptions[0]?.name||'';
    }
    if(changed('conversation',data.conversation)){
      const messages=$('messages');
      const nearBottom=messages.scrollHeight-messages.scrollTop-messages.clientHeight<80;
      const scroll=messages.scrollTop;messages.replaceChildren();
      for(const m of data.conversation) {
        const el=item(messages,'div','',m.role==='user'?'bubble owner':'bubble');
        item(el,'small',m.role==='user'?'YOU':'ARCHER');item(el,'div',m.content);
      }
      if(!data.conversation.length)item(messages,'p','No conversations yet.','muted');
      messages.scrollTop=nearBottom?messages.scrollHeight:scroll;
    }
    if(changed('assignments',[data.assignments,canReview])){
      const assignments=$('assignments');assignments.replaceChildren();
      const groups={review:[],active:[],waiting:[],history:[]};
      for(const a of data.assignments.slice().reverse())groups[a.status==='accepted'?'history':groupFor(a.status)==='history'?'waiting':groupFor(a.status)].push(a);
      const review=groups.review.length, active=groups.active.length;
      $('work-summary').textContent=review+' to review · '+active+' in progress or queued';
      $('work-count').textContent=String(review);$('work-count').hidden=review===0;
      if(review){item(assignments,'h3','Review and decisions','group-heading');for(const a of groups.review)assignmentCard(assignments,a);}
      if(active){item(assignments,'h3','In progress','group-heading');for(const a of groups.active)assignmentCard(assignments,a);}
      if(groups.waiting.length){const d=archive(assignments,'waiting','Saved for later ('+groups.waiting.length+')');
        for(const a of groups.waiting)assignmentCard(d,a);}
      if(groups.history.length){const d=archive(assignments,'work','Completed work history ('+groups.history.length+')');
        for(const a of groups.history)assignmentCard(d,a);}
      if(!data.assignments.length)item(assignments,'p','No recorded development assignments.','muted');
    }
    if(changed('research',data.research)){
      const research=$('research');research.replaceChildren();
      const finished=data.research.filter(r=>r.completed===true||r.status==='Completed');
      const ongoing=data.research.filter(r=>!finished.includes(r));
      if(ongoing.length)item(research,'h3','Research in progress','group-heading');
      const past=finished.length?archive(research,'research','Completed research history ('+finished.length+')'):null;
      for(const r of [...ongoing,...finished]){const el=item(finished.includes(r)?past:research,'article','','entry');item(el,'h3',r.title);item(el,'p',r.status,'status');
        if(r.findings){const d=item(el,'details','');item(d,'summary','Read findings');item(d,'p',r.findings);}}
      
    }
    if(changed('alerts',[data.alerts,canAcknowledge])){
      const alerts=$('alerts');alerts.replaceChildren();
      const current=data.alerts.filter(a=>!a.resolvedAtUtc&&!a.acknowledgedAtUtc&&a.priority!=='Information');
      const history=data.alerts.filter(a=>!current.includes(a));
      $('inbox-count').textContent=String(current.length);$('inbox-count').hidden=current.length===0;
      function show(parent,a,actionable=false){const el=item(parent,'article','','entry');item(el,'h3',a.title);
        item(el,'p',a.resolvedAtUtc?'Resolved':a.acknowledgedAtUtc?'Seen':a.priority,'muted');
        item(el,'p',a.summary);
        if(actionable&&guid(a.objectiveId)){
          const open=item(el,'button','Open assignment','secondary');
          open.addEventListener('click',()=>openAssignment(a.objectiveId));
        }
        if(actionable&&canAcknowledge&&guid(a.id)){
          const clear=item(el,'button','Mark seen','secondary');
          clear.addEventListener('click',()=>doWork(async()=>{
            if(!connected||!canAcknowledge)return;
            if(a.priority==='UrgentReview'&&!confirm('Move this urgent alert to history? Its underlying issue remains open.'))return;
            const result=await client.acknowledge(a.id);
            if(result.status!=='Acknowledged')throw Error('Acknowledgment unavailable');
            await refresh();say('Alert moved to history. Any underlying task or issue remains open.');
          },'Could not confirm alert status. Refresh before trying again.'));
        }
      }
      if(current.length)item(alerts,'h3','Needs attention','group-heading');
      for(const a of current)show(alerts,a,true);
      if(current.length&&!canAcknowledge)item(alerts,'p','Alert actions are not available with this connection.','muted');
      if(!current.length)item(alerts,'p','No recorded decisions waiting.','muted');
      if(history.length){const d=archive(alerts,'inbox','Notification history ('+history.length+')');for(const a of history)show(d,a);}
    }
    if(changed('briefing',data.overnightSummary))$('briefing').textContent=data.overnightSummary||'No recent work summary available.';
    if(changed('workDigest',data.workSummary??null))$('work-digest').textContent=typeof data.workSummary==='string'?data.workSummary:'';
    if(changed('dailyReport',data.latestDailyReport??null)){
      const report=data.latestDailyReport;
      const valid=typeof report?.text==='string'&&typeof report.localDay==='string'&&/^\d{4}-\d{2}-\d{2}$/.test(report.localDay);
      $('daily-report-panel').hidden=!valid;
      $('daily-report-date').textContent=valid?'Saved report · '+report.localDay:'';
      $('daily-report-text').textContent=valid?report.text:'';
    }
  }
  async function discover() {
    // Config contains only public OAuth identifiers and an enrollment flag.
    // Never accept a user-provided API destination.
    if(!isSecureContext || location.protocol!=='https:' || !/^[a-z0-9][a-z0-9.-]+\.ts\.net$/.test(location.hostname) || location.port)
      throw Error('Private HTTPS required');
    config=await api.json(await fetch('/pocket-config.json',{cache:'no-store',credentials:'omit',redirect:'error',referrerPolicy:'no-referrer'}),8192);
    if(!/^[a-z0-9][a-z0-9.-]+\.auth0\.com$/.test(config.domain)||! /^[A-Za-z0-9_-]{12,128}$/.test(config.clientId)||
       config.audience!=='https://archer.example/api/dev'||typeof config.enrollmentOnly!=='boolean')throw Error('Invalid setup');
  }
  async function refresh() {
    if(!signedIn||!device)return;
    await discover();
    if(config.enrollmentOnly){clearPrivate();$('setup-message').textContent='Waiting for your server to approve this device.';return;}
    const view=await client.overview();canWrite=view.canWrite===true;canAcknowledge=view.canAcknowledge===true;canReview=config.reviewEnabled===true&&view.canReview===true;
    const prior=pendingId;pendingId=await api.pending('get')||null;render(view);renderToday(view.today);
    connected=true;$('connection').textContent=(canWrite?'Chat ready':'Read only')+' · '+new Date().toLocaleTimeString([],{hour:'numeric',minute:'2-digit'});
    if(prior!==pendingId||!pendingId){$('receipt-status').textContent='';$('discard').hidden=true;}
    controls();
  }
  async function doWork(fn,failed) {
    if(busy)return;busy=true;controls();say('');
    try{await fn();}catch(error){
      const status=Number.isInteger(error?.httpStatus) && error.httpStatus>=400 && error.httpStatus<=599
        ? ' (HTTP '+error.httpStatus+')' : '';
      say(failed+status);
    }finally{busy=false;controls();}
  }
  async function setupDevice() {
    device=await keys.read();
    if(!device){$('setup-message').textContent='Prepare this device once, from the installed Home Screen app.';return;}
    $('fingerprint').textContent=await api.fingerprint(device);
    $('setup-message').textContent='Device key saved. Server approval is still required.';
    try{await refresh();}catch{clearPrivate();say('Not connected yet. Check your private network, owner sign-in and device approval.');}
  }
  async function start() {
    try {
      if(!api||!keys||!globalThis.auth0)throw Error('Missing assets');
      await discover();
      auth=await globalThis.auth0.createAuth0Client({
        domain:config.domain,clientId:config.clientId,cacheLocation:'memory',useRefreshTokens:false,
        authorizationParams:{audience:config.audience,scope:'openid profile email conversation:read conversation:write'+(config.reviewEnabled===true?' review:accept':''),redirect_uri:location.origin+'/'}
      });
      const query=new URLSearchParams(location.search);
      if(query.has('error')||query.has('code')||query.has('state')){
        try{if(query.has('error')||!query.has('code')||!query.has('state'))throw Error('Sign-in failed');await auth.handleRedirectCallback();}
        finally{history.replaceState(null,'','/');}
      }
      signedIn=await auth.isAuthenticated();
      if(signedIn){
        client=api.create(()=>auth.getTokenSilently(),()=>keys.read());
        $('connection').textContent='Signed in · checking device';await setupDevice();
      }else $('connection').textContent='Sign in required';
    }catch{
      clearPrivate();history.replaceState(null,'','/');say('Could not connect. Verify the private HTTPS service and Auth0 settings, then try signing in again.');
    }finally{controls();}
  }
  $('login').addEventListener('click',()=>doWork(()=>auth.loginWithRedirect(),'Sign-in could not open.'));
  $('logout').addEventListener('click',()=>doWork(async()=>{
    clearPrivate();signedIn=false;device=null;controls();
    await auth.logout({logoutParams:{returnTo:location.origin+'/'}});
  },'Sign-out interrupted. Close this app and sign out of Auth0.'));
  $('prepare').addEventListener('click',()=>doWork(async()=>{
    if(!signedIn||device)return;
    device=await keys.create();
    if(!await keys.selfTest(device))throw Error('Device proof failed');
    await setupDevice();
  },'Device key could not be prepared. No access was granted.'));
  $('copy').addEventListener('click',()=>doWork(()=>navigator.clipboard.writeText($('fingerprint').textContent),'Select and copy the fingerprint manually.'));
  for(const id of ['connect','refresh'])$(id).addEventListener('click',()=>doWork(async()=>{
    try{await refresh();}catch(e){clearPrivate(e?.httpStatus!==401&&e?.httpStatus!==403);throw e;}
  },'Could not refresh. Verify your device and sign-in.'));
  $('assign-toggle').addEventListener('click',()=>{
    if(!busy&&connected&&canWrite&&!pendingId){assigning=!assigning;controls();}
  });
  $('new-work').addEventListener('click',()=>{
    if(!busy&&connected&&canWrite&&!pendingId){selectTab('chat');assigning=true;controls();}
  });
  $('composer').addEventListener('submit',e=>{
    e.preventDefault();
    void doWork(async()=>{
      if(!connected||!canWrite||pendingId)return;
      const original=$('message').value.trim();
      const project=projectOptions.find(p=>p.name===$('assignment-project').value);
      const assignment=assigning;
      if(assignment&&(!project||original.length<15||original.length>1000||/[\x00-\x1f\x7f]/.test(original))){
        say('Choose a project and describe one result in 15–1,000 characters on one line.');return;
      }
      const message=assignment?'Work on '+project.name+': '+original:original;
      if(!message||message.length>3000)return;
      // Persist the request ID before the only paid-capable network action.
      const id=crypto.randomUUID();
      try{await api.pending('add',id);}catch{
        pendingId=await api.pending('get').catch(()=>null)||null;
        say('Message not sent. Receipt storage is unavailable or another message is pending. Your text is still here.');
        return;
      }
      pendingId=id;sending=true;controls();
      $('message').value='';
      let result;
      try{result=await client.send(message,id);}
      catch(error){
        if(!error?.notSubmitted)throw error;
        // Only delete the reservation we created, and only if the actual
        // signed message request was never attempted. A legacy unresolved
        // ID must survive even if the current token cannot send messages.
        await api.pending('delete',id);pendingId=await api.pending('get')||null;
        $('message').value=original;
        if(error.httpStatus===403)canWrite=false;
        say(error.httpStatus===403
          ? 'Message not sent: write authorization was rejected. Refresh or sign in again. If this persists, check Auth0 write access.'
          : 'Message not sent: could not prepare a secure request. Your text is still here.');
        return;
      }finally{sending=false;controls();}
      if(!terminal.has(result.status)){say('Request may still be running. Check message status.');return;}
      await api.pending('delete',id);pendingId=null;assigning=false;
      try{await refresh();}catch(e){clearPrivate(e?.httpStatus!==401&&e?.httpStatus!==403);say('Archer reported '+result.status+'. Conversation refresh failed. Reconnect to see the saved result; no automatic resend.');return;}
      $('messages').scrollTop=$('messages').scrollHeight;
      say(result.status==='Completed'?'':'Archer reported: '+result.status+'. No automatic retry.');
    },'Message may have been received. Check message status; do not resend.');
  });
  $('receipt').addEventListener('click',()=>doWork(async()=>{
    if(!connected||!canWrite||!pendingId)return;
    const id=pendingId;
    let result;
    try{result=await client.receipt(id);}
    catch(error){
      $('receipt-status').textContent='Archer could not confirm this message. Check the conversation before clearing this status. No message was resent.';
      $('discard').hidden=false;
      throw error;
    }
    $('receipt-status').textContent=result.status||'Unknown';
    if(terminal.has(result.status)){await api.pending('delete',id);pendingId=null;
      try{await refresh();}catch(e){clearPrivate(e?.httpStatus!==401&&e?.httpStatus!==403);say('Receipt: '+result.status+'. Conversation refresh failed. Reconnect for the saved result; no automatic resend.');return;}say('Receipt: '+result.status);}
    else if(result.status==='Not found'){$('discard').hidden=false;$('receipt-status').textContent='No receipt yet. Wait and check again before clearing.';}
  },'Receipt check failed. Request ID retained; no message was resent.'));
  $('discard').addEventListener('click',()=>doWork(async()=>{
    if(!pendingId||!confirm('Clear the local message status? The original request may still finish. Check your conversation before sending the same message again. This does not resend or cancel it.'))return;
    await api.pending('delete',pendingId);pendingId=await api.pending('get')||null;$('discard').hidden=true;say('Receipt cleared. No message resent.');
  },'Unable to clear the receipt.'));
  // Read-only refresh while attending to work. Never retry a message or
  // receipt automatically; changed sections alone are re-rendered.
  async function refreshVisible(){
    if(busy||!connected||!signedIn||document.hidden||selectedTab==='chat')return;
    busy=true;controls();
    try{await refresh();}catch(e){
      clearPrivate(e?.httpStatus!==401&&e?.httpStatus!==403);say('Could not refresh. Check your private connection and sign in again.');
    }finally{busy=false;controls();}
  }
  function selectTab(tabName){
    if(!['today','chat','work','inbox'].includes(tabName))return;
    selectedTab=tabName;
    for(const other of document.querySelectorAll('nav button'))other.setAttribute('aria-selected',String(other.dataset.tab===selectedTab));
    for(const tab of document.querySelectorAll('.tab'))tab.hidden=tab.id!==selectedTab;
    if(selectedTab==='chat')$('messages').scrollTop=$('messages').scrollHeight;
    else void refreshVisible();
  }
  for(const b of document.querySelectorAll('nav button'))b.addEventListener('click',()=>selectTab(b.dataset.tab));
  $('today-open').addEventListener('click',()=>selectTab(todayDestination));
  document.addEventListener('visibilitychange',()=>{if(!document.hidden)void refreshVisible();});
  setInterval(()=>void refreshVisible(),45_000);
  // Never restore sensitive content from the back-forward cache after logout.
  addEventListener('pagehide',clearPrivate);
  addEventListener('pageshow',event=>{if(event.persisted)location.reload();});
  void start();
})();


