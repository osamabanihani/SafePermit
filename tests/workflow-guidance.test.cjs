const test = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm'), fs = require('node:fs'), path = require('node:path');
function vocabulary(lang = 'en') {
  const context = vm.createContext({ document: { documentElement: { lang } } });
  const base = path.join(__dirname, '../src/SafePermit.Web/wwwroot/shared/js');
  for (const name of ['permit-status-display.js', 'workflow-guidance.js']) vm.runInContext(fs.readFileSync(path.join(base, name), 'utf8'), context);
  return context.SafePermitJourney;
}
test('P7-A display model covers every LEGACY state without authorizing a transition', () => {
  const ui = vocabulary();
  for (const status of ['DRAFT', 'PENDING_SUPERVISOR_REVIEW', 'PENDING_SAFETY_REVIEW', 'PENDING_ADMIN_APPROVAL', 'APPROVED', 'ACTIVE', 'STOPPED', 'RETURNED_FOR_CORRECTION', 'EXPIRED', 'REJECTED', 'CANCELLED', 'CLOSED']) {
    const model = ui.describe({ id: 'PTW-1201', status, basicInfo: { assignmentId: 'task-1' } }, 'worker');
    assert.equal(model.known, true, status); assert.ok(model.body && model.title && model.actor);
    assert.equal('authorized' in model, false); assert.ok(!model.path || !/activate|resume|decision|submit/.test(model.path));
  }
  assert.match(ui.describe({status: 'APPROVED'}, 'worker').body, /Approved is not Active/);
});
test('P7-A future, missing, malformed and malicious statuses have no actionable path in either language', () => {
  for (const language of ['en', 'ar']) for (const status of [null, undefined, 1, {}, 'UNKNOWN_STATE', 'ISSUED', 'PRESTART_VERIFIED', 'READY_TO_START', 'COMPLETED', '<img onerror=alert(1)>']) {
    const model = vocabulary(language).describe({ id: 'PTW-1', status }, 'supervisor');
    assert.equal(model.known, false); assert.equal(model.path, null); assert.ok(model.body);
  }
});
test('P7-A bilingual ownership and navigation distinguish permit correction from report correction', () => {
  for (const lang of ['en', 'ar']) {
    const ui = vocabulary(lang), p = {id: 'PTW-1', status: 'ACTIVE', completionReport: { status: 'Submitted' }};
    assert.match(ui.describe(p, 'supervisor').path, /#supervisorCompletionReport$/);
    assert.match(ui.describe(p, 'worker').actor, lang === 'ar' ? /المشرف/ : /supervisor/);
    p.completionReport.status = 'Returned'; assert.match(ui.describe(p, 'worker').title, lang === 'ar' ? /التقرير النهائي/ : /final report/);
    p.status = 'RETURNED_FOR_CORRECTION'; assert.match(ui.describe(p, 'worker').path, /#correctionAction$/);
    p.status = 'DRAFT'; p.basicInfo = { assignmentId: 'task ?&/one' };
    assert.ok(ui.describe(p, 'worker').path.endsWith(encodeURIComponent(p.basicInfo.assignmentId)));
    assert.equal(ui.describe(p, 'supervisor').path, null, 'supervisor never prepares the worker permit');
    p.status = 'REJECTED'; assert.equal(ui.describe(p, 'supervisor').path, null);
  }
});
