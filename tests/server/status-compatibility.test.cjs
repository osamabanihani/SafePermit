const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const { serverUi } = require('./ui-harness.cjs');

test('S3 status display remains safe across workspaces, reports, notifications and signed QR', { timeout: 900000 }, async t => {
  const ui = await serverUi({ port: 5333 });
  const { b, people, host, world } = ui;
  const out = path.join(host.repo, 'docs/qa/s3-status-compatibility');
  const errors = [], pendingResponses = new Set(), navigationCancellations = [];
  let off, navigationEpoch = 0;
  const drain = async () => { while (pendingResponses.size) await Promise.all([...pendingResponses]); };
  const goto = b.goto, command = b.command;
  b.goto = async (...args) => { await drain(); navigationEpoch++; return goto(...args); };
  b.command = async (method, ...args) => {
    if (['Page.reload','Page.navigateToHistoryEntry'].includes(method)) { await drain(); navigationEpoch++; }
    return command(method, ...args);
  };
  const offNavigation = b.on('Page.frameNavigated', e => { if (!e.params.frame.parentId) navigationEpoch++; });
  try {
    const { permit } = await ui.permit('PENDING_SUPERVISOR_REVIEW');
    await ui.permit('APPROVED');
    const reportSource = await world.sessions.admin.get('/api/admin/reports/permits');
    let status = 'FUTURE_REVIEW', permitError = false, reportError = false, taskError = false;
    // Only browser responses are changed. Future states are never written to this host's database or enabled as transitions.
    off = b.on('Fetch.requestPaused', event => {
      const epoch = navigationEpoch;
      const work = (async () => {
      const { requestId, request, responseStatusCode } = event.params;
      try {
        if (request.method !== 'GET' || responseStatusCode !== 200) { await b.command('Fetch.continueRequest', { requestId }); return; }
        const url = new URL(request.url);
        const body = await b.command('Fetch.getResponseBody', { requestId });
        let value = JSON.parse(body.base64Encoded ? Buffer.from(body.body, 'base64').toString() : body.body);
        let code = 200;
        if (/\/api\/permits(?:\/[^/]+)?$/.test(url.pathname)) {
          if (permitError) { code = 503; value = { code: 'TEST_UNAVAILABLE' }; }
          else { const patch = row => row.id === permit.id ? { ...row, status } : row; value = Array.isArray(value) ? value.map(patch) : patch(value); }
        } else if (/\/api\/tasks(?:\/[0-9a-f-]{36})?$/.test(url.pathname)) {
          const patch = row => ({ ...row, permits: row.permits.map(p => p.permitId === permit.id ? { ...p, status } : p) });
          value = Array.isArray(value) ? value.map(patch) : patch(value);
          if (taskError) { code = 503; value = { code: 'TEST_UNAVAILABLE' }; }
        } else if (url.pathname.endsWith('/api/admin/reports/permits')) {
          if (reportError) { code = 503; value = { code: 'TEST_UNAVAILABLE' }; }
          else {
            value = JSON.parse(JSON.stringify(reportSource));
            const statusCol = value.columns.findIndex(c => c.key === 'status');
            const numberCol = value.columns.findIndex(c => c.key === 'number');
            value.rows.forEach(row => { if (row[numberCol] === permit.permitNumber) row[statusCol] = status; });
            const filter = url.searchParams.get('status');
            if (filter) value.rows = value.rows.filter(row => row[statusCol] === filter);
            value.total = value.rows.length;
          }
        } else if (url.pathname.endsWith('/api/verify/permit')) value = { ...value, status, authorized: true }; // unknown state must still fail closed in the UI
        await b.command('Fetch.fulfillRequest', { requestId, responseCode: code, responseHeaders: [{ name: 'Content-Type', value: 'application/json' }, { name: 'Cache-Control', value: 'no-store' }], body: Buffer.from(JSON.stringify(value)).toString('base64') });
      } catch (error) {
        // A cancelled old document's response is not delivered test data.
        // Require evidence of navigation; every other protocol/app error fails.
        if (error.message === 'Invalid InterceptionId.' && epoch !== navigationEpoch) navigationCancellations.push({ fromEpoch: epoch, toEpoch: navigationEpoch, path: new URL(request.url).pathname });
        else errors.push(error.message);
        try { await b.command('Fetch.continueRequest', { requestId }); } catch (_) { /* original error is retained above */ }
      }
      })().finally(() => pendingResponses.delete(work));
      pendingResponses.add(work);
    });
    await b.command('Fetch.enable', { patterns: [
      { urlPattern: '*api/permits*', requestStage: 'Response' },
      { urlPattern: '*api/tasks*', requestStage: 'Response' },
      { urlPattern: '*api/admin/reports/permits*', requestStage: 'Response' },
      { urlPattern: '*api/verify/permit*', requestStage: 'Response' },
    ] });
    async function shot(name) { fs.mkdirSync(out, { recursive: true }); const image = await b.command('Page.captureScreenshot', { format: 'png' }); fs.writeFileSync(path.join(out, name + '.png'), Buffer.from(image.data, 'base64')); }
    async function noOverflow() { assert.equal(await b.eval(() => document.documentElement.scrollWidth <= innerWidth + 1), true); }

    await t.test('Worker Work Assignments renders all proposed and unknown states without offering another permit', async () => {
      await b.signIn(people.worker);
      for (const value of ['ISSUED', 'PRESTART_VERIFIED', 'READY_TO_START', 'COMPLETED', 'FUTURE_REVIEW', null, '__proto__']) {
        status = value;
        await b.goto('/worker/tasks/');
        await b.until(() => document.querySelectorAll('.sp-worker-task').length === 2, 'both real assignments render');
        const card = await b.eval(number => {
          const card = [...document.querySelectorAll('.sp-worker-task')].find(n => n.textContent.includes(number));
          return { text: card.textContent, status: card.querySelector('.sp-worker-task__status').textContent, prepares: card.querySelectorAll('a[href*="create-permit"]').length, opens: card.querySelectorAll('a[href*="permit-details"]').length, hiddenEditor: document.getElementById('taskEditor').hidden };
        }, permit.permitNumber);
        const label = await b.eval(value => SafePermitStatusDisplay.label(value), value);
        assert.equal(card.status, label); assert.equal(card.prepares, 0); assert.equal(card.opens, 1); assert.equal(card.hiddenEditor, true);
      }
      status = 'FUTURE_REVIEW';
      await ui.phone(); await ui.language('ar'); await ui.theme('dark');
      await b.goto('/worker/tasks/'); await b.until(() => document.querySelectorAll('.sp-worker-task').length === 2, 'assignments in Arabic');
      assert.match(await b.eval(() => document.getElementById('taskList').textContent), /حالة تصريح غير معروفة/);
      await b.eval(number => [...document.querySelectorAll('.sp-worker-task')].find(n => n.textContent.includes(number)).scrollIntoView({block:'start'}), permit.permitNumber);
      await noOverflow(); await shot('worker-assignments-ar-phone');
      await ui.desktop(); await ui.language('en');
    });

    await t.test('Worker filtering, sorting, empty search, refresh and details keep unknown states neutral', async () => {
      status = 'FUTURE_REVIEW';
      await b.signIn(people.worker);
      await b.goto('/worker/permits/?status=other');
      await b.until(() => document.querySelector('button[data-status-filter=other]')?.hidden === false, 'other filter');
      assert.equal(await b.eval(() => [...document.querySelectorAll('#permitTableBody .permit-item')].filter(n => !n.classList.contains('is-hidden')).length), 1);
      assert.equal(await b.eval(() => [...document.querySelectorAll('#permitTableBody .permit-item')].filter(n => n.dataset.status === 'pending').length), 0);
      await b.eval(() => { const input = document.getElementById('permitSearch'); input.value = 'does-not-exist'; input.dispatchEvent(new Event('input')); });
      assert.equal(await b.eval(() => document.getElementById('permitsEmpty').hidden), false);
      await b.eval(() => { document.getElementById('permitSearch').value = ''; document.getElementById('permitSearch').dispatchEvent(new Event('input')); const sort = document.getElementById('sortFilter'); sort.value = 'oldest'; sort.dispatchEvent(new Event('change')); });
      await b.eval(() => { window.__s3BeforeRefresh = true; });
      await b.command('Page.reload');
      await b.until(() => !window.__s3BeforeRefresh && document.getElementById('permitTableBody')?.textContent.includes('FUTURE_REVIEW'), 'real browser refresh retains filter');
      assert.match(await b.eval(() => document.getElementById('permitTableBody').textContent), /Unknown permit status \(FUTURE_REVIEW\)/);
      await b.goto('/worker/permit-details/?id=' + permit.permitNumber);
      assert.match(await b.eval(() => document.getElementById('permitStatus').textContent), /FUTURE_REVIEW/);
      assert.equal(await b.eval(() => document.getElementById('correctionAction').hidden), true);
      assert.match(await b.eval(() => document.getElementById('workerNextStep').textContent), /Read-only/);
      const history = await b.command('Page.getNavigationHistory');
      await b.command('Page.navigateToHistoryEntry', { entryId: history.entries[history.currentIndex - 1].id });
      await b.until(() => location.pathname.endsWith('/worker/permits/') && document.getElementById('permitTableBody')?.textContent.includes('FUTURE_REVIEW'), 'browser Back retains unknown record');
      assert.equal(await b.eval(() => document.querySelector('[data-status-filter=other]').classList.contains('is-active')), true);
      await b.goto('/worker/approval-tracking/?id=' + permit.permitNumber);
      assert.match(await b.eval(() => document.getElementById('currentStatus').textContent), /FUTURE_REVIEW/);
    });

    await t.test('all role dashboards and review screens show the status with no decision action', async () => {
      status = 'FUTURE_REVIEW';
      for (const role of ['worker', 'supervisor', 'safety', 'admin']) {
        await b.signIn(people[role]);
        await b.goto('/' + role + '/dashboard/');
        await b.until(() => !!document.getElementById('dash-other-title'), role + ' other status panel');
        assert.match(await b.eval(() => document.getElementById('dash-other-title').parentElement.parentElement.textContent), /FUTURE_REVIEW/);
        if (role === 'supervisor') {
          await b.goto('/supervisor/assignments/');
          await b.until(() => !!document.querySelector('[data-group=other]'), 'neutral supervisor assignment group');
          assert.match(await b.eval(() => document.querySelector('[data-group=other]').textContent), /FUTURE_REVIEW/);
        }
        if (role !== 'worker') {
          await b.goto('/' + role + '/review-permit/?id=' + permit.permitNumber);
          assert.equal(await b.eval(() => document.getElementById('submitDecisionButton').disabled), true);
        }
        await b.goto('/' + role + '/notifications/');
        await b.until(() => document.body.textContent.includes('FUTURE_REVIEW'), role + ' status notification');
      }
      await b.goto('/admin/active-permits/');
      await b.until(number => document.getElementById('activePermitList')?.textContent.includes(number), 'admin unknown record', permit.permitNumber);
      assert.equal(await b.eval(number => [...document.querySelectorAll('[data-action][data-id]')].filter(n => n.dataset.id === number).length, permit.permitNumber), 0);
    });

    await t.test('report labels and unsupported filters persist in English and Arabic, including errors and empty results', async () => {
      status = 'FUTURE_REVIEW';
      await b.signIn(people.admin);
      await b.goto('/admin/reports/?report=permits&status=FUTURE_REVIEW');
      await b.until(() => !!document.querySelector('#reportBody tbody tr'), 'unknown status report');
      assert.equal(await b.eval(() => document.getElementById('rf-status').value), 'FUTURE_REVIEW');
      assert.match(await b.eval(() => document.getElementById('reportBody').textContent), /Unknown permit status \(FUTURE_REVIEW\)/);
      await shot('report-unknown-en-desktop');
      await ui.language('ar');
      await b.until(() => document.getElementById('reportBody').textContent.includes('حالة تصريح غير معروفة'), 'Arabic report label');
      await noOverflow(); await shot('report-unknown-ar-desktop');
      await b.goto('/admin/reports/?report=permits&status=FUTURE_REVIEW');
      // Navigation completion is not completion of the report's asynchronous API render.
      await b.until(() => !!document.querySelector('#reportBody tbody tr'), 'report reload completed');
      assert.equal(await b.eval(() => document.getElementById('rf-status').value), 'FUTURE_REVIEW');
      reportError = true;
      await b.eval(() => document.querySelector('.sp-report__filters').requestSubmit());
      await b.until(() => document.getElementById('reportFeedback').dataset.state === 'error', 'report API failure');
      reportError = false;
      await b.eval(() => document.querySelector('#reportFeedback button').click());
      await b.until(() => !!document.querySelector('#reportBody tbody tr'), 'report retry');
      await b.eval(() => { document.getElementById('rf-status').value = 'CLOSED'; document.querySelector('.sp-report__filters').requestSubmit(); });
      await b.until(() => document.getElementById('reportFeedback').dataset.state === 'empty', 'empty report');
      await ui.language('en');
    });

    await t.test('a signed QR displays the authoritative code and cannot authorize an unknown or proposed status', async () => {
      // This test must not inherit Arabic if a preceding subtest fails before its cleanup.
      await ui.language('en');
      const mac = crypto.createHmac('sha256', 'harness-qr-signing-key-0123456789abcdef').update('permit-qr:v1:' + permit.id).digest().subarray(0, 16).toString('base64url');
      for (const value of ['FUTURE_REVIEW', 'READY_TO_START', 'COMPLETED']) {
        status = value;
        await b.goto('/permit-verify/?t=' + encodeURIComponent(permit.id + '.' + mac));
        await b.until(() => document.getElementById('demo-details').textContent.includes('NOT AUTHORIZED'), 'QR fails closed');
        assert.equal(await b.eval(() => document.getElementById('demo-details').textContent.includes('AUTHORIZED — the permit is Active')), false);
      }
      await ui.language('ar'); await noOverflow(); await shot('qr-ar-desktop'); await ui.language('en');
    });

    await t.test('a permit API failure is visible and never becomes a new-permit action on Work Assignments', async () => {
      status = 'FUTURE_REVIEW';
      await b.signIn(people.worker);
      permitError = true;
      await b.goto('/worker/tasks/');
      await b.until(() => !!document.getElementById('permitReadError'), 'permit load error');
      assert.equal(await b.eval(() => document.querySelectorAll('#taskList a[href*="create-permit"]').length), 0);
      permitError = false;
      await b.eval(() => document.querySelector('#permitReadError button').click());
      await b.until(() => document.querySelectorAll('.sp-worker-task').length === 2 && !document.getElementById('permitReadError'), 'successful retry restores assignments');
      await noOverflow(); await ui.expectNoCspViolation();
    });
    await t.test('a task API failure is recoverable and is never described as an empty assignment list', async () => {
      await b.signIn(people.worker);taskError=true;
      await b.goto('/worker/tasks/');
      await b.until(() => document.getElementById('taskFeedback').dataset.state === 'error', 'task load error');
      assert.equal(await b.eval(() => document.querySelectorAll('#taskList a').length), 0);
      taskError=false;
      await b.eval(() => document.querySelector('#taskFeedback button').click());
      await b.until(() => document.querySelectorAll('.sp-worker-task').length === 2, 'task retry');
    });
  } finally {
    off?.(); await drain();
    try { await b.command('Fetch.disable'); } catch (error) { errors.push(error.message); }
    offNavigation(); await ui.stop();
  }
  console.log('S3 navigation-cancelled responses (not delivered fixtures): '+JSON.stringify(navigationCancellations));
  assert.deepEqual(errors, []);
  assert.deepEqual(b.errors, []);
});
