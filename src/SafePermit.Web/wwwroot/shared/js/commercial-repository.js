/* Replace SafePermitCommercialRepository with a server repository BEFORE this script.
 * Default is an explicitly local preview. No network calls, secrets or permit mutations. */
(function(root){
 'use strict';
 if(root.SafePermitCommercialRepository)return;
 const key='safePermitCommercialPreview:v1';
 const fail=code=>Object.assign(new Error(code),{code});
 function read(){const raw=localStorage.getItem(key);if(raw===null)return {requests:[],accounts:{}};let data;try{data=JSON.parse(raw);}catch(_){throw fail('STORAGE_INVALID');}if(!data||!Array.isArray(data.requests)||!data.accounts||typeof data.accounts!=='object'||Array.isArray(data.accounts))throw fail('STORAGE_INVALID');return data;}
 function write(data){const value=JSON.stringify(data);localStorage.setItem(key,value);if(localStorage.getItem(key)!==value)throw fail('WRITE_FAILED');}
 function lock(fn){return navigator.locks?.request?navigator.locks.request(key,fn):Promise.resolve().then(fn);}
 function actor(){const a=root.SafePermitAccounts?.sessionAccount();if(a?.workspaceRole==='admin')return 'account:'+a.id+':'+(a.createdAt||'legacy');if(!a&&sessionStorage.getItem('safePermitDemoSession:v1')==='admin')return 'demo:admin';throw fail('ADMIN_REQUIRED');}
 const text=(v,n)=>{if(typeof v!=='string'||v.trim().length>n)throw fail('INVALID_INPUT');return v.trim();};
 const email=v=>{v=text(v,100);if(!/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(v))throw fail('INVALID_INPUT');return v;};
 function token(v){if(typeof v!=='string'||!/^[a-zA-Z0-9-]{16,100}$/.test(v))throw fail('INVALID_INPUT');return v;}
 function append(data,owner,kind,payload,idempotencyKey){const old=data.requests.find(r=>r.owner===owner&&r.idempotencyKey===idempotencyKey);if(old)return {id:old.id,delivery:'browser-only',status:'preview-saved'};const item={id:crypto.randomUUID(),owner,kind,payload,idempotencyKey,createdAt:new Date().toISOString()};data.requests.push(item);write(data);return {id:item.id,delivery:'browser-only',status:'preview-saved'};}
 root.SafePermitCommercialRepository=Object.freeze({mode:'local-preview',
  async submitDemo(input,idempotencyKey){idempotencyKey=token(idempotencyKey);const payload={company:text(input.company,120),name:text(input.name,80),email:email(input.email),phone:text(input.phone||'',30),needs:text(input.needs||'',1200),sites:Number(input.sites),people:Number(input.people),consent:input.consent===true};if(!payload.company||!payload.name||!payload.consent||![payload.sites,payload.people].every(Number.isSafeInteger)||payload.sites<1||payload.sites>10000||payload.people<1||payload.people>100000)throw fail('INVALID_INPUT');return lock(()=>append(read(),'public','demo',payload,idempotencyKey));},
  async getBilling(){const owner=actor(),d=read();const business=root.SafePermitBusinessBilling?root.SafePermitBusinessBilling.forAccount(owner):{subscription:null,invoices:[]};return {...business,profile:d.accounts[owner]?.profile||null};},
  async saveBillingProfile(input){const owner=actor();const profile={legalName:text(input.legalName,120),billingEmail:email(input.billingEmail),address:text(input.address||'',300)};if(!profile.legalName)throw fail('INVALID_INPUT');return lock(()=>{actor();const d=read();d.accounts[owner]={...d.accounts[owner],profile};write(d);return profile;});},
  async requestInvoice(input,idempotencyKey){const owner=actor();idempotencyKey=token(idempotencyKey);if(!['quotation','renewal'].includes(input.kind))throw fail('INVALID_INPUT');if(input.kind==='renewal'&&root.SafePermitBusinessBilling?.forAccount(owner).subscription?.status!=='active')throw fail('SUBSCRIPTION_REQUIRED');return lock(()=>{actor();const d=read();if(!d.accounts[owner]?.profile)throw fail('BILLING_DETAILS_REQUIRED');return append(d,owner,input.kind,{profile:d.accounts[owner].profile},idempotencyKey);});}
 });
})(window);
