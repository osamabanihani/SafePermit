/* Local commercial records only. No employee, permit, incident or HSE storage. */
(function(root){
 'use strict';if(root.SafePermitBusinessPreview)return;
 const key='safePermitOwnerBusinessPreview:v1';
 const names=['companies','quotes','subscriptions','invoices','payments','leadEvents','audit','operations'];
 const fail=()=>{throw Object.assign(Error('BUSINESS_STORAGE_INVALID'),{code:'BUSINESS_STORAGE_INVALID'});};
 function validate(d){
  if(!d||d.version!==1||names.some(n=>!Array.isArray(d[n])))fail();
  for(const name of names){if(d[name].some(v=>!v||typeof v!=='object'||typeof v.id!=='string'||!v.id)||new Set(d[name].map(v=>v.id)).size!==d[name].length)fail();}
  const company=id=>d.companies.some(c=>c.id===id),quote=id=>d.quotes.find(q=>q.id===id),sub=id=>d.subscriptions.find(s=>s.id===id);
  if(d.companies.some(c=>typeof c.name!=='string'||typeof c.email!=='string'||(c.billingKey!==null&&typeof c.billingKey!=='string')))fail();
  const bound=d.companies.map(c=>c.billingKey).filter(Boolean);if(new Set(bound).size!==bound.length)fail();
  if(d.quotes.some(q=>!company(q.companyId)||!['draft','sent','accepted','declined'].includes(q.status)||!Number.isSafeInteger(q.totalMinor)||q.totalMinor<=0||!Number.isSafeInteger(q.sites)||q.sites<1||!Number.isSafeInteger(q.users)||q.users<1||!['JOD','USD'].includes(q.currency)||(q.status!=='draft'&&(!q.evidence||q.evidence.length<10))))fail();
  if(d.subscriptions.some(s=>!company(s.companyId)||quote(s.quoteId)?.companyId!==s.companyId||!['pending-payment','paid-awaiting-setup','active'].includes(s.status)||typeof s.startDate!=='string'||typeof s.endDate!=='string'))fail();
  if(new Set(d.subscriptions.map(s=>s.quoteId)).size!==d.subscriptions.length)fail();
  if(d.invoices.some(i=>sub(i.subscriptionId)?.companyId!==i.companyId||quote(i.quoteId)?.companyId!==i.companyId||!['issued','paid'].includes(i.status)||!Number.isSafeInteger(i.totalMinor)||i.totalMinor!==quote(i.quoteId)?.totalMinor||i.currency!==quote(i.quoteId)?.currency))fail();
  if(new Set(d.invoices.map(i=>i.subscriptionId)).size!==d.invoices.length||new Set(d.invoices.map(i=>i.number)).size!==d.invoices.length)fail();
  if(d.payments.some(p=>!d.invoices.some(i=>i.id===p.invoiceId&&i.companyId===p.companyId&&i.totalMinor===p.totalMinor&&i.currency===p.currency)||typeof p.reference!=='string'))fail();
  if(new Set(d.payments.map(p=>p.reference.toLowerCase())).size!==d.payments.length||new Set(d.payments.map(p=>p.invoiceId)).size!==d.payments.length)fail();
  if(d.invoices.some(i=>(i.status==='paid')!==d.payments.some(p=>p.invoiceId===i.id)))fail();
  if(d.subscriptions.some(s=>s.status!=='pending-payment'&&!d.invoices.some(i=>i.subscriptionId===s.id&&i.status==='paid')))fail();
  if(d.subscriptions.some(s=>s.status==='active'&&(!s.setupEvidence||s.setupEvidence.length<10)))fail();
  return d;
 }
 function read(){const raw=localStorage.getItem(key);if(raw===null)return Object.fromEntries([['version',1],...names.map(n=>[n,[]])]);try{return validate(JSON.parse(raw));}catch(_){return fail();}}
 function write(d){validate(d);const before=localStorage.getItem(key),value=JSON.stringify(d);try{localStorage.setItem(key,value);if(localStorage.getItem(key)!==value)throw Error('SAVE_FAILED');}catch(e){try{if(before===null)localStorage.removeItem(key);else localStorage.setItem(key,before);}catch(_){}throw Object.assign(Error('SAVE_FAILED'),{code:'SAVE_FAILED'});}}
 root.SafePermitBusinessPreview=Object.freeze({key,read,write});
})(window);
