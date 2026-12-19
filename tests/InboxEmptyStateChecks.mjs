import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {runInNewContext} from 'node:vm';
const src = readFileSync(new URL('../Archer.MissionControl/wwwroot/js/inbox.js',import.meta.url),'utf8');
class Node {
  constructor(tag='div') {
    this.tag=tag; this.children=[]; this.handlers={}; this.dataset={}; this.textContent='';
    this.classList={contains:()=>false,toggle:()=>{},add:()=>{}};
  }
  addEventListener(name,cb){this.handlers[name]=cb;}
  appendChild(n){this.children.push(n);return n;}
  replaceChildren(){this.children=[];}
}
async function scenario(items,mode) {
  const nodes = {};
  const document={getElementById:id=>nodes[id]??=new Node(),createElement:tag=>new Node(tag)};
  document.getElementById('inboxFilter').value=mode;
  let calls=0;
  runInNewContext(src,{document,window:{setInterval(){}},api:async (url)=>{
    assert.equal(url,'/api/inbox');calls++;
    return {items,needsReviewCount:0,unreadCount:0};
  },appState:{busy:false},console});
  await new Promise(resolve=>setImmediate(resolve));
  return {nodes,calls};
}
const recorded={id:'test',priority:'Information',title:'Recorded test',summary:'Example',readAtUtc:'2026-12-18T00:00:00Z',occurredAtUtc:'2026-12-18T00:00:00Z'};
for(const mode of ['all','unread','action']){
  const {nodes,calls}=await scenario([],mode);
  assert.match(nodes.inboxItems.children[0].textContent,/^No events recorded/);
  assert.equal(nodes.inboxItems.children.length,1);
  assert.equal(calls,1);
}
for(const mode of ['unread','action']){
  const {nodes,calls}=await scenario([recorded],mode);
  assert.equal(nodes.inboxItems.children[0].textContent,'No inbox items match this filter.');
  const reset=nodes.inboxItems.children[1];
  assert.equal(reset.tag,'button');assert.equal(reset.textContent,'Show all');
  reset.handlers.click();
  assert.equal(nodes.inboxFilter.value,'all');
  assert.equal(nodes.inboxItems.children[0].tag,'article');
  assert.equal(calls,1);
}
const {nodes}=await scenario([recorded],'all');
assert.equal(nodes.inboxItems.children[0].tag,'article');
console.log('PASS: empty inbox under all filters, reset with nonmatching recorded items, existing populated view; no extra network calls.');
