/* End-to-end check of server mode in a real browser: real Kestrel host, real SQL Server, real installer command.
   Uses a THROWAWAY database (SafePermit_E2E_xxxxxxxx, dropped at the end). Never touches SafePermit_Dev. All accounts are synthetic.
   Usage: node tools/e2e-server-mode.cjs   (needs Node 22+, Chrome or Edge, dotnet, local SQL Server with Windows auth) */
const path = require('path'), fs = require('fs'), os = require('os'), crypto = require('crypto');
const { spawn, spawnSync } = require('child_process');
const repo = path.resolve(__dirname, '..');
const { launch } = require(path.join(repo, 'tests/helpers/browser.cjs'));
const database = 'SafePermit_E2E_' + crypto.randomBytes(4).toString('hex');
const server = process.env.SAFEPERMIT_TEST_SERVER || 'localhost';
const connection = `Server=${server};Database=${database};Integrated Security=True;TrustServerCertificate=True`;
const port = 5291, origin = `http://127.0.0.1:${port}`;
const outDir = path.join(repo, 'docs/qa/server-mode'); fs.mkdirSync(outDir, { recursive: true });
const results = []; const check = (name, ok, detail) => { results.push({ name, ok: !!ok, detail }); console.log((ok ? 'PASS ' : 'FAIL ') + name + (ok ? '' : '  -> ' + detail)); };
const delay = ms => new Promise(r => setTimeout(r, ms));
let host;
function run(cmd, args, options = {}) { return spawnSync(cmd, args, { cwd: repo, encoding: 'utf8', shell: process.platform === 'win32', ...options }); }

