import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {webcrypto} from 'node:crypto';
import vm from 'node:vm';
const crypto=webcrypto;
const code=readFileSync(new URL('../Archer.PrivateGateway/pocket/private-client.js',import.meta.url),'utf8');
const ctx={crypto,TextEncoder,TextDecoder,Uint8Array,btoa,AbortController,setTimeout,clearTimeout,fetch:globalThis.fetch};
vm.createContext(ctx);vm.runInContext(code,ctx);
const api=ctx.ArcherPrivatePocket;
const pair=await crypto.subtle.generateKey({name:'ECDSA',namedCurve:'P-256'},false,['sign','verify']);
const raw=new Uint8Array(await crypto.subtle.exportKey('raw',pair.publicKey));
const hex=b=>Buffer.from(b).toString('hex').toUpperCase();
assert.equal(await api.fingerprint(pair),hex(await crypto.subtle.digest('SHA-256',raw)));
const calls=[];let mismatch=false;let fail=false;let challenge;let canWrite=true;let denyChallenge=false;let denyOperation=false;
const reply=(obj,status=200)=>new Response(JSON.stringify(obj),{status,headers:{'content-type':'application/json'}});
const fetcher=async (path,req)=>{
  calls.push(path);
  assert.equal(req.credentials,'omit');assert.equal(req.redirect,'error');assert.equal(req.cache,'no-store');
  assert.equal(req.headers.Authorization,'Bearer test-only-token');
  if(path==='/v1/challenge'){
    if(denyChallenge)return reply({error:'synthetic sensitive response'},403);
    challenge={...JSON.parse(req.body),ticket:'A'.repeat(48),nonce:'B'.repeat(64),canWrite};
    return reply(mismatch?{...challenge,path:'/api/state'}:challenge);
  }
  assert.equal(path,challenge.path);assert.equal(req.method,challenge.method);
  assert.equal(hex(await crypto.subtle.digest('SHA-256',new TextEncoder().encode(req.body||''))),challenge.bodyHash);
  assert.equal(req.headers['X-Archer-Ticket'],challenge.ticket);
  assert.deepEqual(Buffer.from(req.headers['X-Archer-Key'],'base64'),Buffer.from(raw));
  const payload=['ARCHER_PRIVATE_V1',challenge.ticket,challenge.nonce,challenge.method,challenge.path,challenge.bodyHash].join('\n');
  assert(await crypto.subtle.verify({name:'ECDSA',hash:'SHA-256'},pair.publicKey,Buffer.from(req.headers['X-Archer-Proof'],'base64'),new TextEncoder().encode(payload)));
  if(fail)throw new Error('synthetic disconnect');
  if(denyOperation)return reply({error:'synthetic sensitive response'},403);
  return reply(path==='/v1/overview'?{conversation:[],assignments:[],research:[],alerts:[]}:{status:'Completed'});
};
const c=api.create(async()=> 'test-only-token',async()=>pair,fetcher);
assert.equal((await c.overview()).conversation.length,0);
assert.equal((await c.overview()).canWrite,true);
calls.splice(0,2);
const id='12345678-1234-4234-8234-123456789abc';
assert.equal((await c.send('hello',id)).status,'Completed');
assert.equal((await c.receipt(id)).status,'Completed');
assert.deepEqual(calls,['/v1/challenge','/v1/overview','/v1/challenge','/v1/message','/v1/challenge','/v1/receipt']);
mismatch=true;await assert.rejects(c.overview());assert.equal(calls.at(-1),'/v1/challenge');
mismatch=false;fail=true;
const before=calls.length;await assert.rejects(c.send('one attempt',id),e=>!e.notSubmitted);assert.equal(calls.length,before+2);
assert.equal(calls.at(-1),'/v1/message');
fail=false;denyChallenge=true;
const beforeDenied=calls.length;
await assert.rejects(c.send('not delivered',id),e=>e.notSubmitted===true&&e.httpStatus===403&&!e.message.includes('sensitive'));
assert.deepEqual(calls.slice(beforeDenied),['/v1/challenge']);
denyChallenge=false;denyOperation=true;
await assert.rejects(c.send('uncertain',id),e=>!e.notSubmitted&&e.httpStatus===403&&!e.message.includes('sensitive'));
assert.equal(calls.at(-1),'/v1/message');
denyOperation=false;canWrite=false;
assert.equal((await c.overview()).canWrite,false);
canWrite=undefined;
assert.equal((await c.overview()).canWrite,false);
await assert.rejects(api.json(reply({data:'x'.repeat(8192)}),100));
await assert.rejects(api.json(reply({error:'denied'},403)));
const reviewStart=calls.length;
const review={projectId:id,objectiveId:id,batchId:id,headSha:'a'.repeat(40)};
await c.acceptReview(review);
assert.deepEqual(calls.slice(reviewStart),['/v1/challenge','/v1/review']);
assert.equal((await c.overview()).canReview,false);
const ackStart=calls.length;
await c.acknowledge(id);
assert.deepEqual(calls.slice(ackStart),['/v1/challenge','/v1/acknowledge']);
assert.equal((await c.overview()).canAcknowledge,false);
console.log('PASS: Dedicated signed review route, default review capability denied');
console.log('PASS: Browser device raw P-256 fingerprint, exact signed route/body, same-origin no-cache requests, challenge rejection, size bounds and no automatic paid retry');

