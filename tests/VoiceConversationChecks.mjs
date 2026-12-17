import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {fileURLToPath} from 'node:url';
import {runInNewContext} from 'node:vm';

// Browser Web Speech implementation is vendor-specific. This test verifies
// Archer's client state machine without microphone, cloud, keys or AI cost.
const source = readFileSync(fileURLToPath(
  new URL('../Archer.MissionControl/wwwroot/js/archer-home.js',import.meta.url)), 'utf8');

const elements = new Map();
const store = new Map();
function elt(id) {
  if (!elements.has(id)) {
    const handlers = new Map();
    const classes = new Set();
    const obj = {
      id, value:'', checked:false, disabled:false, textContent:'', title:'',
      dataset:{}, options:[], style:{},
      classList:{add(...names){names.forEach(n=>classes.add(n));},remove(...names){names.forEach(n=>classes.delete(n));},contains(name){return classes.has(name);},toggle(name,force){const next=force===undefined?!classes.has(name):Boolean(force);if(next)classes.add(name);else classes.delete(name);return next;}},
      addEventListener(type,handler) { handlers.set(type,handler); },
      dispatch(type,event={}) {handlers.get(type)?.({target:obj,...event}); },
      closest(){return null;}, setAttribute(){}, focus(){}, replaceChildren(){obj.options=[];},
      appendChild(child){obj.options.push(child);},
      requestSubmit() {throw Error('Unexpected form');}
    };
    elements.set(id,obj);
  }
  return elements.get(id);
}
elt('voicePauseSlider').value='1.5';
elt('voiceRateSlider').value='1.25';
let now=0, idCounter=0;
const queue=new Map();
function timeout(fn,ms){const id=++idCounter;queue.set(id,{at:now+ms,fn});return id;}
function clear(id){queue.delete(id);}
function advance(ms){
  const end=now+ms;
  let ticks=0;
  while(true){
    let next=null, key=null;
    for(const [k,item] of queue) {
      if(item.at<=end && (next===null||item.at<next.at)){next=item;key=k;}
    }
    if(next===null)break;
    if(++ticks>200)throw Error('Possible runaway voice timers');
    queue.delete(key);now=next.at;next.fn();
  }
  now=end;
}
class FakeRecognition {
  constructor(){this.starts=0;this.stops=0;this.aborts=0;this.active=false;}
  start(){this.starts++;this.active=true;this.onstart?.();}
  stop(){this.stops++;this.active=false;this.onend?.();}
  abort(){this.aborts++;this.active=false;this.onend?.();}
  push(words){this.onresult?.({resultIndex:0,
    results:[{isFinal:true,0:{transcript:words}}]});}
  pushAlternatives(primary, alternatives){
    const result = {isFinal:true,length:alternatives.length+1};
    [primary,...alternatives].forEach((transcript,i)=>{
      result[i]={transcript};
    });
    this.onresult?.({resultIndex:0,results:[result]});
  }
  spontaneousEnd(){this.active=false;this.onend?.();}
  denied(){this.onerror?.({error:'not-allowed'});}
}
class FakeUtterance{
  constructor(text){this.text=text;this.rate=1;}
}
const recs=[];
class Recognition extends FakeRecognition{
  constructor(){super();recs.push(this);}
}
const voice = {name:'Microsoft George',lang:'en-GB',voiceURI:'test-british'};
let pendingUtterance=null;
const providedVoices = [voice];
let onVoicesChanged = null;
const speechSynthesis = {
  getVoices(){return providedVoices;},
  addEventListener(name,handler){if(name==='voiceschanged')onVoicesChanged=handler;},
  cancel(){pendingUtterance=null;},
  speak(utterance) {pendingUtterance=utterance;utterance.onstart?.();},
  finish(){const u=pendingUtterance;pendingUtterance=null;u?.onend?.();}
};
const browser={
  SpeechRecognition:Recognition,
  SpeechSynthesisUtterance:FakeUtterance,
  speechSynthesis,
  confirm:()=>true,
  localStorage:{
    getItem:k=>store.has(k)?store.get(k):null,
    setItem:(k,v)=>store.set(k,String(v))
  },
  setTimeout:timeout,
  clearTimeout:clear,
  addEventListener(){},
};
const appState={data:{missions:[]},busy:false};
const doc={hidden:false,getElementById:elt,createElement:()=>({value:'',textContent:''}),
  addEventListener() {}};
const sandbox={window:browser,document:doc,navigator:{language:'en-US',
  clipboard:{writeText:async value=>{browser.lastDiagnostics=value;}}},
  SpeechSynthesisUtterance:FakeUtterance,appState,Date,console};
