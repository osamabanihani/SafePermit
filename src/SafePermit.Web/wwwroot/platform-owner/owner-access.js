/* A separate, explicitly labelled local preview. NOT company authentication. */
(function(root){
 'use strict';if(root.SafePermitOwnerAccess)return;
 const key='safePermitOwnerPreviewSession:v1';
 const error=code=>Object.assign(Error(code),{code});
 function companySession(){return !!sessionStorage.getItem('safePermitAccountSession:v1')||!!sessionStorage.getItem('safePermitDemoSession:v1')||!!localStorage.getItem('safePermitCurrentRole');}
 async function getSession(){
  if(companySession())return null;
  const raw=sessionStorage.getItem(key);if(!raw)return null;
  try{const s=JSON.parse(raw);return s.scope==='platform-owner'&&s.mode==='local-preview'&&Number.isFinite(s.expiresAt)&&s.expiresAt>Date.now()&&s.expiresAt<=Date.now()+31*60000?s:null;}catch(_){return null;}
 }
 root.SafePermitOwnerAccess=Object.freeze({mode:'local-preview',getSession,
  async enterPreview(){if(companySession())throw error('COMPANY_SESSION_ACTIVE');const s={scope:'platform-owner',mode:'local-preview',expiresAt:Date.now()+30*60000};const value=JSON.stringify(s);sessionStorage.setItem(key,value);if(sessionStorage.getItem(key)!==value)throw error('SAVE_FAILED');return s;},
  async signOut(){sessionStorage.removeItem(key);}
 });
})(window);
