'use strict';
(() => {
  const $ = id => document.getElementById(id);
  const keys = globalThis.ArcherPocketDeviceKeys, api = globalThis.ArcherPrivatePocket;
  const terminal = new Set(['Completed','Interrupted','Limit reached','Conflict']);
  let auth, client, config, device, busy=false, connected=false, signedIn=false, pendingId=null, canWrite=false;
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
    $('send').disabled=busy || !connected || !canWrite || !!pendingId;
    $('message').disabled=busy || !canWrite || !!pendingId;
    $('receipt').disabled=busy || !connected || !canWrite;
    $('write-help').hidden=!connected || canWrite;
    $('discard').disabled=busy;
  }
  function clearPrivate() {
    connected=false;canWrite=false;
    for (const id of ['messages','assignments','research','alerts','briefing','receipt-status']) $(id).replaceChildren();
    $('message').value=''; $('connection').textContent='Not connected';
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
  function render(data) {
    if(!['conversation','assignments','research','alerts'].every(k=>Array.isArray(data?.[k])))throw Error('Invalid overview');
    const messages=$('messages'); messages.replaceChildren();
    for(const m of data.conversation) {
      const el=item(messages,'div','',m.role==='user'?'bubble owner':'bubble');
      item(el,'small',m.role==='user'?'YOU':'ARCHER');item(el,'div',m.content);
    }
    if(!data.conversation.length)item(messages,'p','No conversations yet.','muted');
    messages.scrollTop=messages.scrollHeight;
    const assignments=$('assignments');assignments.replaceChildren();
    for(const a of data.assignments.slice().reverse()) {
      const el=item(assignments,'article','','assignment');
      item(el,'p',a.project,'muted');item(el,'h3',a.title);item(el,'p',a.status,'status');
      if(Number.isInteger(a.totalTasks)&&a.totalTasks>0&&Number.isInteger(a.verifiedTasks)&&a.verifiedTasks>=0&&a.verifiedTasks<=a.totalTasks) {
        const p=document.createElement('progress');p.max=a.totalTasks;p.value=a.verifiedTasks;p.setAttribute('aria-label','Verified tasks');el.append(p);
        item(el,'p',a.verifiedTasks+' of '+a.totalTasks+' tasks verified','muted');
      }
      if(a.deliverableDetail){const d=item(el,'details','');item(d,'summary','Details');item(d,'p',a.deliverableDetail);}
      if(a.status==='ready for review')link(el,a.reviewUrl,'Review on GitHub');
      if(a.status==='needs attention')link(el,a.inspectionUrl,'Inspect on GitHub');
    }
    if(!data.assignments.length)item(assignments,'p','No recorded development assignments.','muted');
    const research=$('research');research.replaceChildren();
    for(const r of data.research){const el=item(research,'article','','entry');item(el,'h3',r.title);item(el,'p',r.status,'status');
      if(r.findings){const d=item(el,'details','');item(d,'summary','Read findings');item(d,'p',r.findings);}}
    if(!data.research.length)item(research,'p','No conversational research to show.','muted');
    const alerts=$('alerts');alerts.replaceChildren();
    for(const a of data.alerts){const el=item(alerts,'article','','entry');item(el,'h3',a.title);item(el,'p',a.priority,'muted');item(el,'p',a.summary);}
    if(!data.alerts.length)item(alerts,'p','No recorded alerts.','muted');
    $('briefing').textContent=data.overnightSummary||'No briefing available.';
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
    const view=await client.overview();render(view);canWrite=view.canWrite===true;
    pendingId=await api.pending('get')||null;
    connected=true;$('connection').textContent='Connected · '+new Date().toLocaleTimeString([],{hour:'numeric',minute:'2-digit'});
    $('receipt-status').textContent='';$('discard').hidden=true;controls();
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
        authorizationParams:{audience:config.audience,scope:'openid profile email conversation:read conversation:write',redirect_uri:location.origin+'/'}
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
    try{await refresh();}catch(e){clearPrivate();throw e;}
  },'Could not refresh. Verify your device and sign-in.'));
  $('composer').addEventListener('submit',e=>{
    e.preventDefault();
    void doWork(async()=>{
      if(!connected||!canWrite||pendingId)return;
      const message=$('message').value.trim();if(!message||message.length>3000)return;
      // Persist the request ID before the only paid-capable network action.
      const id=crypto.randomUUID();await api.pending('add',id);pendingId=id;controls();
      $('message').value='';
      let result;
      try{result=await client.send(message,id);}
      catch(error){
        if(!error?.notSubmitted)throw error;
        // Only delete the reservation we created, and only if the actual
        // signed message request was never attempted. A legacy unresolved
        // ID must survive even if the current token cannot send messages.
        await api.pending('delete',id);pendingId=await api.pending('get')||null;
        $('message').value=message;
        if(error.httpStatus===403)canWrite=false;
        say(error.httpStatus===403
          ? 'Message not sent: write authorization was rejected. Refresh or sign in again. If this persists, check Auth0 write access.'
          : 'Message not sent: could not prepare a secure request. Your text is still here.');
        return;
      }
      if(!terminal.has(result.status)){say('Request may still be running. Check message status.');return;}
      await api.pending('delete',id);pendingId=null;await refresh();
      say(result.status==='Completed'?'':'Archer reported: '+result.status+'. No automatic retry.');
    },'Message may have been received. Check message status; do not resend.');
  });
  $('receipt').addEventListener('click',()=>doWork(async()=>{
    if(!connected||!canWrite||!pendingId)return;
    const id=pendingId;const result=await client.receipt(id);$('receipt-status').textContent=result.status||'Unknown';
    if(terminal.has(result.status)){await api.pending('delete',id);pendingId=null;await refresh();say('Receipt: '+result.status);}
    else if(result.status==='Not found'){$('discard').hidden=false;$('receipt-status').textContent='No receipt yet. Wait and check again before clearing.';}
  },'Receipt check failed. Request ID retained; no message was resent.'));
  $('discard').addEventListener('click',()=>doWork(async()=>{
    if(!pendingId||!confirm('Clear this unresolved receipt? The server may still process the original request. This does not resend or cancel it.'))return;
    await api.pending('delete',pendingId);pendingId=await api.pending('get')||null;$('discard').hidden=true;say('Receipt cleared. No message resent.');
  },'Unable to clear the receipt.'));
  for(const b of document.querySelectorAll('nav button'))b.addEventListener('click',()=>{
    for(const other of document.querySelectorAll('nav button'))other.setAttribute('aria-selected',String(other===b));
    for(const tab of document.querySelectorAll('.tab'))tab.hidden=tab.id!==b.dataset.tab;
  });
  // Never restore sensitive content from the back-forward cache after logout.
  addEventListener('pagehide',clearPrivate);
  addEventListener('pageshow',event=>{if(event.persisted)location.reload();});
  void start();
})();
