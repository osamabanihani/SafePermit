/* Read-only projection for the company billing screen. No owner commands exported. */
(function(root){
 'use strict';if(root.SafePermitBusinessBilling)return;
 const bad=()=>{throw Object.assign(Error('BUSINESS_STORAGE_INVALID'),{code:'BUSINESS_STORAGE_INVALID'});};
 root.SafePermitBusinessBilling=Object.freeze({forAccount(key){
  const raw=localStorage.getItem('safePermitOwnerBusinessPreview:v1');if(raw===null)return {subscription:null,invoices:[]};let d;
  try{d=JSON.parse(raw);}catch(_){return bad();}
  if(!d||d.version!==1||['companies','quotes','subscriptions','invoices','payments','leadEvents','audit','operations'].some(n=>!Array.isArray(d[n])))return bad();
  const companies=d.companies.filter(c=>c&&c.billingKey===key);if(companies.length>1)return bad();const c=companies[0];if(!c)return {subscription:null,invoices:[]};
  const subscriptions=d.subscriptions.filter(s=>s.companyId===c.id).sort((a,b)=>String(b.startDate).localeCompare(String(a.startDate))),s=subscriptions[0];
  if(subscriptions.some(v=>!d.quotes.some(q=>q.id===v.quoteId&&q.companyId===c.id)||!['pending-payment','paid-awaiting-setup','active'].includes(v.status)||!/^\d{4}-\d{2}-\d{2}$/.test(v.endDate)))return bad();
  const invoices=d.invoices.filter(i=>i.companyId===c.id);if(invoices.some(i=>!subscriptions.some(s=>s.id===i.subscriptionId)||!Number.isSafeInteger(i.totalMinor)||i.totalMinor<=0||!['JOD','USD'].includes(i.currency)||!['issued','paid'].includes(i.status)))return bad();
  const q=s?d.quotes.find(q=>q.id===s.quoteId&&q.companyId===c.id):null;
  return {subscription:s?{includedSites:q.sites,renewalDate:s.endDate,status:s.status}:null,invoices:invoices.map(i=>({number:i.number,dueDate:i.dueDate,totalMinor:i.totalMinor,currency:i.currency,status:i.status}))};
 }});
})(window);