runInNewContext(source,sandbox,{filename:'archer-home.js'});
const rec=recs[0], presence=browser.ArcherPresence;
const requests=[];
elt('chatForm').requestSubmit=()=>{
  requests.push({message:elt('chatText').value, voiceMode:presence.prepareSend()});
};
let cases=0;
function check(label, fn){fn();cases++;}

check('microphone is never started by merely opening page',()=>{
  assert.equal(rec.starts,0);
  assert.equal(store.get('archer.voice.handsFree'),undefined);
});
check('handsfree begins with explicit opt-in and user click',()=>{
  elt('voiceHandsFreeToggle').checked=true;
  elt('voiceHandsFreeToggle').dispatch('change');
  assert.equal(rec.starts,0);
  elt('voiceInputButton').dispatch('click');
  assert.equal(rec.starts,1);
  assert.equal(rec.continuous,true);
  assert.equal(elt('voiceReadToggle').checked,true);
});
check('initial phrase is not sent during a significant pause',()=>{
  assert.equal(elt('voicePauseValue').textContent,'1.5 sec');
  elt('voicePauseSlider').value='7';
  elt('voicePauseSlider').dispatch('input');
  rec.push('I want to speak');
  advance(3500);
  assert.equal(requests.length,0);
});
check('browser ending during a pause restarts recognition',()=>{
  rec.spontaneousEnd();
  assert.equal(rec.active,false);
  advance(300);
  assert.equal(rec.active,true);
  assert.equal(rec.starts,2);
  assert.equal(elt('chatText').value,'I want to speak');
});
check('additional words are joined to original phrase without dupes',()=>{
  rec.push('and take my time with a thought');
  assert.equal(elt('chatText').value,'I want to speak and take my time with a thought');
  advance(6999);
  assert.equal(requests.length,0);
});
check('after configured silence exactly one auto-submit happens',()=>{
  advance(1);
  assert.equal(rec.stops,1);
  assert.equal(requests.length,1);
  assert.equal(requests[0].voiceMode,true);
  assert.equal(requests[0].message,'I want to speak and take my time with a thought');
  advance(15000);
  assert.equal(requests.length,1);
});
check('after concise spoken reply Archer starts listening again',()=>{
  elt('chatText').value='';
  presence.reply('Okay, go on.');
  assert.ok(pendingUtterance);
  assert.equal(pendingUtterance.text,'Okay, go on.');
  assert.equal(pendingUtterance.rate,1.25);
  speechSynthesis.finish();
  advance(300);
  assert.equal(rec.starts,3);
  assert.equal(rec.active,true);
});
check('optional extended 20-second pause preserves deliberate hesitations',()=>{
  elt('voicePauseSlider').value='20';
  elt('voicePauseSlider').dispatch('input');
  rec.push('I need more time to complete a thought');
  advance(15000);
  assert.equal(requests.length,1);
  advance(4999);
  assert.equal(requests.length,1);
  advance(1);
  assert.equal(requests.length,2);
  assert.equal(requests[1].voiceMode,true);
  assert.equal(requests[1].message,'I need more time to complete a thought');
});
check('End conversation halts mic and prevents automatic restart',()=>{
  elt('voiceEndConversation').dispatch('click');
  const prior=rec.starts;
  advance(12000);
  assert.equal(rec.starts,prior);
  assert.equal(elt('voiceInputButton').textContent,'🎙 Speak');
});
check('without handsfree toggle it never silently submits voice',()=>{
  elt('voiceHandsFreeToggle').checked=false;
  elt('voiceHandsFreeToggle').dispatch('change');
  elt('chatText').value='';
  elt('voiceInputButton').dispatch('click');
  assert.equal(rec.continuous,false);
  rec.push('this is manual dictation');
  rec.spontaneousEnd();
  advance(12000);
  assert.equal(requests.length,2);
  assert.equal(elt('chatText').value,'this is manual dictation');
});
check('microphone denial fails closed',()=>{
  elt('voiceHandsFreeToggle').checked=true;
  elt('voiceHandsFreeToggle').dispatch('change');
  elt('chatText').value='';
  elt('voiceInputButton').dispatch('click');
  rec.denied();
  advance(12000);
  assert.equal(requests.length,2);
  assert.equal(elt('voiceInputButton').textContent,'🎙 Speak');
});
check('wake phrase mode is opt-in and changing it does not silently start microphone',()=>{
  elt('voiceWakeToggle').checked=true;
  elt('voiceWakeToggle').dispatch('change');
  assert.equal(rec.active,false);
  assert.equal(store.get('archer.voice.wake'),'yes');
});
check('half-second values are accepted before selecting two seconds',()=>{
  elt('voicePauseSlider').value='0.5';
  elt('voicePauseSlider').dispatch('input');
  assert.equal(elt('voicePauseValue').textContent,'0.5 sec');
  assert.equal(store.get('archer.voice.pauseSeconds'),'0.5');
  elt('voicePauseSlider').value='1.5';
  elt('voicePauseSlider').dispatch('input');
  assert.equal(elt('voicePauseValue').textContent,'1.5 sec');
  assert.equal(store.get('archer.voice.pauseSeconds'),'1.5');
});
check('two-second wait can be selected without changing the 1.25x speaking pace',()=>{
  elt('voicePauseSlider').value='2';
  elt('voicePauseSlider').dispatch('input');
  assert.equal(elt('voicePauseValue').textContent,'2 sec');
  assert.equal(store.get('archer.voice.pauseSeconds'),'2');
  assert.equal(elt('voiceRateSlider').value,'1.25');
});
check('non-wake background words never enter chat nor trigger sending',()=>{
  elt('voiceHandsFreeToggle').checked=true;
  elt('voiceHandsFreeToggle').dispatch('change');
  elt('voiceInputButton').dispatch('click');
  assert.equal(rec.active,true);
  rec.push('please create a mission to pay a bill');
  assert.equal(elt('chatText').value,'');
  advance(7000);
  assert.equal(requests.length,2);
});
check('saying only Hey Archer never submits a blank command',()=>{
  rec.push('Hey Archer');
  assert.equal(elt('chatText').value,'');
  advance(3500);
  assert.equal(requests.length,2);
});
check('wake phrase followed by request strips wake and waits exactly 2 seconds',()=>{
  rec.push('Hey Archer, list my missions');
  assert.equal(elt('chatText').value,'list my missions');
  advance(1999);
  assert.equal(requests.length,2);
  advance(1);
  assert.equal(requests.length,3);
  assert.equal(requests[2].message,'list my missions');
  assert.equal(requests[2].voiceMode,true);
  advance(9000);
  assert.equal(requests.length,3);
});
check('after reply the next turn does NOT require Hey Archer again',()=>{
  elt('chatText').value='';
  presence.reply('Your missions are ready.');
  assert.ok(pendingUtterance);
  assert.equal(pendingUtterance.rate,1.25);
  speechSynthesis.finish();
  advance(300);
  assert.equal(rec.active,true);
  rec.push('which one should I work on first');
  advance(1999);
  assert.equal(requests.length,3);
  advance(1);
  assert.equal(requests.length,4);
  assert.equal(requests[3].message,'which one should I work on first');
  assert.equal(requests[3].voiceMode,true);
});
check('spoken Markdown markers are sanitized before browser playback',()=>{
  elt('chatText').value='';
  presence.reply('Two options:\n- **$49 self-serve**\n- **$299 managed**');
  assert.ok(pendingUtterance);
  assert.ok(!pendingUtterance.text.includes('**'));
  assert.ok(!pendingUtterance.text.includes('\n'));
  assert.ok(pendingUtterance.text.includes('$49 self-serve'));
  assert.ok(pendingUtterance.text.includes('$299 managed'));
  assert.equal(pendingUtterance.rate,1.25);
  speechSynthesis.finish();
  advance(300);
  assert.equal(rec.active,true);
});
check('normal speech refreshes the 2-minute idle clock',()=>{
  // After a reply Archer is awake but silent; near the deadline a spoken
  // request should be allowed and reset the timeout.
  advance(119000);
  assert.equal(rec.active,true);
  rec.push('tell me more about the cheaper choice');
  advance(1999);
  assert.equal(requests.length,4);
  advance(1);
  assert.equal(requests.length,5);
  assert.equal(requests[4].message,'tell me more about the cheaper choice');
});
check('two minutes of silence after a reply requires Hey Archer again',()=>{
  elt('chatText').value='';
  presence.reply('We can test a smaller price first.');
  speechSynthesis.finish();
  advance(300);
  assert.equal(rec.active,true);
  // The idle clock started at speech end, 300 ms before this assertion.
  advance(119699);
  assert.equal(rec.active,true);
  advance(1);
  // Flush recognizer so its previously detected wake cannot falsely
  // reactivate Archer after the standby transition.
  assert.equal(rec.active,false);
  advance(300);
  assert.equal(rec.active,true);
  rec.push('show me my missions without the wake word');
  advance(5000);
  assert.equal(requests.length,5);
  assert.equal(elt('chatText').value,'');
});
check('Hey Archer alone reawakens the session without creating a request',()=>{
  rec.push('Hey Archer');
  advance(3000);
  assert.equal(requests.length,5);
  assert.equal(elt('chatText').value,'');
});
check('once reawakened the next phrase may omit the wake phrase',()=>{
  rec.push('list my missions');
  assert.equal(elt('chatText').value,'list my missions');
  advance(1999);
  assert.equal(requests.length,5);
  advance(1);
  assert.equal(requests.length,6);
  assert.equal(requests[5].message,'list my missions');
});
check('manually ending prevents all idle-timer and browser auto-restarts',()=>{
  elt('voiceEndConversation').dispatch('click');
  const starts=rec.starts;
  advance(130000);
  assert.equal(rec.starts,starts);
  assert.equal(rec.active,false);
  assert.equal(elt('voiceInputButton').textContent,'🎙 Speak');
});

