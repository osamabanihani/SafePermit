/* SIMOPS advisory notices (Plan 62, M2) for the Safety notifications page.
 * Derived on demand from the backend's scoped, read-only advisory evaluation: the notice list is the current advisory pairs, nothing is stored on the server and nothing is created, resolved or decided.
 * A notice is identified by the pair's fingerprint, so an unchanged pair is never announced twice and a pair whose permit changed is announced again. "Seen" marks are only this browser's reading convenience.
 * A pair that is no longer listed simply disappears; the page never says that means the work is safe. The Arabic wording is NOT independently reviewed. */
(function () {
  'use strict';
  const root = window, doc = document;
  const serverMode = /(?:^|;\s*)safepermit_mode=server/.test(doc.cookie || '');
  const host = doc.getElementById('simops-notices');
  if (!serverMode || !host || !root.SafePermitServerApi) return;

  const SEEN_KEY = 'safepermit:simops-notices-seen';
  const CHECK_EVERY_MS = 60 * 1000;
  const TEXT = {
    en: {
      title: 'SIMOPS advisory notices',
      help: 'Live permits in the same work area with overlapping planned schedules. Advisory only: a Safety Officer decides in the SIMOPS review; this page blocks nothing and approves nothing.',
      none: 'No potential overlap found in the evaluated data. This is not a safety clearance.',
      incomplete: 'Some permit data is incomplete, so the check may be unreliable.',
      limited: 'Coverage is limited: other overlaps may exist that are not listed here.',
      count: n => n === 1 ? '1 potential overlap needs human coordination' : n + ' potential overlaps need human coordination',
      isNew: 'New', seen: 'Already seen', markSeen: 'Mark as seen', markAll: 'Mark all as seen',
      why: 'Why: both permits are live in the same work area and their planned schedules overlap.',
      overlap: 'Overlap', review: 'Review the current advisory', retry: 'Retry', loading: 'Checking live permits…',
      evaluated: 'Evaluated', errDown: 'The advisory could not be read. No notice is shown. Try again.', errNetwork: 'The server could not be reached. No notice is shown.',
      errSession: 'Your session ended. Sign in again.'
    },
    ar: {
      title: 'إشعارات SIMOPS الاستشارية',
      help: 'تصاريح حيّة في منطقة العمل نفسها تتداخل جداولها المخطط لها. استشاري فقط: يقرر مسؤول السلامة في مراجعة SIMOPS؛ هذه الصفحة لا تمنع ولا تعتمد شيئًا.',
      none: 'لم يُعثر على تداخل محتمل ضمن البيانات المقيَّمة. هذه ليست إجازة سلامة.',
      incomplete: 'بعض بيانات التصاريح غير مكتملة، فقد يكون الفحص غير موثوق.',
      limited: 'التغطية محدودة: قد توجد تداخلات أخرى غير مدرجة هنا.',
      count: n => n === 1 ? 'تداخل محتمل واحد يحتاج إلى تنسيق بشري' : n + ' تداخلات محتملة تحتاج إلى تنسيق بشري',
      isNew: 'جديد', seen: 'تمت رؤيته', markSeen: 'وضع علامة مقروء', markAll: 'وضع علامة مقروء على الكل',
      why: 'السبب: كلا التصريحين حيّ في منطقة العمل نفسها، وتتداخل جداولهما المخطط لها.',
      overlap: 'التداخل', review: 'راجع التقييم الاستشاري الحالي', retry: 'إعادة المحاولة', loading: 'جارٍ فحص التصاريح الحية…',
      evaluated: 'وقت التقييم', errDown: 'تعذّرت قراءة التقييم. لا يُعرض أي إشعار. حاول مرة أخرى.', errNetwork: 'تعذّر الوصول إلى الخادم. لا يُعرض أي إشعار.',
      errSession: 'انتهت جلستك. سجّل الدخول من جديد.'
    }
  };
  const lang = () => (root.SafePermitI18n && root.SafePermitI18n.getLanguage && root.SafePermitI18n.getLanguage()) === 'ar' || doc.documentElement.lang === 'ar' ? 'ar' : 'en';
  const T = () => TEXT[lang()];
  const storage = (() => { try { return root.localStorage; } catch (_) { return null; } })();
  function readSeen() { try { return new Set(JSON.parse(storage.getItem(SEEN_KEY) || '[]')); } catch (_) { return new Set(); } }
  function writeSeen(set) { try { storage.setItem(SEEN_KEY, JSON.stringify([...set].slice(-300))); } catch (_) { /* reading marks are a convenience only */ } }

  let state = { phase: 'loading' };      // loading | ok | error | hidden
  let seq = 0, checking = false;
  const el = (tag, cls, text) => { const n = doc.createElement(tag); if (cls) n.className = cls; if (text != null) n.textContent = text; return n; };
  function fmt(iso) {
    try { return new Intl.DateTimeFormat(lang() === 'ar' ? 'ar' : 'en-GB', { dateStyle: 'medium', timeStyle: 'short' }).format(new Date(/[zZ]|[+-]\d\d:?\d\d$/.test(iso) ? iso : iso + 'Z')); }
    catch (_) { return iso; }
  }

  function item(pair, seenSet) {
    const t = T(), isNew = !seenSet.has(pair.pairFingerprint);
    const li = el('li', 'sp-notice' + (isNew ? ' is-new' : ''));
    li.dataset.pair = pair.pairFingerprint;
    const head = el('p', 'sp-notice__head');
    head.append(el('strong', '', pair.permitA.permitNumber + ' ↔ ' + pair.permitB.permitNumber), el('span', 'sp-notice__badge' + (isNew ? ' is-new' : ''), isNew ? t.isNew : t.seen));
    li.append(head);
    li.append(el('p', 'sp-notice__meta', pair.permitA.site + ' · ' + pair.permitA.workArea + ' — ' + t.overlap + ': ' + fmt(pair.overlap.start) + ' → ' + fmt(pair.overlap.end)));
    li.append(el('p', 'sp-notice__meta', t.why));
    const actions = el('p', 'sp-notice__actions');
    const link = el('a', 'sp-notice__link', t.review); link.href = '../risk-command-center/#conflicts';
    actions.append(link);
    if (isNew) {
      const b = el('button', 'sp-notice__button', t.markSeen); b.type = 'button';
      b.addEventListener('click', () => { const s = readSeen(); s.add(pair.pairFingerprint); writeSeen(s); render(); });
      actions.append(b);
    }
    li.append(actions);
    return li;
  }

  function render() {
    const t = T();
    host.replaceChildren();
    host.hidden = state.phase === 'hidden';
    host.setAttribute('aria-busy', state.phase === 'loading' ? 'true' : 'false');
    if (state.phase === 'hidden') return;
    host.append(el('h2', 'sp-notice__title', t.title), el('p', 'sp-notice__help', t.help));
    const status = el('div', 'sp-notice__status'); status.setAttribute('aria-live', 'polite');
    if (state.phase === 'loading') status.append(el('p', 'sp-notice__meta', t.loading));
    else if (state.phase === 'error') {
      const p = el('p', 'sp-notice__error', state.error.status === 401 ? t.errSession : state.error.status == null ? t.errNetwork : t.errDown); p.setAttribute('role', 'alert');
      const b = el('button', 'sp-notice__button', t.retry); b.type = 'button'; b.id = 'simops-notices-retry'; b.addEventListener('click', load);
      status.append(p, b);
    } else {
      const r = state.result, seenSet = readSeen(), pairs = r.pairs;
      if (pairs.length) {
        const fresh = pairs.filter(p => !seenSet.has(p.pairFingerprint)).length;
        status.append(el('p', 'sp-notice__count', t.count(pairs.length) + (fresh ? ' · ' + fresh + ' ' + t.isNew : '')));
        const ul = el('ul', 'sp-notice__list'); pairs.forEach(p => ul.append(item(p, seenSet))); status.append(ul);
        if (fresh > 1) {
          const all = el('button', 'sp-notice__button', t.markAll); all.type = 'button'; all.id = 'simops-notices-all';
          all.addEventListener('click', () => { const s = readSeen(); pairs.forEach(p => s.add(p.pairFingerprint)); writeSeen(s); render(); });
          status.append(all);
        }
      } else status.append(el('p', 'sp-notice__meta', t.none));
      if (r.state === 'INCOMPLETE_DATA' || r.coverage.incompletePermits.length) status.append(el('p', 'sp-notice__warn', t.incomplete));
      if (r.coverage.limited) status.append(el('p', 'sp-notice__warn', t.limited));
      status.append(el('p', 'sp-notice__meta', t.evaluated + ': ' + fmt(r.evaluatedAt)));
    }
    host.append(status);
  }

  async function load() {
    const mine = ++seq;
    if (state.phase !== 'ok') { state = { phase: 'loading' }; render(); }
    try {
      const result = await root.SafePermitServerApi.call('GET', 'safety/simops/advisory');
      if (mine !== seq) return;                       // an older answer never replaces a newer one
      state = { phase: 'ok', result };
    } catch (error) {
      if (mine !== seq) return;
      state = error && error.status === 403 ? { phase: 'hidden' } : { phase: 'error', error };   // a role without access sees nothing at all
    }
    render();
  }

  // Cheap check: the list is refreshed only when the data behind it changed.
  async function check() {
    if (doc.hidden || checking || state.phase !== 'ok') return;
    const held = state.result.inputFingerprint; checking = true;
    try {
      const f = await root.SafePermitServerApi.call('GET', 'safety/simops/advisory/freshness?fingerprint=' + encodeURIComponent(held));
      if (state.phase === 'ok' && state.result.inputFingerprint === held && f.outdated) await load();
    } catch (_) { /* the list keeps what it has and says when it was evaluated */ }
    finally { checking = false; }
  }

  doc.addEventListener('safepermit:languagechange', render);
  doc.addEventListener('visibilitychange', () => { if (!doc.hidden) check(); });
  const timer = root.setInterval(check, CHECK_EVERY_MS);
  root.addEventListener('pagehide', () => root.clearInterval(timer));
  render(); load();
  root.SafePermitSimopsNotices = Object.freeze({ refresh: load, checkNow: check, state: () => state.phase });
})();