// Exercise the actual app's submit/refresh/receipt handlers with a minimal
// DOM and synthetic connection. No device, token or message leaves this test.
const appCode=readFileSync(new URL('../Archer.PrivateGateway/pocket/pocket.js',import.meta.url),'utf8');
const html=readFileSync(new URL('../Archer.PrivateGateway/pocket/index.html',import.meta.url),'utf8');
async function uiHarness({saved=null,write=true,sendFailure,receiptFailure,assignments=[],projects=[],alerts=[],research=[],ack=false,today=null,refreshFailure=null}={}){
  let stored=saved, sends=0, receipts=0, reads=0, allowWrite=write, blockedSend=sendFailure, lastMessage=null, acknowledgments=0; const intervals=[];
  const elements=new Map([...html.matchAll(/\bid="([^"]+)"/g)].map(m=>[m[1],element()]));
  function element(tag='div'){return {tag,textContent:'',value:'',hidden:true,disabled:false,handlers:{},children:[],dataset:{},
    addEventListener(name,fn){this.handlers[name]=fn;},replaceChildren(){this.textContent='';this.children=[];},append(node){this.children.push(node);},setAttribute(){}};}
  const buttons=['today','chat','work','inbox'].map(tab=>Object.assign(element('button'),{dataset:{tab}}));
  const view=()=>({conversation:[],assignments,projects,research,alerts,canWrite:allowWrite,canAcknowledge:ack&&allowWrite,today});
  const privateApi={json:async()=>({domain:'fixture.auth0.com',clientId:'fixture_client_id',audience:'https://archer.example/api/dev',enrollmentOnly:false}),
    fingerprint:async()=> 'A'.repeat(64),
    create:()=>({overview:async()=>{reads++;if(refreshFailure)throw refreshFailure;return view();},send:async(message)=>{lastMessage=message;sends++;if(blockedSend)throw blockedSend;return {status:'Completed'};},
      acknowledge:async(id)=>{acknowledgments++;const a=alerts.find(a=>a.id===id);assert(a);a.acknowledgedAtUtc='2026-12-18T13:00:00Z';return {status:'Acknowledged'};},
      receipt:async()=>{receipts++;if(receiptFailure)throw receiptFailure;return {status:'Not found'};}}),
    pending:async(method,id)=>{if(method==='get')return stored;if(method==='add'){assert.equal(stored,null);stored=id;}if(method==='delete'&&stored===id)stored=null;}
  };
  const sandbox={crypto,URLSearchParams,document:{getElementById:id=>elements.get(id),createElement:element,querySelectorAll:q=>q==='nav button'?buttons:[],addEventListener(){},hidden:false},
    isSecureContext:true,location:{protocol:'https:',hostname:'archer.fixture.ts.net',port:'',origin:'https://archer.fixture.ts.net',search:''},
    history:{replaceState(){}},fetch:async()=>({}),addEventListener(){},setInterval:fn=>intervals.push(fn),confirm:()=>true,
    ArcherPocketDeviceKeys:{read:async()=>pair},ArcherPrivatePocket:privateApi,
    auth0:{createAuth0Client:async()=>({isAuthenticated:async()=>true,getTokenSilently:async()=> 'fixture'})}};
  vm.createContext(sandbox);vm.runInContext(appCode,sandbox);
  const el=id=>elements.get(id);
  const settle=()=>new Promise(resolve=>setImmediate(resolve));
  await settle();assert.equal(el('workspace').hidden,false);
  async function click(id,event='click'){el(id).handlers[event]({preventDefault(){}});await settle();}
  return {el,click,lastMessage:()=>lastMessage,acknowledgments:()=>acknowledgments,settle,counts:()=>({stored,sends,receipts}),write:value=>{allowWrite=value;},
    sendFailure:value=>{blockedSend=value;},refreshFailure:value=>{refreshFailure=value;},reads:()=>reads,refreshTick:async()=>{intervals[0]();await settle();},tab:async(name)=>{buttons.find(b=>b.dataset.tab===name).handlers.click();await settle();}};
}
const unsubmitted=Object.assign(new Error('denied'),{notSubmitted:true,httpStatus:403});
const ui=await uiHarness({sendFailure:unsubmitted});
ui.el('message').value='my unsent text';
await ui.click('composer','submit');
assert.equal(ui.counts().stored,null);
assert.equal(ui.el('message').value,'my unsent text');
assert.equal(ui.el('pending').hidden,true);
assert.equal(ui.el('send').disabled,true);
assert.match(ui.el('notice').textContent,/Message not sent/);
ui.sendFailure(null);await ui.click('refresh');
assert.equal(ui.el('send').disabled,false);
await ui.click('composer','submit');
assert.equal(ui.counts().sends,2);
assert.equal(ui.counts().stored,null);
const stale=await uiHarness({saved:id,write:false});
assert.equal(stale.el('write-help').hidden,false);
assert.equal(stale.el('receipt').disabled,true);
assert.equal(stale.el('discard').hidden,false,'read-only connection still permits explicit local status recovery');
await stale.click('refresh');await stale.click('receipt');
assert.deepEqual(stale.counts(),{stored:id,sends:0,receipts:0});
stale.write(true);await stale.click('refresh');await stale.click('receipt');
assert.equal(stale.counts().stored,id);
assert.equal(stale.el('discard').hidden,false);
const uncertain=await uiHarness({sendFailure:new Error('interrupted'),receiptFailure:Object.assign(new Error('denied'),{httpStatus:403})});
uncertain.el('message').value='uncertain send';
await uncertain.click('composer','submit');
const opaque=uncertain.counts().stored;assert(opaque);
await uncertain.click('refresh');await uncertain.click('receipt');
assert.equal(uncertain.counts().stored,opaque);
assert.equal(uncertain.counts().sends,1);
assert.match(uncertain.el('notice').textContent,/HTTP 403/);
assert.equal(uncertain.el('discard').hidden,false,'failed receipt lookup offers explicit local recovery');
assert.match(uncertain.el('receipt-status').textContent,/Check the conversation/);
await uncertain.click('refresh');
assert.equal(uncertain.el('discard').hidden,false,'refresh does not remove recovery control');
await uncertain.click('discard');
assert.deepEqual(uncertain.counts(),{stored:null,sends:1,receipts:1},'clearing local status never resends');
assert.equal(uncertain.el('send').disabled,false,'conversation can continue after deliberate clearance');
console.log('PASS: Read-only status, unsent draft recovery, legacy pending receipt preservation, uncertain response retained and no automatic resend');

const work=await uiHarness({saved:id,assignments:[
  {project:'Archer',title:'Improve a completed feature',status:'accepted'},
  {project:'GeoShift',title:'Inspect invalid coordinates.',status:'working',totalTasks:2,verifiedTasks:1},
  {project:'GeoShift',title:'Clarify the export. This full detailed objective must remain available.',status:'ready for review',
   reviewUrl:'https://github.com/GravyBets/GeoShift/pull/9',totalTasks:1,verifiedTasks:1}
]});
assert.equal(work.el('work-summary').textContent,'1 to review · 1 in progress or queued');
assert.equal(work.el('work-count').textContent,'1');
const groups=work.el('assignments').children;
assert.equal(groups[0].textContent,'Review and decisions');
assert.equal(groups[1].children.find(x=>x.tag==='h3').textContent,'Clarify the export.');
assert.equal(groups[1].children.find(x=>x.tag==='a').href,'https://github.com/GravyBets/GeoShift/pull/9');
assert.equal(groups[1].children.find(x=>x.tag==='details').children[1].textContent,'Clarify the export. This full detailed objective must remain available.');
assert.equal(groups[2].textContent,'In progress');
assert.equal(groups.at(-1).tag,'details');
await work.tab('chat');
const beforeRead=work.reads();
await work.refreshTick();assert.equal(work.reads(),beforeRead,'no chat polling');
await work.tab('work');await work.refreshTick();assert(work.reads()>beforeRead);
assert.equal(work.el('assignments').children,groups,'unchanged work does not rebuild details');
assert.deepEqual(work.counts(),{stored:id,sends:0,receipts:0});
await work.click('receipt');assert.equal(work.el('discard').hidden,false);
await work.refreshTick();assert.equal(work.el('discard').hidden,false,'refresh preserves resolved check controls');
assert.equal(work.counts().sends,0);
console.log('PASS: Prioritized work cards, concise titles with original objective, stable read-only refresh and no paid/receipt retries');


const dashboard=await uiHarness({today:{
  asOfUtc:'2026-12-18T13:00:00Z',recommendedAction:'Review your drafts.',reviewCount:1,blockedCount:0,alertCount:1,
  researchCompleted24Hours:2,activeCount:1,queuedCount:2,savedCount:3,unresolvedMessages:0,
  estimatedAi24HoursUsd:0.0123,unpricedAi24Hours:1,recordedRevenueUsd:null,recordedExpensesUsd:24,
  active:[],decisions:[],backlog:[]
}});
assert.equal(dashboard.el('today-content').hidden,false);
assert.equal(dashboard.el('today-cost').textContent,'$0.0123');
assert.equal(dashboard.el('today-revenue').textContent,'Not recorded');
assert.match(dashboard.el('today-cost-note').textContent,/unpriced/);
await dashboard.click('today-open');assert.equal(dashboard.counts().sends,0);
dashboard.el('message').value='draft stays in memory';
dashboard.refreshFailure(new Error('network interrupted'));await dashboard.click('refresh');
assert.equal(dashboard.el('message').value,'draft stays in memory');
assert.equal(dashboard.el('today-content').hidden,true);
dashboard.refreshFailure(null);await dashboard.click('connect');
assert.equal(dashboard.el('workspace').hidden,false);
assert.equal(dashboard.el('message').value,'draft stays in memory');
assert.equal(dashboard.counts().sends,0);
console.log('PASS: Today is read-only; unknown cash stays unknown and a transient disconnect retains unsent text in memory');


const focused=await uiHarness({projects:[{name:'Archer',paused:false}],ack:true,
    alerts:[{id,title:'Review ready',summary:'A draft is available',priority:'Attention'}],
    research:[{title:'Finished research',status:'Completed',completed:true}],
    assignments:[{id,project:'Archer',title:'Old completed change',status:'accepted'}]});
await focused.click('new-work');
assert.equal(focused.el('assignment-mode').hidden,false);
focused.el('message').value='Improve the mobile work history.';
await focused.click('composer','submit');
assert.equal(focused.lastMessage(),'Work on Archer: Improve the mobile work history.');
assert.equal(focused.el('assignment-mode').hidden,true);
assert.equal(focused.el('assignments').children.at(-1).tag,'details');
assert.equal(focused.el('assignments').children.at(-1).open,false);
assert.equal(focused.el('research').children[0].tag,'details');
assert.equal(focused.el('research').children[0].open,false);
const mark=focused.el('alerts').children[1].children.find(x=>x.tag==='button'&&x.textContent==='Mark seen');
assert(mark);mark.handlers.click();await focused.settle();
assert.equal(focused.acknowledgments(),1);
assert.equal(focused.el('inbox-count').hidden,true);
const log=focused.el('alerts').children.at(-1);
assert.equal(log.tag,'details');assert.equal(log.open,false);
assert.equal(focused.counts().sends,1,'acknowledgment never submits chat or paid operation');
console.log('PASS: Guided assignment, collapsed completed work/research, real acknowledgment moves an alert into history without a new chat');