check('visible status shows off then standby then awake during a newly started session',()=>{
  assert.equal(elt('voiceWakeIndicator').textContent,'Voice off');
  elt('voiceInputButton').dispatch('click');
  assert.equal(rec.active,true);
  assert.equal(elt('voiceWakeIndicator').textContent,'Standby · say “Hey Archer”');
  rec.push('Hey Archer list my missions');
  assert.equal(elt('voiceWakeIndicator').textContent,'Awake · talk normally');
  advance(2000);
  assert.equal(requests.length,7);
  assert.equal(requests[6].message,'list my missions');
});
check('browser spontaneously ending recognition does not rearm Hey Archer after a reply',()=>{
  elt('chatText').value='';
  presence.reply('One is ready, and one is waiting for your approval.');
  speechSynthesis.finish();
  advance(300);
  assert.equal(rec.active,true);
  assert.equal(elt('voiceWakeIndicator').textContent,'Awake · talk normally');
  // Browsers routinely end a speech-recognition session and restart it,
  // even with continuous:true. The user must stay awake across that cycle.
  rec.spontaneousEnd();
  advance(300);
  assert.equal(rec.active,true);
  assert.equal(elt('voiceWakeIndicator').textContent,'Awake · talk normally');
  rec.push('Which one should I do next');
  advance(2000);
  assert.equal(requests.length,8);
  assert.equal(requests[7].message,'Which one should I do next');
  assert.equal(elt('voiceWakeIndicator').textContent,'Awake · talk normally');
  elt('voiceEndConversation').dispatch('click');
  assert.equal(elt('voiceWakeIndicator').textContent,'Voice off');
});

