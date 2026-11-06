/* SafePermit sign-in adapter. Who is signed in is decided by the server (Auth:Mode=server, the default): the credentials are checked
 * by ASP.NET Identity and the server answers with the workspace to open. The page only opens the gateway after { ok: true }. The gateway
 * is a visual handoff, never evidence of authentication, authorization or permit/safety approval.
 *
 * Contract:
 *   signIn(email, password) → Promise<{ ok: true, role, route } | { ok: false, reason }>
 */
(function (root) {
  "use strict";
  if (root.SafePermitSignIn) return;
  root.SafePermitSignIn = Object.freeze({
    signIn: function (email, password) {
      return root.SafePermitAccounts ? root.SafePermitAccounts.signIn(email, password) : Promise.resolve({ ok: false, reason: "error" });
    }
  });
})(typeof window !== "undefined" ? window : globalThis);