(async () => {
  let b;
  try {
    let r = run('dotnet', ['build', 'src/SafePermit.Web', '-nologo', '-v', 'q']); if (r.status) throw Error('build failed\n' + r.stdout);
    r = run('dotnet', ['tool', 'run', 'dotnet-ef', 'database', 'update', '--project', 'src/SafePermit.Data', '--no-build'], { env: { ...process.env, SAFEPERMIT_CONNECTION: connection } });
    if (r.status) throw Error('migrate failed\n' + r.stdout + r.stderr);
    const env = { ...process.env, ConnectionStrings__SafePermit: connection, Auth__Mode: 'server', ASPNETCORE_ENVIRONMENT: 'Development', ASPNETCORE_URLS: origin, Auth__LoginRateLimitPerMinute: '1000', SAFEPERMIT_FIRST_ADMIN_PASSWORD: 'E2e-Admin-Pass-1' };
    r = run('dotnet', ['run', '--no-build', '--no-launch-profile', '--project', 'src/SafePermit.Web', '--', '--create-first-admin'], { env, input: 'admin@e2e.test\nE2E Admin\n' });
    check('installer creates the first admin', r.status === 0 && /first administrator was created/.test(r.stdout), r.stdout + r.stderr);
    host = spawn('dotnet', ['run', '--no-build', '--no-launch-profile', '--project', 'src/SafePermit.Web'], { cwd: repo, env, shell: process.platform === 'win32', stdio: 'ignore' });
    for (let i = 0; i < 60; i++) { try { if ((await fetch(origin + '/healthz')).ok) break; } catch (_) {} await delay(500); }

    b = await launch(repo);
    await b.command('Emulation.setDeviceMetricsOverride', { width: 1280, height: 900, deviceScaleFactor: 1, mobile: false });
    const go = async url => { await b.command('Page.navigate', { url: origin + url }); await delay(1500); };
    const where = () => b.eval(() => location.pathname + location.search);
    const shot = async name => { const s = await b.command('Page.captureScreenshot', { format: 'png' }); fs.writeFileSync(path.join(outDir, name + '.png'), Buffer.from(s.data, 'base64')); };
    async function until(fn, label) { for (let i = 0; i < 60; i++) { if (await b.eval(fn)) return true; await delay(250); } throw Error('timeout: ' + label); }
    async function signInThroughPage(email, password) {
      await go('/auth/login/');
      await b.eval(({ email, password }) => { const e = document.getElementById('email'), p = document.getElementById('password'); e.value = email; p.value = password; e.dispatchEvent(new Event('input', { bubbles: true })); p.dispatchEvent(new Event('input', { bubbles: true })); document.getElementById('loginForm').requestSubmit(); }, { email, password });
    }

    // anonymous
    await go('/admin/dashboard/');
    let at = await where();
    check('anonymous visitor is redirected from /admin/ to sign-in', /^\/auth\/login\//.test(at) && /sign-in-required/.test(at), at);
    check('sign-in page hides every demo identity in server mode', await b.eval(() => !!document.querySelector('[data-demo-role]') && [...document.querySelectorAll('[data-demo-role]')].every(n => n.offsetParent === null)), 'demo buttons visible');
    check('sign-in page explains why', (await b.eval(() => document.getElementById('authMessage').textContent)).length > 5, '');
    await shot('login-server-mode');

    // wrong password then admin
    await signInThroughPage('admin@e2e.test', 'Wrong-Pass-1');
    await until(() => /incorrect/i.test(document.getElementById('authMessage').textContent), 'error message');
    check('wrong password shows the generic error and stays on sign-in', /^\/auth\/login\//.test(await where()), await where());
    await signInThroughPage('admin@e2e.test', 'E2e-Admin-Pass-1');
    await until(() => /\/admin\/dashboard\//.test(location.pathname), 'admin dashboard');
    check('admin signs in and reaches the Admin dashboard', true);
    check('admin cannot open the worker workspace (sent to own dashboard)', await (async () => { await go('/worker/dashboard/'); return /\/admin\/dashboard\//.test(await where()); })(), await where());
    check('server identity cookie shows the signed-in name', await b.eval(() => SafePermitAccounts.sessionAccount()?.name === 'E2E Admin' && SafePermitAccounts.sessionAccount()?.workspaceRole === 'admin'), '');

    // create a worker through the real API from the admin session
    const created = await b.eval(async () => {
      const t = (await (await fetch('/api/auth/csrf')).json()).token;
      const r = await fetch('/api/admin/users', { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': t }, body: JSON.stringify({ fullName: 'E2E Worker', email: 'worker@e2e.test', role: 'WORKER' }) });
      return { status: r.status, body: await r.json() };
    });
    check('admin creates a worker and receives a one-time temporary password', created.status === 201 && created.body.temporaryPassword?.length === 12, JSON.stringify(created));
    const temporary = created.body.temporaryPassword;

    // sign out through the real sidebar button
    await go('/admin/dashboard/');
    await b.eval(() => { const request = new CustomEvent('safepermit:signout', { cancelable: true, detail: { role: 'admin' } }); document.dispatchEvent(request); });
    await until(() => /\/auth\/login\//.test(location.pathname), 'sign-out redirect');
    const meStatus = await b.eval(async () => (await fetch('/api/auth/me')).status);
    check('sign-out ends the server session', /\/auth\/login\//.test(await where()) && meStatus === 401, (await where()) + ' me=' + meStatus);
    await go('/admin/dashboard/');
    check('after sign-out the admin workspace is closed again', /^\/auth\/login\//.test(await where()), await where());

    // worker: first login
    await signInThroughPage('worker@e2e.test', temporary);
    await until(() => /reset-password/.test(location.pathname), 'first-login page');
    check('first login is sent to the password page', /mode=first-login/.test(await where()), await where());
    await go('/worker/dashboard/');
    check('the worker workspace stays closed until the password is changed', /reset-password/.test(await where()), await where());
    await go('/auth/reset-password/?mode=first-login');
    await shot('first-login-server-mode');
    await b.eval(() => { const n = document.getElementById('newPassword'), c = document.getElementById('confirmPassword'); n.value = 'Worker-Chosen-77'; c.value = 'Worker-Chosen-77'; n.dispatchEvent(new Event('input', { bubbles: true })); c.dispatchEvent(new Event('input', { bubbles: true })); document.getElementById('resetForm').requestSubmit(); });
    await until(() => /\/worker\/dashboard\//.test(location.pathname), 'worker dashboard after password');
    check('worker sets a password and reaches the Worker dashboard', true);
    check('worker is kept out of the admin workspace', await (async () => { await go('/admin/users/'); return /\/worker\/dashboard\//.test(await where()); })(), await where());
    const adminApi = await b.eval(async () => (await fetch('/api/admin/users')).status);
    check('worker cannot call the employee API', adminApi === 403, String(adminApi));
    await shot('worker-dashboard-server-mode');
    check('no page errors', b.errors.length === 0, JSON.stringify(b.errors.slice(0, 3)));
  } catch (error) {
    check('script completed', false, error.stack || String(error));
  } finally {
    if (b) await b.close();
    if (host) { spawnSync('taskkill', ['/F', '/T', '/PID', String(host.pid)], { shell: true }); }
    await delay(800);
    if (database.startsWith('SafePermit_E2E_')) {
      const r = run('dotnet', ['tool', 'run', 'dotnet-ef', 'database', 'drop', '--force', '--project', 'src/SafePermit.Data', '--no-build'], { env: { ...process.env, SAFEPERMIT_CONNECTION: connection } });
      console.log('dropped ' + database + ': ' + (r.status === 0));
    }
    const failed = results.filter(x => !x.ok).length;
    console.log(`${results.length - failed}/${results.length} checks passed`);
    process.exit(failed ? 1 : 0);
  }
})();
