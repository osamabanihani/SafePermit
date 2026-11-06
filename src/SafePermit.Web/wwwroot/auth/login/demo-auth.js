/* SafePermit sign-in adapter — FRONTEND DEMONSTRATION ONLY.
 *
 * Created accounts check a browser-local salted verifier and their per-account setup requirement.
 * Sample addresses still infer a role word. This is not server-authenticated identity.
 * This adapter decides the demo sign-in route so a real backend
 * (e.g. ASP.NET Identity) can replace it without touching the page, the animation or the dashboards.
 *
 * Contract (keep it when replacing):
 *   signIn(email, password) → Promise<{ ok: true, role, route } | { ok: false, reason }>
 *   quickRole(role)         → { ok: true, role, route } | { ok: false, reason }   (demo buttons only)
 *   isDemo                  → true while this demo adapter is in use
 * The page only opens the gateway after { ok: true }. The gateway is a visual handoff, never evidence
 * of authentication, authorization or permit/safety approval.
 */
(function (root) {
  "use strict";
  if (root.SafePermitDemoAuth) return;

  // Server mode (cookie set by the ASP.NET host): no demo identities. The server checks the credentials.
  if (root.document && /(?:^|;\s*)safepermit_mode=server/.test(root.document.cookie || "")) {
    root.SafePermitDemoAuth = Object.freeze({ isDemo: false,
      signIn: function (email, password) { return root.SafePermitAccounts ? root.SafePermitAccounts.signIn(email, password) : Promise.resolve({ ok: false, reason: "error" }); },
      quickRole: function () { return { ok: false, reason: "disabled" }; }, inferRole: function () { return ""; }, routes: {} });
    return;
  }

  // Unchanged from the previous login: dashboards per role (relative to auth/login/).
  const ROUTES = Object.freeze({
    worker: "../../worker/dashboard/",
    supervisor: "../../supervisor/dashboard/",
    safety: "../../safety/dashboard/",
    admin: "../../admin/dashboard/"
  });
  const ROLE_KEY = "safePermitCurrentRole";

  // Unchanged inference order from v13.6: the first role word found in the email wins.
  function inferRole(email) {
    const value = String(email || "").trim().toLowerCase();
    if (value.includes("worker")) return "worker";
    if (value.includes("supervisor")) return "supervisor";
    if (value.includes("safety")) return "safety";
    if (value.includes("admin")) return "admin";
    return "";
  }

  function remember(role, sample) {
    try { root.localStorage.setItem(ROLE_KEY, role); } catch (_) {}
    try {
      if (sample) root.sessionStorage.setItem("safePermitDemoSession:v1", role);
      else root.sessionStorage.removeItem("safePermitDemoSession:v1");
    } catch (_) {}
  }

  function quickRole(role) {
    if (!Object.prototype.hasOwnProperty.call(ROUTES, role)) return { ok: false, reason: "unknown-role" };
    // Quick role buttons select a separate sample identity, never a created account.
    if (root.SafePermitAccounts) root.SafePermitAccounts.clearSession();
    remember(role, true);
    return { ok: true, role: role, route: ROUTES[role] };
  }

  // Resolves immediately: there is no server round-trip to wait for, so no artificial delay is added.
  function signIn(email, password) {
    if (root.SafePermitAccounts) {
      return root.SafePermitAccounts.signIn(email, password).then(function (account) {
        if (account) { if (account.ok) remember(account.role); return account; }
        root.SafePermitAccounts.clearSession();
        return sampleSignIn(email);
      });
    }
    return sampleSignIn(email);
  }
  function sampleSignIn(email) {
    const role = inferRole(email);
    if (!role) return Promise.resolve({ ok: false, reason: "no-demo-role" });
    remember(role, true);
    return Promise.resolve({ ok: true, role: role, route: ROUTES[role] });
  }

  root.SafePermitDemoAuth = Object.freeze({ isDemo: true, signIn: signIn, quickRole: quickRole, inferRole: inferRole, routes: ROUTES });
})(typeof window !== "undefined" ? window : globalThis);
