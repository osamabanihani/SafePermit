/* Browser-local task/permit contract. No server authorization is claimed. */
(function(root){
  'use strict';
  const KEY='safePermitWorkAssignments:v1',stamp=user=>String(user?.createdAt||'legacy'),RELEASED=Object.freeze(['Rejected','Cancelled','Expired']);
  const account=()=>root.SafePermitAccounts?.sessionAccount()||null;
  const fail=message=>{throw Error(message);};
  const text=value=>String(value??'').trim();
  const slug=value=>text(value).toLowerCase().replaceAll(' ','-');
  function locations(){
    const raw=root.localStorage.getItem('safePermitAdminSitesAreas');if(raw===null)return [];
    let sites;try{sites=JSON.parse(raw);}catch(_){return fail('Company locations cannot be read. Ask Admin to review Sites & Areas.');}
    if(!Array.isArray(sites)||sites.some(s=>!s||!text(s.id)||!text(s.name)||!Array.isArray(s.areas)||s.areas.some(a=>!a||!text(a.id)||!text(a.name))))return fail('Company locations are invalid. Ask Admin to review Sites & Areas.');
    return sites.filter(s=>s.status==='Active').map(s=>({...s,areas:s.areas.filter(a=>a.status==='Active')}));
  }
  function read(){
    const raw=root.localStorage.getItem(KEY);if(raw===null)return [];
    let rows;try{rows=JSON.parse(raw);}catch(_){return fail('Work assignments cannot be read. Existing records were preserved.');}
    if(!Array.isArray(rows)||rows.some(t=>!t||!text(t.id)||!text(t.supervisorId)||!text(t.supervisorCreatedAt)||!Array.isArray(t.workers)||!t.workers.length||t.workers.some(w=>!text(w.id)||!text(w.createdAt))))return fail('Work assignments are invalid. Existing records were preserved.');
    if(new Set(rows.map(t=>t.id)).size!==rows.length)return fail('Duplicate work assignment IDs require review.');
    return rows;
  }
  function isWorker(task,user=account()){return !!(user&&user.role==='Worker'&&task.workers.some(w=>w.id===String(user.id)&&w.createdAt===stamp(user)));}
  function isSupervisor(task,user=account()){return !!(user&&user.role==='Supervisor'&&task.supervisorId===String(user.id)&&task.supervisorCreatedAt===stamp(user));}
  // A task with planned hazards stays with the supervisor and the safety officer until it is released; workers never see a draft.
  const released=task=>!task.stage||task.stage==='released';
  function list(){const user=account();return read().filter(task=>(isWorker(task,user)&&released(task))||isSupervisor(task,user));}
  function get(id){return list().find(task=>task.id===text(id))||null;}
  function canReview(permit,user=account()){
    if(!user)return true;if(user.role!=='Supervisor')return false;
    const basic=permit?.basicInfo||{};
    if(basic.supervisorAccountId)return basic.supervisorAccountId===String(user.id)&&basic.supervisorAccountCreatedAt===stamp(user);
    // Old named assignments remain readable; synthetic sup-001 aliases never identify a new account.
    return text(basic.supervisor)===String(user.id)||text(basic.supervisor).toLowerCase()===text(user.name).toLowerCase();
  }
  // A permit keeps a slug for its area and an account id for its supervisor. Show the names those point to, never an invented one.
  function areaName(basic){
    try{
      const site=locations().find(s=>s.name===basic?.site),area=site?.areas.find(a=>slug(a.name)===basic?.area);
      if(area)return area.name;
    }catch(_){/* catalog unreadable: fall back to a readable form of the slug */}
    return text(basic?.area).replace(/-/g,' ').replace(/\b\w/g,c=>c.toUpperCase());
  }
  // Work types the Admin turned off (Permit types page); the six built-in ids match the task form values.
  function inactiveTypes(){
    try{const rows=JSON.parse(root.localStorage.getItem('safePermitAdminPermitTypes')||'null');
      return Array.isArray(rows)?rows.filter(t=>t&&t.status==='Inactive').map(t=>String(t.id)):[];}catch(_){return [];}
  }
  function typeAvailable(id){return !inactiveTypes().includes(String(id));}
  function supervisorName(basic){
    const id=text(basic?.supervisorAccountId||basic?.supervisor);
    try{const user=root.SafePermitAccounts?.listUsers?.().find(u=>String(u.id)===id&&u.role==='Supervisor');if(user)return user.name;}catch(_){/* accounts unavailable */}
    return '';
  }
  function permits(){
    const raw=root.localStorage.getItem('safePermitSubmittedPermits');if(raw===null)return [];
    let rows;try{rows=JSON.parse(raw);}catch(_){return fail('Permit records cannot be read. Reload after reviewing storage.');}
    if(!Array.isArray(rows))return fail('Permit records cannot be read.');return rows;
  }
  function workerPermit(task,worker=account()){
    const actor=account();if(actor?.role==='Worker'&&(String(worker?.id)!==String(actor.id)||stamp(worker)!==stamp(actor)))return null;
    const rows=permits();const latest=JSON.parse(root.localStorage.getItem('safePermitSubmittedPermit')||'null');if(latest&&!rows.some(p=>p.id===latest.id))rows.push(latest);
    const mine=rows.filter(p=>p.basicInfo?.assignmentId===task.id&&p.ownerAccountId===String(worker.id)&&p.ownerAccountCreatedAt===stamp(worker));
    // A Rejected or Cancelled permit is finished history; a newer permit for the same task takes its place.
    return mine.find(p=>!RELEASED.includes(p.status))||mine[0]||null;
  }
  // The worker's latest Rejected permit for a task, so a replacement permit can start from its hazards (evidence is still redone).
  function rejectedPermit(task,worker=account()){
    const actor=account();if(actor?.role==='Worker'&&(String(worker?.id)!==String(actor.id)||stamp(worker)!==stamp(actor)))return null;
    const mine=permits().filter(p=>p.status==='Rejected'&&p.basicInfo?.assignmentId===task.id&&p.ownerAccountId===String(worker.id)&&p.ownerAccountCreatedAt===stamp(worker));
    return mine.sort((a,b)=>String(b.updatedAt||b.submittedAt||'').localeCompare(String(a.updatedAt||a.submittedAt||'')))[0]||null;
  }
  // The permit that still occupies this worker's task. Rejected/Cancelled ones do not, so the worker can start over.
  function activePermit(task,worker=account()){const permit=workerPermit(task,worker);return permit&&!RELEASED.includes(permit.status)?permit:null;}
  function save(task){
    const before=root.localStorage.getItem(KEY),rows=read();if(rows.some(t=>t.id===task.id))return fail('Assignment ID already exists.');
    if(root.localStorage.getItem(KEY)!==before)return fail('Assignments changed in another tab. Reload and retry.');
    root.localStorage.setItem(KEY,JSON.stringify([task,...rows]));root.dispatchEvent(new CustomEvent('safepermit:assignments-updated'));return task;
  }
  // Shared by create and update: the supervisor-owned scope of a task, checked the same way both times.
  function scopeFrom(input,user){
    const site=locations().find(s=>s.id===input.siteId),area=site?.areas.find(a=>a.id===input.areaId);
    if(!site||!area)return fail('Choose an active company site and work area.');
    const basic={permitType:input.permitType,workTitle:text(input.title),description:text(input.description),site:site.name,area:area.name,
      startDate:input.startDate,startTime:input.startTime,endDate:input.endDate,endTime:input.endTime,supervisor:user.id,workerCount:'1'};
    if(!['electrical','hot-work','height','confined','excavation','general'].includes(basic.permitType)||!basic.workTitle||basic.workTitle.length>80||!basic.description||basic.description.length>500)return fail('Enter the work type, task title and scope within the field limits.');
    if(!typeAvailable(basic.permitType))return fail(document.documentElement.lang==='ar'?'هذا النوع من العمل معطّل من الأدمن. اختر نوعًا آخر.':'This work type is turned off by the Admin. Choose another type.');
    const errors=root.SafePermitData.validateBasicInfo(basic);if(Object.keys(errors).length)return fail(Object.values(errors).join(' '));
    // Maximum Permit Duration (Admin settings) limits how long a task may be scheduled.
    try{
      const max=Number(JSON.parse(root.localStorage.getItem('safePermitAdminSettings')||'null')?.maximumPermitDuration);
      const span=(Date.parse(basic.endDate+'T'+basic.endTime)-Date.parse(basic.startDate+'T'+basic.startTime))/3600000;
      if(Number.isFinite(max)&&max>0&&span>max)return fail(document.documentElement.lang==='ar'?'مدة المهمة أطول من الحد الأقصى للتصريح الذي حدده الأدمن ('+max+' ساعة). قصّر الجدول.':'The task is scheduled for longer than the maximum permit duration the Admin set ('+max+' hours). Shorten the schedule.');
    }catch(error){if(error&&/maximum permit duration|الحد الأقصى/.test(error.message))throw error;/* unreadable settings: no limit */}
    // Workers could never submit a permit for a schedule that is already over, so do not assign one.
    if(root.SafePermitData.endHasPassed({basicInfo:basic}))return fail(document.documentElement.lang==='ar'?'انتهى موعد المهمة المحدد. اختر جدولًا حاليًا.':'The task end time has already passed. Choose a current schedule.');
    return {site,area,basic};
  }
  // Planned hazards are set by the supervisor and recommended by the safety officer before work is assigned; the worker adds to them, never removes them.
  function cleanHazards(raw){
    const ar=document.documentElement.lang==='ar';
    if(!Array.isArray(raw)||!raw.length)return fail(ar?'أضف خطرًا واحدًا على الأقل مع إجراءات التحكم.':'Add at least one hazard with its controls.');
    if(raw.length>20)return fail(ar?'20 خطرًا كحد أقصى.':'At most 20 hazards.');
    return raw.map((h,i)=>{
      const n=i+1,hazard=text(h&&h.hazard),controls=text(h&&h.controls);
      const num=v=>Number.isInteger(Number(v))&&Number(v)>=1&&Number(v)<=5?Number(v):0;
      const il=num(h&&h.initialLikelihood),is=num(h&&h.initialSeverity),rl=num(h&&h.residualLikelihood),rs=num(h&&h.residualSeverity);
      if(hazard.length<3||hazard.length>200)return fail(ar?'الخطر '+n+': اكتب اسم الخطر (3 أحرف أو أكثر).':'Hazard '+n+': name the hazard (3 characters or more).');
      if(controls.length<10||controls.length>500)return fail(ar?'الخطر '+n+': اكتب إجراءات تحكم محددة (10 أحرف أو أكثر).':'Hazard '+n+': write specific controls (10 characters or more).');
      if(!il||!is||!rl||!rs)return fail(ar?'الخطر '+n+': اختر الاحتمالية والشدة قبل الإجراءات وبعدها.':'Hazard '+n+': rate likelihood and severity before and after the controls.');
      const initialScore=il*is,residualScore=rl*rs;
      if(residualScore>=10||residualScore>=initialScore)return fail(ar?'الخطر '+n+': يجب أن تخفّض الإجراءات الخطر إلى أقل من 10 وأقل من الأولي.':'Hazard '+n+': the controls must bring the risk below 10 and below the starting score.');
      return {hazard,controls,initialLikelihood:il,initialSeverity:is,initialScore,residualLikelihood:rl,residualSeverity:rs,residualScore,source:'baseline'};
    });
  }
  const sameHazards=(a,b)=>JSON.stringify(a)===JSON.stringify(b);
  function stageOf(task){return task.stage||'released';}
  // Rewrite one task under the same optimistic check the other writers use.
  function mutateTask(id,change){
    const before=root.localStorage.getItem(KEY),rows=read(),task=rows.find(t=>t.id===text(id));
    if(!task)return fail('Task not found.');
    const next=change(task);
    if(root.localStorage.getItem(KEY)!==before)return fail('Assignments changed in another tab. Reload and retry.');
    root.localStorage.setItem(KEY,JSON.stringify(rows.map(t=>t.id===task.id?next:t)));root.dispatchEvent(new CustomEvent('safepermit:assignments-updated'));return next;
  }
  function safetyQueue(){const user=account();return user&&user.role==='Safety Officer'?read().filter(t=>t.stage==='awaiting-safety'):[];}
  function recommend(taskId,input){
    const user=account();if(!user||user.role!=='Safety Officer')return fail("Only a safety officer can recommend a task's hazards.");
    return mutateTask(taskId,task=>{
      if(task.stage!=='awaiting-safety')return fail('This task is not waiting for a recommendation.');
      const hazards=cleanHazards(input&&input.hazards),sent=(task.baseline&&task.baseline.hazards)||[];
      const record={decision:'recommended',comment:text(input&&input.comment),by:text(user.name),byId:String(user.id),at:new Date().toISOString(),changed:!sameHazards(hazards,sent)};
      return {...task,stage:'recommended',baseline:{...task.baseline,hazards,recommendation:record,history:[...((task.baseline&&task.baseline.history)||[]),{hazards:sent,sentAt:task.baseline&&task.baseline.sentAt}]}};
    });
  }
  function sendBack(taskId,comment){
    const user=account();if(!user||user.role!=='Safety Officer')return fail("Only a safety officer can return a task's hazards.");
    const note=text(comment);if(note.length<5)return fail(document.documentElement.lang==='ar'?'اكتب ما يجب على المشرف تصحيحه (5 أحرف أو أكثر).':'Say what the supervisor should fix (5 characters or more).');
    return mutateTask(taskId,task=>{
      if(task.stage!=='awaiting-safety')return fail('This task is not waiting for a recommendation.');
      return {...task,stage:'returned',baseline:{...task.baseline,recommendation:{decision:'returned',comment:note,by:text(user.name),byId:String(user.id),at:new Date().toISOString()}}};
    });
  }
  function resend(taskId,hazards){
    const user=account();
    return mutateTask(taskId,task=>{
      if(!isSupervisor(task,user))return fail('Only the supervisor who assigned this task can change it.');
      if(task.stage!=='returned')return fail('Only a returned task can be sent again.');
      return {...task,stage:'awaiting-safety',baseline:{hazards:cleanHazards(hazards),sentAt:new Date().toISOString(),recommendation:null,history:[...((task.baseline&&task.baseline.history)||[]),{hazards:task.baseline&&task.baseline.hazards,recommendation:task.baseline&&task.baseline.recommendation}]}};
    });
  }
  function release(taskId){
    const user=account();
    return mutateTask(taskId,task=>{
      if(!isSupervisor(task,user))return fail('Only the supervisor who assigned this task can release it.');
      if(task.stage!=='recommended')return fail(document.documentElement.lang==='ar'?'لا يمكن الإطلاق قبل توصية موظف السلامة.':'The safety officer must recommend the hazards before the task is released.');
      return {...task,stage:'released',releasedAt:new Date().toISOString()};
    });
  }
  // Which of the task's planned hazards are missing from a worker's assessment (same hazard and controls).
  function baselineMissing(task,hazards){
    const given=Array.isArray(hazards)?hazards:[];
    return ((task&&task.baseline&&task.baseline.hazards)||[]).filter(b=>!given.some(h=>text(h&&h.hazard)===b.hazard&&text(h&&h.controls)===b.controls));
  }
  function create(input){
    const user=account();if(user?.role!=='Supervisor'||user.mustChangePassword)return fail('Sign in as a supervisor before assigning work.');
    const ids=[...new Set(input.workerIds||[])],users=root.SafePermitAccounts.listUsers();
    if(!ids.length||ids.length>50)return fail('Choose between 1 and 50 named workers.');
    const workers=ids.map(id=>users.find(u=>u.id===id&&u.role==='Worker'&&u.status==='Active')||fail('A selected worker is no longer active. Refresh the list.'));
    const {site,area,basic}=scopeFrom(input,user),hazards=cleanHazards(input.hazards);
    return save({id:'TASK-'+root.crypto.randomUUID(),stage:'awaiting-safety',baseline:{hazards,sentAt:new Date().toISOString(),recommendation:null,history:[]},title:basic.workTitle,description:basic.description,permitType:basic.permitType,
      siteId:site.id,areaId:area.id,site:site.name,area:area.name,startDate:basic.startDate,startTime:basic.startTime,endDate:basic.endDate,endTime:basic.endTime,
      supervisorId:String(user.id),supervisorName:user.name,supervisorCreatedAt:stamp(user),createdAt:new Date().toISOString(),
      workers:workers.map(w=>({id:String(w.id),name:w.name,createdAt:stamp(w)}))});
  }
  // The scope can be corrected only while no worker permit for the task is under review or approved: those were judged against the old scope.
  const EDITABLE=Object.freeze(['Returned for Correction','Rejected','Cancelled','Expired']);
  function scopeLock(task){
    const live=task.workers.map(w=>workerPermit(task,w)).filter(p=>p&&!EDITABLE.includes(p.status));
    if(!live.length)return '';
    return document.documentElement.lang==='ar'?'لا يمكن تعديل النطاق: يوجد تصريح قيد المراجعة أو معتمد لهذه المهمة. أرجعه للتصحيح أو ارفضه أولًا.':'The scope cannot be changed: a permit for this task is under review or approved. Return or reject it first.';
  }
  function update(taskId,input){
    const user=account();if(user?.role!=='Supervisor'||user.mustChangePassword)return fail('Sign in as a supervisor before changing work.');
    const task=get(taskId);if(!task||!isSupervisor(task,user))return fail('Only the supervisor who assigned this task can change it.');
    const lock=scopeLock(task);if(lock)return fail(lock);
    const {site,area,basic}=scopeFrom(input,user);
    const before=root.localStorage.getItem(KEY),rows=read();
    if(root.localStorage.getItem(KEY)!==before)return fail('Assignments changed in another tab. Reload and retry.');
    const ar=document.documentElement.lang==='ar';
    // Once released, the planned hazards belong to this kind of work in this place: changing either needs a new task and a new recommendation.
    if(task.baseline&&stageOf(task)==='released'&&(basic.permitType!==task.permitType||site.id!==task.siteId||area.id!==task.areaId))
      return fail(ar?'لا يمكن تغيير نوع العمل أو الموقع بعد إطلاق المهمة، لأن مخاطرها أُقرّت لهما. أنشئ مهمة جديدة.':'The work type and location cannot change after release, because the hazards were recommended for them. Create a new task.');
    const next={...task,title:basic.workTitle,description:basic.description,permitType:basic.permitType,siteId:site.id,areaId:area.id,site:site.name,area:area.name,
      startDate:basic.startDate,startTime:basic.startTime,endDate:basic.endDate,endTime:basic.endTime,updatedAt:new Date().toISOString()};
    // A recommendation covered the old scope: if it changes before release, the safety officer reviews the hazards again.
    if(task.stage==='recommended'){
      next.stage='awaiting-safety';
      next.baseline={...task.baseline,sentAt:new Date().toISOString(),recommendation:null,history:[...((task.baseline&&task.baseline.history)||[]),{hazards:task.baseline&&task.baseline.hazards,recommendation:task.baseline&&task.baseline.recommendation}]};
    }
    root.localStorage.setItem(KEY,JSON.stringify(rows.map(t=>t.id===task.id?next:t)));
    root.dispatchEvent(new CustomEvent('safepermit:assignments-updated'));return next;
  }
  function validateBasic(basic,{existing=null}={}){
    const user=account();if(!user)return; // Explicit legacy demonstration stays available.
    if(user.role!=='Worker')return fail('Only the assigned worker can prepare this permit.');
    if(existing&&!existing.basicInfo?.assignmentId&&!basic.assignmentId)return; // Preserve historical correction cycles.
    const task=get(basic.assignmentId);if(!task||!isWorker(task,user))return fail('Choose a task assigned to your account from My tasks.');
    if(!existing&&activePermit(task,user))return fail('You already submitted a permit for this assignment. Open it from My permits.');
    if(existing&&existing.basicInfo.assignmentId!==task.id)return fail('A correction must keep its original work assignment.');
    const site=locations().find(s=>s.id===task.siteId),area=site?.areas.find(a=>a.id===task.areaId);
    if(!site||!area)return fail('This task location is inactive. Ask Admin and your supervisor to review it.');
    const supervisor=root.SafePermitAccounts.listUsers().find(u=>u.id===task.supervisorId&&stamp(u)===task.supervisorCreatedAt&&u.role==='Supervisor'&&u.status==='Active');
    if(!supervisor)return fail('The assigning supervisor is unavailable. Ask Admin to review the assignment.');
    const fixed={permitType:task.permitType,workTitle:task.title,description:task.description,site:task.site,area:slug(task.area),startDate:task.startDate,startTime:task.startTime,endDate:task.endDate,endTime:task.endTime,supervisor:task.supervisorId};
    if(Object.entries(fixed).some(([key,value])=>basic[key]!==value)||String(basic.workerCount)!=='1'||basic.supervisorAccountId!==task.supervisorId||basic.supervisorAccountCreatedAt!==task.supervisorCreatedAt)return fail('Task details changed. Open the assigned task again; do not substitute another supervisor, location or worker.');
  }
  function fingerprint(basic){return JSON.stringify(Object.fromEntries(Object.keys(basic||{}).filter(key=>!['_draftMeta','workerName'].includes(key)).sort().map(key=>[key,basic[key]])));}
  function evidenceContext(){const storage=root.SafePermitAccountData?.storage||root.localStorage,basic=JSON.parse(storage.getItem('safePermitDraftBasicInfo')||'null');return basic?.assignmentId?{assignmentId:basic.assignmentId,basicFingerprint:fingerprint(basic)}:{};}
  function evidenceIsCurrent(evidence){const current=evidenceContext();return !current.assignmentId||(evidence?.assignmentId===current.assignmentId&&evidence.basicFingerprint===current.basicFingerprint);}
  function evidenceMatches(basic,risk,checklist){return !basic?.assignmentId||([risk,checklist].every(e=>e?.assignmentId===basic.assignmentId&&e.basicFingerprint===fingerprint(basic))&&!baselineMissing(get(basic.assignmentId),risk?.hazards).length);}
  // One account-scoped shelf preserves complete wizard bundles when the worker chooses another task.
  const draftKeys=['safePermitDraftBasicInfo','safePermitDraftBasicInfo:recovery:v1','safePermitDraftRiskAssessment','safePermitDraftSafetyChecklist','safePermitCorrectionContext','safePermitCompleteDraft','safePermitWorkerAiSafetyReview','safePermitSubmittedDraftReceipt','safePermitAiPendingSuggestion'];
  const shelfKey='safePermitDraftTaskShelf:v1';
  function shelf(storage){
    const value=JSON.parse(storage.getItem(shelfKey)||'{}');
    if(!value||typeof value!=='object'||Array.isArray(value))return fail('Saved task drafts cannot be read. Existing data was preserved.');
    return value;
  }
  function preserveDraft(){
    const storage=root.SafePermitAccountData.storage;
    const values=Object.fromEntries(draftKeys.map(key=>[key,storage.getItem(key)]));
    const basic=JSON.parse(values.safePermitDraftBasicInfo||'null');
    if(!basic&&!values['safePermitDraftBasicInfo:recovery:v1'])return;
    const correction=JSON.parse(values.safePermitCorrectionContext||'null');
    const recovered=JSON.parse(values['safePermitDraftBasicInfo:recovery:v1']||'null');
    const id=correction?.id?'correction:'+correction.id:basic?.assignmentId||recovered?.data?.assignmentId||'legacy';
    const saved=shelf(storage);saved[id]={savedAt:new Date().toISOString(),values};
    const raw=JSON.stringify(saved);storage.setItem(shelfKey,raw);
    if(storage.getItem(shelfKey)!==raw)return fail('Draft backup could not be confirmed. The working copy was preserved.');
  }
  function correctionDraft(permit){
    const value=shelf(root.SafePermitAccountData.storage)['correction:'+permit.id];
    if(!value?.values)return null;
    const context=JSON.parse(value.values.safePermitCorrectionContext||'null');
    const previous=context?.originalPermit;
    return previous?.id===permit.id&&previous?.revision===permit.revision&&previous?.updatedAt===permit.updatedAt?value.values:null;
  }
  function switchDraft(taskId){
    const task=get(taskId);if(!task||!isWorker(task,account()))return fail('Task is not assigned to this account.');
    const storage=root.SafePermitAccountData.storage;
    const before=Object.fromEntries(draftKeys.map(key=>[key,storage.getItem(key)]));
    const correction=JSON.parse(before.safePermitCorrectionContext||'null');
    const current=JSON.parse(before.safePermitDraftBasicInfo||'null');
    const recovered=JSON.parse(before['safePermitDraftBasicInfo:recovery:v1']||'null');
    const currentId=current?.assignmentId||recovered?.data?.assignmentId;
    if(currentId===taskId&&!correction)return;
    if((current||recovered)&&!currentId&&!correction)return fail('Review the existing draft before switching tasks.');
    const oldShelf=storage.getItem(shelfKey),saved=shelf(storage);
    const target=saved[taskId];
    if(target&&(!target.values||draftKeys.some(key=>target.values[key]!==null&&typeof target.values[key]!=='string')))return fail('Saved task draft is invalid. Existing data was preserved.');
    if(currentId||correction?.id)saved[correction?.id?'correction:'+correction.id:currentId]={savedAt:new Date().toISOString(),values:before};
    const next=target?.values||Object.fromEntries(draftKeys.map(key=>[key,null]));
    if(draftKeys.some(key=>storage.getItem(key)!==before[key])||storage.getItem(shelfKey)!==oldShelf)return fail('Draft changed in another tab. Reload before switching.');
    // Save the source before touching the working copy; keep that backup even if restoration fails.
    const raw=JSON.stringify(saved);storage.setItem(shelfKey,raw);
    if(storage.getItem(shelfKey)!==raw)return fail('Draft backup could not be confirmed. The working copy was preserved.');
    try{
      draftKeys.forEach(key=>next[key]===null?storage.removeItem(key):storage.setItem(key,next[key]));
      if(draftKeys.some(key=>storage.getItem(key)!==next[key]))throw Error('Draft restoration could not be confirmed');
    }
    catch(error){
      let restored=true;draftKeys.forEach(key=>{try{before[key]===null?storage.removeItem(key):storage.setItem(key,before[key]);}catch(_){restored=false;}});
      return fail(restored?'Task switch failed. The original working draft is unchanged.':'Task switch failed. A complete source backup remains in saved task drafts. Reload before editing.');
    }
  }
  function drafts(){
    const storage=root.SafePermitAccountData.storage,current=root.SafePermitAccountData.readDraft(),saved=shelf(storage),rows=[];
    if(current)rows.push(current);
    Object.entries(saved).forEach(([id,entry])=>{
      if(current?.assignmentId===id||!get(id)||activePermit(get(id),account()))return;
      const basic=JSON.parse(entry.values?.safePermitDraftBasicInfo||'null')||JSON.parse(entry.values?.['safePermitDraftBasicInfo:recovery:v1']||'null')?.data;
      if(basic?.assignmentId===id)rows.push(basic);
    });return rows;
  }
  function wizardReadiness(){
    const storage=root.SafePermitAccountData?.storage||root.localStorage;
    const basic=JSON.parse(storage.getItem('safePermitDraftBasicInfo')||'null');
    const risk=JSON.parse(storage.getItem('safePermitDraftRiskAssessment')||'null');
    const checklist=JSON.parse(storage.getItem('safePermitDraftSafetyChecklist')||'null');
    let basicReady=!!basic&&!Object.keys(root.SafePermitData.validateBasicInfo(basic)).length;
    if(basicReady&&account()){
      try{const context=JSON.parse(storage.getItem('safePermitCorrectionContext')||'null');validateBasic(basic,{existing:context?.id?root.SafePermitData.getPermit(context.id):null});}
      catch(_){basicReady=false;}
    }
    const task=basicReady&&basic.assignmentId?get(basic.assignmentId):null;
    return [basicReady,basicReady&&evidenceIsCurrent(risk)&&root.SafePermitData.hasAcceptableRisk({riskAssessment:risk})&&!baselineMissing(task,risk?.hazards).length,
      basicReady&&evidenceIsCurrent(checklist)&&root.SafePermitData.hasCompleteChecklist({id:'draft',safetyChecklist:{...checklist,permitId:'draft'}})];
  }
  function paintWizardProgress(){
    const match=location.pathname.match(/worker\/create-permit\/(risk-assessment|safety-checklist|review-submit)\//);if(!match)return;
    let ready;try{ready=wizardReadiness();}catch(_){ready=[false,false,false];}
    const prefix={'risk-assessment':'risk','safety-checklist':'checklist','review-submit':'review'}[match[1]],limit={'risk-assessment':1,'safety-checklist':2,'review-submit':3}[match[1]];
    document.querySelectorAll('.'+prefix+'-step').forEach((el,index)=>{
      if(index>=limit)return;
      el.classList.toggle('is-complete',ready[index]);
      const label=el.querySelector('small'),number=el.querySelector('span');
      if(label){label.removeAttribute('data-i18n-text');label.textContent=document.documentElement.lang==='ar'?(ready[index]?'محفوظة ومكتملة':'تحتاج مراجعة'):(ready[index]?'Saved and complete':'Needs review');}
      if(number)number.textContent=ready[index]?'✓':String(index+1);
    });
  }
  document.addEventListener('DOMContentLoaded',paintWizardProgress);
  document.addEventListener('safepermit:languagechange',paintWizardProgress);
  root.SafePermitAssignments=Object.freeze({locations,read,list,get,create,update,safetyQueue,recommend,sendBack,resend,release,baselineMissing,cleanHazards,stageOf,scopeLock,rejectedPermit,switchDraft,drafts,preserveDraft,correctionDraft,wizardReadiness,isWorker,isSupervisor,canReview,workerPermit,activePermit,areaName,supervisorName,typeAvailable,validateBasic,fingerprint,evidenceContext,evidenceMatches,evidenceIsCurrent});
})(window);
