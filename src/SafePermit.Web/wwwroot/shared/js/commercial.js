(function(root){
 'use strict';const host=document.querySelector('[data-commercial-page]');if(!host)return;
 const repo=root.SafePermitCommercialRepository,ar=()=>document.documentElement.lang==='ar',say=(en,arabic)=>ar()?arabic:en;
 let billing=null,busy=false,lastFeedback=null;const keys={demo:crypto.randomUUID(),quotation:crypto.randomUUID(),renewal:crypto.randomUUID()};
 function translate(){host.querySelectorAll('[data-commercial-en]').forEach(n=>n.textContent=ar()?n.dataset.commercialAr:n.dataset.commercialEn);if(billing)renderBilling();if(lastFeedback){const n=document.getElementById("commercialFeedback");n.textContent=say(lastFeedback[0],lastFeedback[1]);}}
 function feedback(en,arabic,error=false){const n=document.getElementById('commercialFeedback');if(!n)return;lastFeedback=[en,arabic];n.textContent=say(en,arabic);n.dataset.error=String(error);n.focus();}
 function error(e){const codes={ADMIN_REQUIRED:['Sign in as your company Admin to manage billing.','سجّل الدخول بحساب أدمن الشركة لإدارة الفوترة.'],BILLING_DETAILS_REQUIRED:['Save your company billing details first, then request a quotation.','احفظ بيانات فوترة شركتك أولًا، ثم اطلب عرض السعر.'],SUBSCRIPTION_REQUIRED:['No active agreement is available to renew. Request a quotation instead.','لا يوجد اتفاق فعّال للتجديد. اطلب عرض سعر أولًا.']};const m=codes[e.code]||['Could not save. Your inputs are still here. Check browser storage or your connection and retry.','تعذّر الحفظ. مدخلاتك ما زالت موجودة. تحقّق من تخزين المتصفح أو الاتصال وحاول مجددًا.'];feedback(...m,true);}
 async function run(button,work){if(busy)return;busy=true;button.disabled=true;button.setAttribute('aria-busy','true');try{await work();}catch(e){error(e);}finally{busy=false;button.disabled=false;button.removeAttribute('aria-busy');}}
 function saved(result){if(!result||!['browser-only','server'].includes(result.delivery)||typeof result.id!=='string')throw Error('INVALID_RESPONSE');if(result.delivery==='browser-only')feedback('Saved in this browser only. It has not been sent and no payment was taken. Reference: '+result.id,'تم الحفظ في هذا المتصفح فقط. لم يُرسل الطلب ولم يُخصم مبلغ. المرجع: '+result.id);else feedback('Request received. Reference: '+result.id,'تم استلام الطلب. المرجع: '+result.id);}
 function formData(form){return Object.fromEntries(new FormData(form));}
 function formatMoney(minor,currency){if(!Number.isSafeInteger(minor)||minor<0)throw Error('INVALID_AMOUNT');const format=new Intl.NumberFormat(ar()?'ar-JO':'en',{style:'currency',currency});return format.format(minor/(10**format.resolvedOptions().maximumFractionDigits));}
 function renderBilling(){
  const agreementStates={'pending-payment':['Awaiting payment record','بانتظار توثيق التحصيل'],'paid-awaiting-setup':['Paid · awaiting setup record','التحصيل موثّق · بانتظار توثيق التجهيز'],active:['Active agreement · preview','اتفاق فعّال · معاينة']};
  const state=billing.subscription?.status;
  document.getElementById('subscriptionStatus').textContent=billing.subscription?(billing.subscription.renewalDate<=new Date().toISOString().slice(0,10)?say('Agreement period ended','انتهت مدة الاتفاق'):agreementStates[state]?say(...agreementStates[state]):say('Agreement available','يوجد اتفاق')):say('No connected agreement','لا يوجد اتفاق مربوط');
  document.getElementById('subscriptionSites').textContent=billing.subscription?.includedSites??say('Defined in your quotation','تُحدّد في عرض السعر');
  document.getElementById('subscriptionRenewal').textContent=billing.subscription?.renewalDate||say('Not scheduled','غير محدد');
  document.getElementById('subscriptionNote').textContent=billing.subscription?say('Review your agreement before requesting renewal.','راجع اتفاقك قبل طلب التجديد.'):say('Save your billing details, then request a quotation. A request does not activate a subscription.','احفظ بيانات الفوترة ثم اطلب عرض سعر. الطلب لا يفعّل اشتراكًا.');
  document.getElementById('requestRenewal').hidden=!billing.subscription||!!(state&&state!=='active');
  const box=document.getElementById('invoiceList');box.replaceChildren();
  if(!billing.invoices.length){const e=document.createElement('p');e.className='sp-commercial__empty';e.textContent=say('No issued invoices. An invoice will appear here after the backend issues one.','لا توجد فواتير صادرة. ستظهر الفاتورة هنا عندما يصدرها الباك اند.');box.append(e);return;}
  const wrap=document.createElement('div');wrap.className='sp-commercial__table';const table=document.createElement('table'),caption=document.createElement('caption');caption.textContent=say('Issued company invoices','فواتير الشركة الصادرة');table.append(caption);const thead=document.createElement('thead'),tr=document.createElement('tr');[say('Invoice','الفاتورة'),say('Due date','الاستحقاق'),say('Amount','المبلغ'),say('Status','الحالة')].forEach(label=>{const th=document.createElement('th');th.scope='col';th.textContent=label;tr.append(th);});thead.append(tr);table.append(thead);const tbody=document.createElement('tbody');const states={issued:['Issued','صادرة'],paid:['Paid','مدفوعة'],overdue:['Overdue','متأخرة'],void:['Void','ملغاة']};
  billing.invoices.forEach(row=>{const tr=document.createElement('tr');const state=states[row.status]||['Unknown','غير معروفة'];[row.number,row.dueDate,formatMoney(row.totalMinor,row.currency),say(...state)].forEach(value=>{const td=document.createElement('td');td.textContent=value;tr.append(td);});tbody.append(tr);});table.append(tbody);wrap.append(table);box.append(wrap);
 }
 async function init(){
  if(!repo)return;
  translate();document.addEventListener('safepermit:languagechange',translate);
  if(repo.mode!=='local-preview')host.querySelectorAll('[data-commercial-demo]').forEach(n=>n.hidden=true);
  const form=document.getElementById('demoRequestForm');
  if(form){form.addEventListener('submit',e=>{e.preventDefault();if(!form.reportValidity())return;run(form.querySelector('[type=submit]'),async()=>{const data=formData(form);data.consent=form.elements.consent.checked;const result=await repo.submitDemo(data,keys.demo);saved(result);form.hidden=true;document.getElementById('newRequest').hidden=false;});});document.getElementById('newRequest').addEventListener('click',e=>{form.reset();form.hidden=false;e.currentTarget.hidden=true;keys.demo=crypto.randomUUID();document.getElementById('commercialFeedback').textContent='';lastFeedback=null;form.elements.company.focus();});}
  const profile=document.getElementById('billingProfileForm');if(profile){
   try{billing=await repo.getBilling();if(!billing||!Array.isArray(billing.invoices))throw Error('INVALID_RESPONSE');if(billing.profile)for(const [name,value]of Object.entries(billing.profile))if(profile.elements[name])profile.elements[name].value=value;renderBilling();}catch(e){error(e);host.querySelectorAll('button,input').forEach(n=>n.disabled=true);return;}
   profile.addEventListener('submit',e=>{e.preventDefault();if(!profile.reportValidity())return;run(profile.querySelector('[type=submit]'),async()=>{await repo.saveBillingProfile(formData(profile));keys.quotation=crypto.randomUUID();feedback(repo.mode==='local-preview'?'Billing details saved in this browser only.':'Billing details saved.',repo.mode==='local-preview'?'تم حفظ بيانات الفوترة في هذا المتصفح فقط.':'تم حفظ بيانات الفوترة.');});});
   [['requestQuotation','quotation'],['requestRenewal','renewal']].forEach(([id,kind])=>{const button=document.getElementById(id);button.addEventListener('click',()=>run(button,async()=>{const result=await repo.requestInvoice({kind},keys[kind]);saved(result);}));});
  }
  host.querySelectorAll('[type=submit]').forEach(n=>n.disabled=false);
 }
 init().catch(error);
})(window);
