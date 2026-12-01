/* Plan 62, M2 (Safety Risk Command Center + Safety notifications): advisory re-evaluation and in-application notices against the real server and a real browser.
   A shown result whose data changed stays visible only marked outdated and is replaced by one coalesced re-evaluation; a failure never leaves an old result looking current; an older response never
   replaces a newer one; notices are identified by the pair, are not repeated when nothing changed, create no record, never say "safe", and work in Arabic RTL, dark theme and on a phone.
   Evidence screenshots go to the git-ignored docs/qa/simops-m2 folder.
   Run: Configuration=Release node --test tests/server/ui-simops-advisory-m2.test.cjs */
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { serverUi } = require('./ui-harness.cjs');
const SHOTS = path.resolve(__dirname, '../../docs/qa/simops-m2');
test('SIMOPS advisory re-evaluation and notices against the real server', { timeout: 900000 }, async t => {
  const ui = await serverUi({ port: 5403 });
  const { b, people, sessions, world } = ui;
  const until = (fn, label, arg) => b.until(fn, label, arg);
  fs.mkdirSync(SHOTS, { recursive: true });
  const shot = async name => { const r = await b.command('Page.captureScreenshot', { format: 'png' }); fs.writeFileSync(path.join(SHOTS, name + '.png'), Buffer.from(r.data, 'base64')); };
  const panel = () => b.eval(() => {
    const h = document.getElementById('simops-advisory');
    return { text: h.innerText, busy: h.getAttribute('aria-busy'), pairs: h.querySelectorAll('.sp-advisory__pair').length, stale: (h.querySelector('.sp-advisory__stale') || {}).textContent || '', error: (h.querySelector('.sp-advisory__error') || {}).textContent || '',
      state: (h.querySelector('.sp-advisory__state') || {}).textContent || '', disabled: (document.getElementById('simops-advisory-run') || {}).disabled };
  });
  const conflicts = async () => (await sessions.safety.get('/api/safety/records/conflicts')).length;
  const settled = () => until(() => document.getElementById('simops-advisory').getAttribute('aria-busy') === 'false' && !!document.querySelector('#simops-advisory .sp-advisory__state, #simops-advisory .sp-advisory__error'), 'evaluation settled');
  // Counts the advisory and freshness calls and can hold the next advisory response until released.
  const instrument = () => b.eval(() => {
    window.__real = window.__real || window.fetch; window.__calls = { advisory: 0, freshness: 0 }; window.__hold = false; window.__held = [];
    window.fetch = (url, opts) => {
      const u = String(url);
      if (/simops\/advisory\/freshness/.test(u)) { window.__calls.freshness += 1; return window.__real(url, opts); }
      if (/simops\/advisory/.test(u)) {
        window.__calls.advisory += 1;
        if (window.__mode === '503') return Promise.resolve(new Response(JSON.stringify({ code: 'SIMOPS_ADVISORY_UNAVAILABLE', message: 'x' }), { status: 503, headers: { 'Content-Type': 'application/json' } }));
        if (window.__mode === '403') return Promise.resolve(new Response(JSON.stringify({ code: 'FORBIDDEN', message: 'x' }), { status: 403, headers: { 'Content-Type': 'application/json' } }));
        if (window.__hold) return new Promise(resolve => window.__held.push(() => resolve(window.__real(url, opts))));
      }
      return window.__real(url, opts);
    };
    window.__release = () => { const h = window.__held.splice(0); h.forEach(f => f()); };
  });
  try {
    await ui.desktop();
    await b.command('Emulation.setEmulatedMedia', { features: [{ name: 'prefers-reduced-motion', value: 'reduce' }] });
    const a = (await ui.permit('APPROVED', { title: 'M2 A', area: world.areas[0] })).permit;
    const second = (await ui.permit('PENDING_SUPERVISOR_REVIEW', { title: 'M2 B', area: world.areas[0] })).permit;

    await b.signIn(people.safety);
    await b.goto('/safety/risk-command-center/#conflicts');
    await until(() => document.getElementById('simops-advisory').hidden === false && !!document.getElementById('simops-advisory-run'), 'panel visible');
    await instrument();

    await t.test('a changed-data signal keeps the old result only marked outdated, disables the button, and one re-evaluation replaces it', async () => {
      await b.eval(() => document.getElementById('simops-advisory-run').click());
      await settled();
      assert.equal((await panel()).pairs, 1);
      await b.eval(() => { window.__hold = true; window.__calls.advisory = 0; });
      await b.eval(() => window.dispatchEvent(new Event('safepermit:safety-updated')));
      await until(() => /Re-evaluating/.test(document.getElementById('simops-advisory').innerText), 'pending shown');
      const pending = await panel();
      assert.match(pending.stale, /data changed.*outdated/i);
      assert.equal(pending.pairs, 1, 'the old result is still visible, but only with the outdated marker');
      assert.equal(pending.busy, 'true'); assert.equal(pending.disabled, true);
      await shot('en-light-desktop-pending');
      await b.eval(() => { window.__hold = false; window.__release(); });
      await settled();
      await until(() => document.getElementById('simops-advisory').getAttribute('aria-busy') === 'false' && !document.querySelector('#simops-advisory .sp-advisory__stale'), 'marker gone after the new result');
      assert.equal((await b.eval(() => window.__calls.advisory)), 1);
    });

    await t.test('a burst of change signals causes exactly one re-evaluation', async () => {
      await b.eval(() => { window.__calls.advisory = 0; for (let i = 0; i < 6; i++) window.dispatchEvent(new Event('safepermit:safety-updated')); });
      await until(() => window.__calls.advisory >= 1, 'a re-evaluation started');
      await settled(); await ui.delay(1200);
      assert.equal((await b.eval(() => window.__calls.advisory)), 1);
    });

    await t.test('the cheap freshness check: unchanged data triggers nothing; changed data (a third live permit) triggers one re-evaluation and the result grows', async () => {
      await b.eval(() => { window.__calls.advisory = 0; window.__calls.freshness = 0; });
      await b.eval(() => window.SafePermitSimopsAdvisory.checkNow());
      await until(() => window.__calls.freshness === 1, 'freshness asked');
      await ui.delay(300);
      assert.equal((await b.eval(() => window.__calls.advisory)), 0, 'unchanged data: no evaluation');
      await until(() => /Data checked and unchanged/.test(document.getElementById('simops-advisory').innerText), 'verified line');
      const before = (await panel()).pairs;
      await ui.permit('PENDING_SUPERVISOR_REVIEW', { title: 'M2 C', area: world.areas[0] });
      await b.eval(() => window.SafePermitSimopsAdvisory.checkNow());
      await until(() => window.__calls.advisory === 1, 'one re-evaluation started');
      await settled();
      await until(() => document.querySelectorAll('#simops-advisory .sp-advisory__pair').length > 0 && !document.querySelector('#simops-advisory .sp-advisory__stale'), 'fresh result');
      assert.ok((await panel()).pairs > before, 'the new permit adds pairs');
      assert.equal((await b.eval(() => window.__calls.advisory)), 1);
    });

    await t.test('a failed automatic re-evaluation never leaves the old result on screen; retry recovers', async () => {
      await b.eval(() => { window.__mode = '503'; });
      await b.eval(() => window.dispatchEvent(new Event('safepermit:safety-updated')));
      await until(() => !!document.querySelector('#simops-advisory .sp-advisory__error'), 'error shown');
      const s = await panel();
      assert.match(s.error, /could not be completed/); assert.equal(s.pairs, 0); assert.equal(s.state, '');
      await b.eval(() => { window.__mode = ''; });
      await b.eval(() => document.getElementById('simops-advisory-run').click());
      await settled();
      assert.ok((await panel()).pairs > 0); assert.equal((await panel()).error, '');
    });

    await t.test('an older response that arrives after a newer evaluation is dropped, also for automatic runs', async () => {
      await b.eval(() => { window.__hold = true; window.__calls.advisory = 0; });
      await b.eval(() => window.dispatchEvent(new Event('safepermit:safety-updated')));
      await until(() => window.__calls.advisory === 1, 'the automatic run is in flight (held)');
      await b.eval(() => { window.__hold = false; window.SafePermitSimopsAdvisory.run(); });   // a newer manual run completes first
      await settled();
      const afterNew = await panel();
      await b.eval(() => window.__release());                                                     // the older response now arrives
      await ui.delay(600);
      const afterLate = await panel();
      assert.equal(afterLate.pairs, afterNew.pairs); assert.equal(afterLate.stale, ''); assert.equal(afterLate.error, '');
      assert.equal(afterLate.busy, 'false');
    });

    await t.test('notices on the Safety notifications page: explained, new then seen, not repeated for an unchanged pair, and nothing is written or called safe', async () => {
      const before = await conflicts();
      await b.eval(() => localStorage.removeItem('safepermit:simops-notices-seen'));
      await b.goto('/safety/notifications/');
      await until(() => { const h = document.getElementById('simops-notices'); return h && !h.hidden && h.getAttribute('aria-busy') === 'false' && h.querySelectorAll('.sp-notice').length > 0; }, 'notices shown');
      const read = () => b.eval(() => { const h = document.getElementById('simops-notices'); return { text: h.innerText, items: [...h.querySelectorAll('.sp-notice')].map(n => ({ id: n.dataset.pair, isNew: n.classList.contains('is-new') })), links: [...h.querySelectorAll('a')].map(x => x.getAttribute('href')), overflow: document.documentElement.scrollWidth > document.documentElement.clientWidth + 1 }; });
      const first = await read();
      assert.match(first.text, /potential overlaps? need human coordination/);
      assert.ok(first.text.includes(a.permitNumber) && first.text.includes(second.permitNumber), 'the permits are named');
      assert.match(first.text, /Why: both permits are live in the same work area/);
      assert.doesNotMatch(first.text, /\b(safe to work|approved to work|authorized to work|cleared)\b/i);
      assert.ok(first.items.every(i => i.isNew) && first.items.length >= 3, 'every pair is new the first time');
      assert.ok(first.links.every(h => h === '../risk-command-center/#conflicts'));
      assert.equal(new Set(first.items.map(i => i.id)).size, first.items.length, 'no pair is listed twice');
      await shot('en-light-desktop-notices');
      await b.eval(() => document.querySelector('#simops-notices .sp-notice__button').click());
      await until(n => document.querySelectorAll('#simops-notices .sp-notice.is-new').length === n - 1, 'one notice marked as seen', first.items.length);
      const markedId = (await read()).items.find(i => !i.isNew).id;
      await b.goto('/safety/notifications/');
      await until(() => document.querySelectorAll('#simops-notices .sp-notice').length > 0 && document.getElementById('simops-notices').getAttribute('aria-busy') === 'false', 'notices after reload');
      const again = await read();
      assert.deepEqual(again.items.map(i => i.id).sort(), first.items.map(i => i.id).sort(), 'the same pairs, not duplicated');
      assert.equal(again.items.find(i => i.id === markedId).isNew, false, 'the seen pair stays seen');
      assert.equal(again.items.filter(i => i.isNew).length, first.items.length - 1);
      // A new live permit creates new pairs that are announced as new; the pair already seen is not announced again.
      await ui.permit('PENDING_SUPERVISOR_REVIEW', { title: 'M2 D', area: world.areas[0] });
      await b.eval(() => window.SafePermitSimopsNotices.checkNow());
      await until(n => document.querySelectorAll('#simops-notices .sp-notice').length > n, 'more notices after a new permit', first.items.length);
      const grown = await read();
      assert.equal(grown.items.find(i => i.id === markedId).isNew, false);
      assert.ok(grown.items.filter(i => i.isNew).length > again.items.filter(i => i.isNew).length, 'the new pairs are new');
      assert.equal(await conflicts(), before, 'showing notices created no conflict record');
      assert.deepEqual(b.errors, []);
    });

    await t.test('notice errors: a role without access sees nothing, a failure shows no notice and retry recovers', async () => {
      await instrument();
      await b.eval(() => { window.__mode = '403'; return window.SafePermitSimopsNotices.refresh(); });
      await until(() => document.getElementById('simops-notices').hidden === true, 'hidden for a refused role');
      await b.eval(() => { window.__mode = '503'; return window.SafePermitSimopsNotices.refresh(); });
      await until(() => !!document.getElementById('simops-notices-retry'), 'error with retry');
      const err = await b.eval(() => ({ items: document.querySelectorAll('#simops-notices .sp-notice').length, text: document.getElementById('simops-notices').innerText }));
      assert.equal(err.items, 0); assert.match(err.text, /could not be read\. No notice is shown/);
      await b.eval(() => { window.__mode = ''; document.getElementById('simops-notices-retry').click(); });
      await until(() => document.querySelectorAll('#simops-notices .sp-notice').length > 0, 'recovered');
    });

    await t.test('Arabic RTL, dark theme and phone: translated notices, mirrored, no horizontal overflow', async () => {
      await ui.language('ar'); await ui.theme('dark');
      await until(() => /إشعارات/.test(document.getElementById('simops-notices').innerText), 'Arabic notices');
      const read = () => b.eval(() => ({ text: document.getElementById('simops-notices').innerText, dir: document.documentElement.dir, overflow: document.documentElement.scrollWidth > document.documentElement.clientWidth + 1 }));
      let s = await read();
      assert.equal(s.dir, 'rtl'); assert.match(s.text, /تداخل/); assert.equal(s.overflow, false);
      assert.doesNotMatch(s.text, /Mark as seen|Review the current advisory|Why:/, 'no English left in the notices');
      await b.eval(() => document.getElementById('simops-notices').scrollIntoView());
      await shot('ar-dark-desktop-notices');
      await ui.phone(); await ui.delay(300);
      s = await read(); assert.equal(s.overflow, false, 'no horizontal scroll at 390px in Arabic');
      await b.eval(() => document.getElementById('simops-notices').scrollIntoView());
      await shot('ar-dark-phone-notices');
      await b.goto('/safety/risk-command-center/#conflicts');
      await until(() => !!document.getElementById('simops-advisory-run'), 'panel in Arabic');
      await b.eval(() => document.getElementById('simops-advisory-run').click());
      await settled();
      const p = await b.eval(() => ({ text: document.getElementById('simops-advisory').innerText, overflow: document.documentElement.scrollWidth > document.documentElement.clientWidth + 1 }));
      assert.equal(p.overflow, false); assert.match(p.text, /تداخل/);
      await b.eval(() => document.getElementById('simops-advisory').scrollIntoView());
      await shot('ar-dark-phone-panel');
      await ui.language('en'); await ui.theme('light'); await ui.desktop();
    });

    await t.test('keyboard: the notice controls are reachable and show a focus ring', async () => {
      await b.goto('/safety/notifications/');
      await until(() => document.querySelectorAll('#simops-notices .sp-notice').length > 0, 'notices');
      await b.eval(() => document.querySelector('#simops-notices .sp-notice__link').focus());
      const ring = await b.eval(() => { const c = getComputedStyle(document.activeElement); return { outline: c.outlineStyle, shadow: c.boxShadow, tag: document.activeElement.tagName }; });
      assert.equal(ring.tag, 'A'); assert.ok(ring.outline !== 'none' || ring.shadow !== 'none', 'visible focus indicator');
      assert.deepEqual(b.errors, []);
    });

    await t.test('the other roles never receive advisory data: freshness and evaluation are refused for worker and supervisor', async () => {
      for (const who of ['worker', 'supervisor']) {
        assert.equal((await sessions[who].raw('GET', '/api/safety/simops/advisory')).status, 403);
        assert.equal((await sessions[who].raw('GET', '/api/safety/simops/advisory/freshness')).status, 403);
      }
    });
  } finally { await ui.stop(); }
});
