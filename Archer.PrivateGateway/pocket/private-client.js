'use strict';
(() => {
  const encoder = new TextEncoder();
  const routes = new Map([['/v1/overview','GET'],['/v1/message','POST'],['/v1/receipt','POST'],['/v1/review','POST'],['/v1/acknowledge','POST']]);
  const hex = bytes => Array.from(new Uint8Array(bytes), b => b.toString(16).padStart(2,'0')).join('').toUpperCase();
  const b64 = bytes => btoa(String.fromCharCode(...new Uint8Array(bytes)));
  async function rawPublic(record) {
    if (!record?.privateKey || record.privateKey.extractable !== false || record.privateKey.algorithm?.namedCurve !== 'P-256')
      throw new Error('Device key unavailable.');
    const raw = new Uint8Array(await crypto.subtle.exportKey('raw', record.publicKey));
    if (raw.length !== 65 || raw[0] !== 4) throw new Error('Invalid public device key.');
    return raw;
  }
  async function fingerprint(record) {
    return hex(await crypto.subtle.digest('SHA-256', await rawPublic(record)));
  }
  async function json(response, max = 512 * 1024) {
    if (!response.ok || response.redirected) {
      // Retain only the HTTP status, never the response body or credentials.
      const error = new Error('Connection rejected.');
      error.httpStatus = Number.isInteger(response.status) ? response.status : undefined;
      throw error;
    }
    if (!response.headers.get('content-type')?.toLowerCase().startsWith('application/json'))
      throw new Error('Unexpected response.');
    const reader = response.body?.getReader();
    if (!reader) throw new Error('Response unavailable.');
    const chunks = []; let total = 0;
    try {
      for (;;) {
        const {done, value} = await reader.read();
        if (done) break;
        total += value.byteLength;
        if (total > max) throw new Error('Response too large.');
        chunks.push(value);
      }
    } finally { await reader.cancel().catch(() => {}); }
    const data = new Uint8Array(total); let offset = 0;
    for (const chunk of chunks) { data.set(chunk, offset); offset += chunk.byteLength; }
    return JSON.parse(new TextDecoder('utf-8',{fatal:true}).decode(data));
  }
  function create(getToken, getRecord, fetcher = globalThis.fetch.bind(globalThis)) {
    async function request(path, method, token, body, headers = {}) {
      const controller = new AbortController();
      const timeout = setTimeout(() => controller.abort(), path === '/v1/message' ? 300000 : 30000);
      try {
        const response = await fetcher(path, {
          method, body, signal:controller.signal, cache:'no-store', credentials:'omit',
          redirect:'error', referrerPolicy:'no-referrer',
          headers:{Authorization:'Bearer '+token, Accept:'application/json',
            ...(body === undefined ? {} : {'Content-Type':'application/json'}), ...headers}
        });
        return await json(response);
      } finally { clearTimeout(timeout); }
    }
    async function signed(path, data) {
      const method = routes.get(path);
      if (!method || (method === 'GET' && data !== undefined) || (method === 'POST' && data === undefined))
        throw new Error('Unsupported operation.');
      let body, token, challenge, headers;
      try {
        body = method === 'POST' ? JSON.stringify(data) : undefined;
        const hash = hex(await crypto.subtle.digest('SHA-256', encoder.encode(body ?? '')));
        token = await getToken();
        if (typeof token !== 'string' || !token) throw new Error('Owner sign-in required.');
        const record = await getRecord(), publicKey = await rawPublic(record);
        challenge = await request('/v1/challenge','POST',token,JSON.stringify({method,path,bodyHash:hash}));
        if (challenge.method !== method || challenge.path !== path || challenge.bodyHash !== hash ||
            !/^[A-F0-9]{48}$/.test(challenge.ticket) || !/^[A-F0-9]{64}$/.test(challenge.nonce))
          throw new Error('Invalid challenge.');
        const payload = encoder.encode(['ARCHER_PRIVATE_V1',challenge.ticket,challenge.nonce,method,path,hash].join('\n'));
        const signature = await crypto.subtle.sign({name:'ECDSA',hash:'SHA-256'}, record.privateKey, payload);
        if (signature.byteLength !== 64) throw new Error('Invalid device proof.');
        headers={'X-Archer-Ticket':challenge.ticket,'X-Archer-Key':b64(publicKey),'X-Archer-Proof':b64(signature)};
      } catch (cause) {
        // The signed operation was NEVER attempted. Do not treat a failure
        // obtaining a token/challenge or signing as an uncertain paid call.
        const error = new Error('Request not submitted.');
        error.notSubmitted = true;
        error.httpStatus = cause?.httpStatus;
        throw error;
      }
      // After this boundary even a transport error may mean the server
      // received the request. Never resend automatically.
      const response = await request(path,method,token,body,headers);
      return path === '/v1/overview' ? {...response, canWrite:challenge.canWrite === true, canAcknowledge:challenge.canAcknowledge === true, canReview:challenge.canReview === true && response.reviewEnabled === true} : response;
    }
    return Object.freeze({
      overview:()=>signed('/v1/overview'),
      send:(message,requestId)=>signed('/v1/message',{requestId,message,voiceMode:false}),
      receipt:requestId=>signed('/v1/receipt',{requestId}),
      acknowledge:notificationId=>signed('/v1/acknowledge',{notificationId,confirm:true}),
      acceptReview:c=>signed('/v1/review',{projectId:c.projectId,objectiveId:c.objectiveId,batchId:c.batchId,expectedHeadSha:c.headSha,confirm:true})
    });
  }

  // Only an opaque request ID is retained. No token, message or answer is
  // written here. IDB's unique add prevents two tabs from reserving a send
  // while the previous result remains uncertain.
  async function pending(method,id) {
    const db = await new Promise((resolve,reject)=>{
      const r=indexedDB.open('archer-pocket-receipt-v1',1);
      r.onupgradeneeded=()=>r.result.createObjectStore('pending');
      r.onsuccess=()=>resolve(r.result);r.onerror=()=>reject(new Error('Receipt storage unavailable.'));
      r.onblocked=()=>reject(new Error('Receipt storage blocked.'));
    });
    try {
      return await new Promise((resolve,reject)=>{
        const tx=db.transaction('pending',method==='get'?'readonly':'readwrite'), store=tx.objectStore('pending');
        let value;
        if(method==='delete'){
          const r=store.get('request');
          r.onsuccess=()=>{if(r.result===id)store.delete('request');};
        }else{
          const r=method==='get'?store.get('request'):store.add(id,'request');
          r.onsuccess=()=>{value=r.result;};
        }
        tx.oncomplete=()=>resolve(value);tx.onabort=()=>reject(new Error('Receipt storage unavailable.'));
        tx.onerror=()=>reject(new Error('Receipt storage unavailable.'));
      });
    } finally { db.close(); }
  }
  globalThis.ArcherPrivatePocket = Object.freeze({create,fingerprint,json,pending});
})();