check('standby reports microphone reconnect instead of pretending to listen',()=>{
  elt('voiceInputButton').dispatch('click');
  assert.equal(rec.active,true);
  assert.equal(rec.maxAlternatives,3);
  assert.equal(elt('voiceWakeIndicator').textContent,'Standby · say “Hey Archer”');
  rec.spontaneousEnd();
  assert.equal(elt('voiceWakeIndicator').textContent,'Microphone starting / reconnecting');
  advance(300);
  assert.equal(rec.active,true);
  assert.equal(elt('voiceWakeIndicator').textContent,'Standby · say “Hey Archer”');
});
check('wake phrase can be detected from an alternative browser transcript',()=>{
  rec.pushAlternatives('hey archers', ['Hey Archer']);
  assert.equal(elt('voiceWakeIndicator').textContent,'Awake · talk normally');
  assert.equal(elt('chatText').value,'');
  advance(3500);
  assert.equal(requests.length,8);
  rec.push('list my missions');
  assert.equal(elt('chatText').value,'list my missions');
  advance(2000);
  assert.equal(requests.length,9);
  assert.equal(requests[8].message,'list my missions');
  elt('voiceEndConversation').dispatch('click');
  assert.equal(elt('voiceWakeIndicator').textContent,'Voice off');
});

check('voice preview uses saved British voice without speech recognition or paid AI',()=>{
  const priorRequests=requests.length, priorStarts=rec.starts;
  elt('voiceTestButton').dispatch('click');
  assert.equal(requests.length,priorRequests);
  assert.equal(rec.starts,priorStarts);
  assert.ok(pendingUtterance);
  assert.equal(pendingUtterance.voice.voiceURI,'test-british');
  assert.equal(pendingUtterance.rate,1.25);
  speechSynthesis.finish();
});
check('voice quality guard rejects automatic robotic fallback if en-GB disappears',()=>{
  const priorRequests=requests.length;
  const robot={name:'Robotic English',lang:'en-US',voiceURI:'test-robot'};
  providedVoices.splice(0,providedVoices.length,robot);
  onVoicesChanged();
  assert.equal(elt('voiceTestButton').disabled,true);
  assert.match(elt('voiceAccentStatus').textContent,/will not silently play a robotic fallback/);
  pendingUtterance=null;
  presence.reply('Voice fallback should not be read by robot.');
  advance(300);
  assert.equal(pendingUtterance,null);
  assert.equal(requests.length,priorRequests);
  providedVoices.splice(0,providedVoices.length,voice);
  onVoicesChanged();
  assert.equal(elt('voiceTestButton').disabled,false);
});
check('empty provider voice list clears stale playback selection',()=>{
  providedVoices.splice(0,providedVoices.length);
  onVoicesChanged();
  assert.equal(elt('voiceTestButton').disabled,true);
  pendingUtterance=null;
  presence.reply('No automatic system fallback.');
  advance(300);
  assert.equal(pendingUtterance,null);
  providedVoices.splice(0,providedVoices.length,voice);
  onVoicesChanged();
  assert.equal(elt('voiceTestButton').disabled,false);
});
check('voice diagnostics reveal no tokens or captured speech',()=>{
  const info=elt('voiceDiagnosticStatus').textContent;
  assert.match(info,/Browser recognition supported: yes/);
  assert.match(info,/Selected voice: Microsoft George/);
  assert.match(info,/Speaking pace: 1.25x/);
  assert.match(info,/Microphone: Microphone off/);
  assert.doesNotMatch(info,/I want to speak|test-british|bearer|access_token/i);
  assert.equal(elt('voiceCopyDiagnostics').disabled,false);
});

