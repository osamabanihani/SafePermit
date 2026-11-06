/* A separate, explicitly labelled local preview. NOT company authentication. */
(function(root){
 'use strict';if(root.SafePermitOwnerAccess)return;

 // Server mode: the owner signs in with a real account holding the platform-owner role; the server decides, the page only asks.
 if(/(?:^|;\s*)safepermit_mode=server/.test(root.document.cookie||'')){
  const base=new URL('../api/',root.document.currentScript?root.document.currentScript.src:root.location.href).href;
  const failWith=(code,status)=>Object.assign(Error(code),{code,status});
  async function call(method,path,body){
   const csrf=(await(await root.fetch(base+'auth/csrf',{credentials:'same-origin'})).json()).token;
   const response=await root.fetch(base+path,{method,credentials:'same-origin',headers:Object.assign({Accept:'application/json'},body===undefined?{}:{'Content-Type':'application/json'},{'X-CSRF-TOKEN':csrf}),body:body===undefined?undefined:JSON.stringify(body)});
   let data=null;try{data=await response.json();}catch(_){/* no body */}
   if(!response.ok)throw Object.assign(failWith((data&&data.code)||'REQUEST_FAILED',response.status),{message:(data&&data.message)||'The request failed.'});
   return data;
  }
  async function getSession(){
   const response=await root.fetch(base+'owner/session',{credentials:'same-origin',headers:{Accept:'application/json'}});
   if(response.status===401||response.status===403)return null;
   if(!response.ok)throw failWith('SESSION_UNAVAILABLE',response.status);
   const s=await response.json();return s&&s.scope==='platform-owner'?{...s,mode:'server'}:null;
  }
  root.SafePermitOwnerAccess=Object.freeze({mode:'server',getSession,
   async signIn(email,password){
    try{await call('POST','auth/login',{email,password,rememberMe:false});}catch(e){throw e.status===401?failWith('INVALID_CREDENTIALS',401):e;}
    const session=await getSession();
    if(!session){try{await call('POST','auth/logout');}catch(_){/* already signed out */}throw failWith('NOT_OWNER',403);}
    return session;
   },
   async signOut(){try{await call('DELETE','owner/session');}catch(_){/* the cookie is gone either way */}},
   async updateProfile(payload){await call('PATCH','owner/profile',{displayName:payload.displayName});},
   async changePassword(payload){await call('POST','owner/password',{currentPassword:payload.currentPassword,newPassword:payload.newPassword});}
  });
  return;
 }
 const key='safePermitOwnerPreviewSession:v1';
 const error=code=>Object.assign(Error(code),{code});
 function companySession(){return !!sessionStorage.getItem('safePermitAccountSession:v1')||!!localStorage.getItem('safePermitCurrentRole');}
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
