const {test}=require('node:test');
const assert=require('node:assert/strict');
const path=require('node:path'),fs=require('node:fs');
const {launch}=require('./helpers/browser.cjs');
const {signInAs}=require('./helpers/local-account.cjs');
test('Owner commercial cycle is separate from company Admin and never mutates operational records',{timeout:120000},async()=>{
 const b=await launch(path.resolve(__dirname,'../src/SafePermit.Web/wwwroot'));const out=path.resolve(__dirname,'../docs/qa/platform-owner');fs.mkdirSync(out,{recursive:true});
 const shot=async n=>{const r=await b.command('Page.captureScreenshot',{format:'png',captureBeyondViewport:false});fs.writeFileSync(path.join(out,n+'.png'),Buffer.from(r.data,'base64'));};
 async function until(fn){for(let i=0;i<120;i++){try{if(await b.eval(fn))return;}catch(_){}await b.delay(50);}throw Error('Timed out: '+fn);}
 async function go(view,id){await b.goto('/platform-owner/'+view+'/'+(id?'?id='+encodeURIComponent(id):''));await until(()=>document.getElementById('ownerContent')&&!document.getElementById('ownerContent').hidden);assert.equal(await b.eval(()=>{const ids=[...document.querySelectorAll('[id]')].map(n=>n.id);return new Set(ids).size===ids.length;}),true);}
 async function submit(method,values){await b.eval(({method,values})=>{const f=document.getElementById('owner-form-'+method);for(const [name,value]of Object.entries(values))f.elements[name].value=value;f.querySelectorAll('[type=checkbox]').forEach(n=>n.checked=true);f.requestSubmit();},{method,values});await b.delay(180);}
 try{
  await b.goto('/platform-owner/dashboard/');await until(()=>location.pathname.endsWith('/platform-owner/login/'));
  await signInAs(b,'admin','/platform-owner/login/');await until(()=>!!document.getElementById('ownerPreviewConsent'));
  await b.eval(()=>{document.getElementById('ownerPreviewConsent').click();document.getElementById('ownerEnter').click();});await b.delay(100);
  assert.match(await b.eval(()=>document.getElementById('ownerFeedback').textContent),/company workspace/);
  assert.equal(await b.eval(()=>sessionStorage.getItem('safePermitOwnerPreviewSession:v1')),null);
  const companySession=await b.eval(()=>({session:sessionStorage.getItem('safePermitAccountSession:v1'),users:localStorage.getItem('safePermitAdminUsers')}));assert.notEqual(companySession.session,null,'the company session stays');
  await b.goto('/admin/subscription/');await until(()=>window.SafePermitCommercialRepository&&document.getElementById('subscriptionStatus').textContent!=='—');
  const request=await b.eval(async()=>{await SafePermitCommercialRepository.saveBillingProfile({legalName:'QA Commercial Company',billingEmail:'billing@example.test',address:'QA Address'});return SafePermitCommercialRepository.requestInvoice({kind:'quotation'},crypto.randomUUID());});
  const preserved=await b.eval(()=>{const fixtures={'safePermitSubmittedPermits':'[{"id":"QA-UNCHANGED"}]','safePermitAdminSitesAreas':'[]','safePermitAdminUsers':localStorage.getItem('safePermitAdminUsers'),'safepermit:safety-suite:v1:incidents':'[]'};Object.entries(fixtures).forEach(([k,v])=>localStorage.setItem(k,v));sessionStorage.removeItem('safePermitAccountSession:v1');return fixtures;});
  await b.goto('/platform-owner/login/');await b.eval(()=>{document.getElementById('ownerPreviewConsent').click();document.getElementById('ownerEnter').click();});await until(()=>location.pathname.endsWith('/platform-owner/dashboard/'));await until(()=>!document.getElementById('ownerContent').hidden);
  assert.equal(await b.eval(()=>document.querySelectorAll('[data-sp-nav-id]').length),0);
  await b.command('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
  await go('profile');
  assert.match(await b.eval(()=>document.getElementById('ownerContent').textContent),/local owner preview/i);
  assert.equal(await b.eval(()=>document.querySelectorAll('#ownerContent form').length),0);
  assert.equal(await b.eval(()=>{
   const sidebar=document.getElementById('ownerSidebar');
   return innerWidth>820 && !sidebar.hidden && sidebar.getBoundingClientRect().width>0;
  }),true,'the owner sidebar remains visible on the desktop profile');
  await shot('owner-profile-preview-desktop');
  await go('requests',request.id);await submit('updateLead',{status:'contacted',note:'QA contacted the billing contact outside the prototype'});
  await go('companies');await submit('createCompany',{requestId:request.id,name:'QA Commercial Company',email:'billing@example.test'});
  const companyId=await b.eval(()=>SafePermitBusinessPreview.read().companies[0].id);
  const before=await b.eval(()=>localStorage.getItem(SafePermitBusinessPreview.key));
  const rejected=await b.eval(async companyId=>{try{await SafePermitOwnerRepository.createQuote({companyId,currency:'JOD',total:'199.0001',sites:1,users:20,validUntil:'2099-01-01',scope:'QA agreed annual scope and training'},crypto.randomUUID());return 'bad';}catch(e){return e.code;}},companyId);assert.equal(rejected,'INVALID_INPUT');
  assert.equal(await b.eval(()=>localStorage.getItem(SafePermitBusinessPreview.key)),before);
  await go('quotes');await submit('createQuote',{companyId,currency:'JOD',total:'199.000',sites:'1',users:'20',validUntil:'2099-01-01',scope:'QA annual subscription including training and hosting'});
  const quoteId=await b.eval(()=>SafePermitBusinessPreview.read().quotes[0].id);
  assert.equal(await b.eval(async quoteId=>{try{await SafePermitOwnerRepository.createSubscription({quoteId,startDate:'2026-01-01',endDate:'2027-01-01'},crypto.randomUUID());return 'bad';}catch(e){return e.code;}},quoteId),'ACCEPT_QUOTE_FIRST');
  await go('quotes',quoteId);await submit('updateQuote',{status:'sent',note:'QA quotation delivered outside this local preview'});
  await go('quotes',quoteId);await submit('updateQuote',{status:'accepted',note:'QA customer acceptance verified outside this preview'});
  const dates=await b.eval(()=>({startDate:new Date().toISOString().slice(0,10),endDate:new Date(Date.now()+365*86400000).toISOString().slice(0,10)}));
  await go('subscriptions');await submit('createSubscription',{quoteId,...dates});
  const subscriptionId=await b.eval(()=>SafePermitBusinessPreview.read().subscriptions[0].id);
  assert.equal(await b.eval(async subscriptionId=>{try{await SafePermitOwnerRepository.confirmSetup({subscriptionId,note:'QA external setup confirmation verified'},crypto.randomUUID());return 'bad';}catch(e){return e.code;}},subscriptionId),'PAYMENT_FIRST');
  await go('invoices');await submit('issueInvoice',{subscriptionId,dueDate:dates.endDate});
  const invoiceId=await b.eval(()=>SafePermitBusinessPreview.read().invoices[0].id);
  assert.equal(await b.eval(async()=>{const d=SafePermitBusinessPreview.read(),o=d.operations.find(o=>o.kind==='invoice');await SafePermitOwnerRepository.issueInvoice(JSON.parse(o.payload),o.id);return SafePermitBusinessPreview.read().invoices.length;}),1);
  await go('invoices',invoiceId);await submit('recordPayment',{reference:'QA-TRANSFER-001',paidDate:dates.startDate,note:'QA full transfer amount verified against external statement'});
  assert.equal(await b.eval(()=>SafePermitBusinessPreview.read().invoices[0].totalMinor),199000);
  assert.equal(await b.eval(()=>SafePermitBusinessPreview.read().subscriptions[0].status),'paid-awaiting-setup');
  await go('subscriptions',subscriptionId);await submit('confirmSetup',{note:'QA setup completed on the separately managed test deployment'});
  assert.equal(await b.eval(()=>SafePermitBusinessPreview.read().subscriptions[0].status),'active');
  await b.command('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});await go('dashboard');await shot('owner-overview-desktop');
  await b.command('Emulation.setDeviceMetricsOverride',{width:390,height:844,deviceScaleFactor:1,mobile:false});await go('invoices',invoiceId);await b.eval(()=>{SafePermitI18n.setLanguage('ar');SafePermitTheme.setTheme('dark');});await b.delay(100);
  assert.equal(await b.eval(()=>document.documentElement.scrollWidth>innerWidth+1),false);await shot('owner-invoice-mobile-ar');
  await b.eval(()=>document.getElementById('ownerMenuOpen').click());
  assert.equal(await b.eval(()=>document.getElementById('ownerMain').inert),true);
  assert.equal(await b.eval(()=>document.getElementById('ownerSidebar').getAttribute('aria-modal')),'true');
  await b.eval(()=>document.getElementById('ownerSignOut').focus());await b.key('Tab');
  assert.equal(await b.eval(()=>document.activeElement.closest('#ownerSidebar')!==null),true);
  await b.key('Escape');
  assert.equal(await b.eval(()=>document.getElementById('ownerMain').inert),false);
  assert.equal(await b.eval(()=>document.getElementById('ownerSidebar').hidden),true);
  assert.equal(await b.eval(()=>document.activeElement.id),'ownerMenuOpen');
  await b.eval(v=>sessionStorage.setItem('safePermitAccountSession:v1',v.session),companySession);
  assert.equal(await b.eval(async()=>{try{await SafePermitOwnerRepository.snapshot();return 'bad';}catch(e){return e.code;}}),'OWNER_REQUIRED');
  await b.goto('/admin/subscription/');await b.delay(300);const billing=await b.eval(()=>SafePermitCommercialRepository.getBilling());
  assert.equal(await b.eval(()=>typeof window.SafePermitOwnerRepository),'undefined');assert.equal(await b.eval(()=>typeof window.SafePermitBusinessPreview),'undefined');
  assert.equal(billing.invoices.length,1);assert.equal(billing.invoices[0].status,'paid');assert.equal(billing.subscription.includedSites,1);
  const unrelated=await b.eval(async()=>{const old=SafePermitAccounts;window.SafePermitAccounts={sessionAccount(){return {id:'unrelated-admin',createdAt:'2099-01-01',workspaceRole:'admin'};}};try{return await SafePermitCommercialRepository.getBilling();}finally{window.SafePermitAccounts=old;}});assert.equal(unrelated.invoices.length,0);assert.equal(unrelated.subscription,null);
  assert.deepEqual(await b.eval(keys=>Object.fromEntries(keys.map(k=>[k,localStorage.getItem(k)])),Object.keys(preserved)),preserved);
  await b.eval(()=>sessionStorage.removeItem('safePermitAccountSession:v1'));await go('quotes');
  const failure=await b.eval(async companyId=>{const proto=Storage.prototype,original=proto.setItem,before=localStorage.getItem(SafePermitBusinessPreview.key);proto.setItem=function(k,v){if(k===SafePermitBusinessPreview.key)return;return original.call(this,k,v);};try{await SafePermitOwnerRepository.createQuote({companyId,currency:'USD',total:'10.00',sites:1,users:1,validUntil:'2099-01-01',scope:'QA retry preserves the previous data'},crypto.randomUUID());return {bad:true};}catch(e){return {code:e.code,unchanged:before===localStorage.getItem(SafePermitBusinessPreview.key)};}finally{proto.setItem=original;}},companyId);
  assert.deepEqual(failure,{code:'SAVE_FAILED',unchanged:true});assert.deepEqual(b.errors,[]);
 }finally{await b.close();}
});