check('explicit standby opt-in starts wake-only listening and never submits background words',()=>{
  elt('chatText').value='';
  elt('voiceAutoStandbyToggle').checked=true;
  elt('voiceAutoStandbyToggle').dispatch('change');
  assert.equal(store.get('archer.voice.autoStandby'),'yes');
  assert.equal(rec.active,true);
  assert.equal(elt('voiceWakeIndicator').textContent,'Standby · say “Hey Archer”');
  const count=requests.length;
  rec.push('ordinary background conversation');
  advance(5000);
  assert.equal(requests.length,count);
  presence.setDesktopVoiceStatus({running:false,status:'stopped'});
  assert.equal(rec.active,true);
  assert.equal(elt('presenceStatus').textContent,'Listening');
  elt('voiceEndConversation').dispatch('click');
  const starts=rec.starts;
  presence.setDesktopVoiceStatus({running:false,status:'stopped'});
  advance(5000);
  assert.equal(rec.starts,starts);
  assert.equal(rec.active,false);
});
check('selected 1.5-second pause is honored in actual recognition, not just the slider',()=>{
  elt('voicePauseSlider').value='1.5';
  elt('voicePauseSlider').dispatch('input');
  elt('voiceInputButton').dispatch('click');
  rec.push('Hey Archer check my work');
  const count=requests.length;
  advance(1499);
  assert.equal(requests.length,count);
  advance(1);
  assert.equal(requests.length,count+1);
  assert.equal(requests.at(-1).message,'check my work');
  elt('chatText').value='';
  presence.reply('Ready.');
  speechSynthesis.finish();
  advance(300);
  assert.equal(rec.active,true);
  elt('voicePauseSlider').value='0.5';
  elt('voicePauseSlider').dispatch('input');
  rec.push('one more thing');
  advance(499);
  assert.equal(requests.length,count+1);
  advance(1);
  assert.equal(requests.length,count+2);
  assert.equal(requests.at(-1).message,'one more thing');
  elt('chatText').value='';
  presence.reply('Go ahead.');
  const oldUtterance=pendingUtterance;
  // User disables spoken replies while a response is playing.
  elt('voiceReadToggle').checked=false;
  elt('voiceReadToggle').dispatch('change');
  advance(300);
  assert.equal(rec.active,true);
  // A delayed browser callback from cancelled playback must not break
  // a subsequent listening turn or restart the session a second time.
  oldUtterance.onerror?.({error:'audio-busy'});
  oldUtterance.onend?.();
  advance(300);
  assert.equal(rec.active,true);
  assert.equal(requests.length,count+2);
  elt('voiceEndConversation').dispatch('click');
  assert.equal(rec.active,false);
});
console.log('PASS:',cases,'voice quality guard, preview, private diagnostics, wake-once, 2-minute standby, privacy and failures');
