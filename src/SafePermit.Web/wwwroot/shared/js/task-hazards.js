/* Planned hazards on a task: the editor the supervisor and the safety officer share, a read-only summary, and the safety officer's
   recommendation queue. The worker later receives these hazards locked and may only add to them. Browser-local, like the rest. */
(function (root) {
  'use strict';
  const pick = (en, ar) => document.documentElement.lang === 'ar' ? ar : en;
  const text = v => String(v == null ? '' : v).trim();
  const node = (tag, value, cls) => { const el = document.createElement(tag); if (value !== undefined) el.textContent = value; if (cls) el.className = cls; return el; };
  const api = () => root.SafePermitAssignments;
  const actor = () => { try { return root.SafePermitAccounts?.sessionAccount?.() || null; } catch (_) { return null; } };

  const LEVELS = {
    likelihood: [['1', 'Very unlikely', 'غير مرجح جدًا'], ['2', 'Unlikely', 'غير مرجح'], ['3', 'Possible', 'ممكن'], ['4', 'Likely', 'مرجح'], ['5', 'Almost certain', 'شبه مؤكد']],
    severity: [['1', 'Negligible', 'ضئيل'], ['2', 'Minor', 'طفيف'], ['3', 'Moderate', 'متوسط'], ['4', 'Serious', 'خطير'], ['5', 'Severe', 'شديد']]
  };

  function select(kind, current) {
    const el = node('select');
    el.append(Object.assign(node('option', pick('Select', 'اختر')), { value: '' }));
    LEVELS[kind].forEach(([value, en, ar]) => el.append(Object.assign(node('option', value + ' – ' + pick(en, ar)), { value })));
    el.value = current ? String(current) : '';
    return el;
  }
  function labelled(label, control) { const wrap = node('label', undefined, 'sp-th__field'); wrap.append(node('span', label), control); return wrap; }

  // Editable list of hazards. read() returns the raw rows; the shared rules (api().cleanHazards) check them.
  function editor(host, hazards) {
    host.replaceChildren();
    const rows = node('div', undefined, 'sp-th__rows');
    const add = node('button', pick('Add a hazard', 'إضافة خطر')); add.type = 'button'; add.className = 'sp-btn sp-btn--secondary';
    host.append(rows, add);
    function renumber() { [...rows.children].forEach((row, i) => { row.querySelector('legend').textContent = pick('Hazard ', 'الخطر ') + (i + 1); row.querySelector('.sp-th__remove').hidden = rows.children.length < 2; }); }
    function addRow(h) {
      const row = node('fieldset', undefined, 'sp-th__row'); row.append(node('legend'));
      const name = node('input'); name.type = 'text'; name.maxLength = 200; name.value = h?.hazard || ''; name.dataset.k = 'hazard';
      const controls = node('textarea'); controls.rows = 2; controls.maxLength = 500; controls.value = h?.controls || ''; controls.dataset.k = 'controls';
      const grid = node('div', undefined, 'sp-th__grid');
      const il = select('likelihood', h?.initialLikelihood), is = select('severity', h?.initialSeverity), rl = select('likelihood', h?.residualLikelihood), rs = select('severity', h?.residualSeverity);
      [[il, 'initialLikelihood'], [is, 'initialSeverity'], [rl, 'residualLikelihood'], [rs, 'residualSeverity']].forEach(([el, k]) => { el.dataset.k = k; });
      const before = node('span', undefined, 'sp-th__score'), after = node('span', undefined, 'sp-th__score');
      const paint = () => {
        const b = Number(il.value) * Number(is.value), a = Number(rl.value) * Number(rs.value);
        before.textContent = pick('Before controls: ', 'قبل الإجراءات: ') + (b || '—'); after.textContent = pick('With controls: ', 'مع الإجراءات: ') + (a || '—');
        after.classList.toggle('is-bad', !!a && (a >= 10 || (!!b && a >= b)));
      };
      [il, is, rl, rs].forEach(el => el.addEventListener('change', paint)); paint();
      grid.append(labelled(pick('Likelihood before controls', 'الاحتمالية قبل الإجراءات'), il), labelled(pick('Severity before controls', 'الشدة قبل الإجراءات'), is), before,
        labelled(pick('Likelihood with controls', 'الاحتمالية مع الإجراءات'), rl), labelled(pick('Severity with controls', 'الشدة مع الإجراءات'), rs), after);
      const remove = node('button', pick('Remove', 'إزالة')); remove.type = 'button'; remove.className = 'sp-btn sp-btn--secondary sp-th__remove';
      remove.addEventListener('click', () => { row.remove(); renumber(); });
      row.append(labelled(pick('Hazard and possible harm', 'الخطر والضرر المحتمل'), name), labelled(pick('Specific controls: action, who, how it is checked', 'إجراءات التحكم المحددة: الإجراء والمسؤول وطريقة التحقق'), controls), grid, remove);
      rows.append(row); renumber();
    }
    add.addEventListener('click', () => addRow());
    (hazards && hazards.length ? hazards : [null]).forEach(addRow);
    return {
      read: () => [...rows.children].map(row => Object.fromEntries([...row.querySelectorAll('[data-k]')].map(el => [el.dataset.k, el.value]))),
      clean: () => api().cleanHazards([...rows.children].map(row => Object.fromEntries([...row.querySelectorAll('[data-k]')].map(el => [el.dataset.k, el.value]))))
    };
  }

  function summaryNode(hazards) {
    const list = node('ul', undefined, 'sp-th__summary');
    (hazards || []).forEach(h => {
      const item = node('li'); item.append(node('strong', h.hazard), node('span', pick('Controls: ', 'الإجراءات: ') + h.controls), node('small', pick('Risk ', 'الخطر ') + h.initialScore + ' → ' + h.residualScore));
      list.append(item);
    });
    return list;
  }

  // The safety officer's section on the Pending safety reviews page.
  function mountSafetyQueue(host) {
    const user = actor();
    host.replaceChildren();
    if (!api() || user?.role !== 'Safety Officer') { host.hidden = true; return; }
    let tasks; try { tasks = api().safetyQueue(); } catch (_) { host.hidden = true; return; }
    if (!tasks.length) { host.hidden = true; return; }
    host.hidden = false;
    host.append(node('h2', pick('Task hazards awaiting your recommendation', 'مخاطر مهام بانتظار توصيتك') + ' · ' + tasks.length),
      node('p', pick('The supervisor proposed these hazards and controls before assigning the work. Adjust them, then recommend or return. Workers receive the recommended hazards locked and can only add to them.', 'اقترح المشرف هذه المخاطر والإجراءات قبل إسناد العمل. عدّلها ثم أوصِ بها أو أعدها. يستلم العمال المخاطر الموصى بها مقفلة ولا يستطيعون إلا الإضافة عليها.'), 'sp-th__lede'));
    tasks.forEach(task => {
      const card = node('article', undefined, 'sp-th__card');
      card.append(node('h3', task.title), node('p', [task.site + ' · ' + task.area, pick('Supervisor: ', 'المشرف: ') + task.supervisorName, task.startDate + ' → ' + task.endDate].join(' · '), 'sp-th__meta'), node('p', task.description, 'sp-th__desc'));
      const editHost = node('div'), ed = editor(editHost, task.baseline.hazards);
      card.append(editHost);
      const label = node('label', pick('Comment (required if you return it)', 'تعليق (مطلوب إذا أعدتها)'), 'sp-th__sub'), comment = node('textarea'); comment.rows = 2; comment.maxLength = 500;
      const feedback = node('p', undefined, 'sp-th__feedback'); feedback.setAttribute('role', 'status');
      const actions = node('div', undefined, 'sp-th__actions');
      const ok = node('button', pick('Recommend these hazards', 'التوصية بهذه المخاطر')), back = node('button', pick('Return to supervisor', 'إعادتها للمشرف'));
      ok.type = back.type = 'button'; ok.className = 'sp-btn sp-btn--primary'; back.className = 'sp-btn sp-btn--secondary';
      const run = (button, work) => async () => { button.disabled = true; try { await work(); mountSafetyQueue(host); } catch (error) { feedback.textContent = error.message; feedback.dataset.state = 'error'; button.disabled = false; } };
      ok.addEventListener('click', run(ok, () => api().recommend(task.id, { hazards: ed.read(), comment: comment.value })));
      back.addEventListener('click', run(back, () => api().sendBack(task.id, comment.value)));
      actions.append(ok, back); card.append(label, comment, actions, feedback); host.append(card);
    });
  }

  function autoMount() {
    if (!/\/safety\/review-queue\//.test(location.pathname)) return;
    const panel = document.querySelector('.safety-queue-panel');
    if (!panel || !api()) return;
    let host = document.getElementById('taskHazardQueue');
    if (!host) { host = node('section', undefined, 'sp-th sp-th--queue'); host.id = 'taskHazardQueue'; host.hidden = true; panel.before(host); }
    // The queue badge counts permits; tasks waiting for a recommendation are added on top, from the permit count the page painted.
    const paintBadge = () => {
      const badge = document.getElementById('queueBadge'); if (!badge) return;
      if (badge.dataset.permitCount === undefined) badge.dataset.permitCount = String(parseInt(badge.textContent, 10) || 0);
      let waiting = 0; try { waiting = api().safetyQueue().length; } catch (_) { waiting = 0; }
      const total = Number(badge.dataset.permitCount) + waiting;
      badge.textContent = total ? String(total) : '';
    };
    const show = () => { mountSafetyQueue(host); paintBadge(); };
    show(); if (api().ready) api().ready.then(show); root.setTimeout(paintBadge, 600); root.addEventListener('safepermit:assignments-updated', show); root.addEventListener('storage', show);
  }
  document.addEventListener('DOMContentLoaded', autoMount);

  root.SafePermitTaskHazards = Object.freeze({ editor, summaryNode, mountSafetyQueue });
})(window);
