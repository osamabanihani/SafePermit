using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SafePermit.Data;
using SafePermit.Data.ReferenceData;
using SafePermit.Web.Permits;

namespace SafePermit.Web.Tests;

[Collection("app")]
public sealed class PermitsApiTests(AppFixture app)
{
    private static string Email(string tag) => $"{tag}-{Guid.NewGuid().ToString("N")[..8]}@example.test";
    private static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();
    private static async Task<HttpResponseMessage> PutAsync(HttpClient client, string path, object body) => await client.PutJsonAsync(path, body);

    private async Task<(HttpClient Client, Data.Entities.User User)> SignInAsync(string role, string tag)
    {
        var user = await app.CreateUserAsync(Email(tag));
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
            db.UserRoles.Add(new Data.Entities.UserRole { UserId = user.Id, RoleId = (await db.Roles.SingleAsync(r => r.Key == role)).Id });
            await db.SaveChangesAsync();
        }
        var client = app.NewClient();
        await client.LoginAsync(user.Email!);
        return (client, user);
    }

    private static object Hazard(string name = "Falling objects", int il = 4, int isv = 4, int rl = 2, int rs = 2) =>
        new { hazard = name, controls = "Barrier tape and overhead exclusion zone", initialLikelihood = il, initialSeverity = isv, residualLikelihood = rl, residualSeverity = rs };

    private static readonly string[] Codes = ["ppe", "isolation", "loto", "barricade", "tools", "access", "lighting", "emergency", "housekeeping", "toolbox"];
    // LOTO defaults to "not applicable": a "yes" needs a verified isolation record from the Safety Officer (see the safety tests).
    private static object[] Answers(string answer = "yes", string loto = "na") => Codes.Select(c => (object)new { item = c, answer = c == "loto" ? loto : answer, comment = (string?)null }).ToArray();
    private static object Details(int workers = 2, string ppe = "Gloves, helmet, glasses", string emergency = "Muster at gate B and call the control room", string work = "Replace the isolation valve on line 4") =>
        new { workDetails = work, plannedWorkerCount = workers, toolsAndEquipment = "Spanner set", requiredPpe = ppe, emergencyInstructions = emergency };

    /// <summary>A released task with a named worker, the supervisor who owns it, and one signed-in user for every role of the review chain.</summary>
    private sealed class Flow
    {
        public required (string SiteId, string AreaId, string TypeId) Scope;
        public required HttpClient Worker, Supervisor, Safety, Admin;
        public required Data.Entities.User WorkerUser, SupervisorUser, SafetyUser, AdminUser;
        public required string TaskId;
    }

    private async Task<Flow> ReleasedTaskAsync(int startOffsetHours = -1, int endOffsetHours = 5)
    {
        var scope = await app.CreateScopeAsync();
        var (worker, workerUser) = await SignInAsync(RoleKeys.Worker, "p-worker");
        var (supervisor, supervisorUser) = await SignInAsync(RoleKeys.Supervisor, "p-sup");
        var (safety, safetyUser) = await SignInAsync(RoleKeys.SafetyOfficer, "p-safe");
        var (admin, adminUser) = await SignInAsync(RoleKeys.Admin, "p-admin");
        var created = await supervisor.PostJsonAsync("/api/tasks", new
        {
            title = "Replace valve", description = "Replace the isolation valve on line 4.", permitTypeId = scope.TypeId, siteId = scope.SiteId, areaId = scope.AreaId,
            plannedStartAt = DateTimeOffset.UtcNow.AddHours(startOffsetHours), plannedEndAt = DateTimeOffset.UtcNow.AddHours(endOffsetHours), workerIds = new[] { workerUser.Id }, hazards = new[] { Hazard() },
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var taskId = (await Json(created)).GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await safety.PostJsonAsync($"/api/tasks/{taskId}/recommendation", new { hazards = new[] { Hazard() } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await supervisor.PostJsonAsync($"/api/tasks/{taskId}/release")).StatusCode);
        return new Flow { Scope = scope, Worker = worker, Supervisor = supervisor, Safety = safety, Admin = admin, WorkerUser = workerUser, SupervisorUser = supervisorUser, SafetyUser = safetyUser, AdminUser = adminUser, TaskId = taskId };
    }

    private static async Task<string> DraftAsync(Flow f)
    {
        var response = await f.Worker.PostJsonAsync("/api/permits", new { taskId = f.TaskId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await Json(response)).GetProperty("id").GetString()!;
    }

    private static async Task<string> ReadyAsync(Flow f)
    {
        var id = await DraftAsync(f);
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(f.Worker, $"/api/permits/{id}/details", Details())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(f.Worker, $"/api/permits/{id}/risk", new { hazards = new[] { Hazard("Hot surface") } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(f.Worker, $"/api/permits/{id}/checklist", new { answers = Answers() })).StatusCode);
        return id;
    }

    private static async Task<string> SubmittedAsync(Flow f)
    {
        var id = await ReadyAsync(f);
        Assert.Equal(HttpStatusCode.OK, (await f.Worker.PostJsonAsync($"/api/permits/{id}/submit")).StatusCode);
        return id;
    }

    private static async Task<string> ApprovedAsync(Flow f)
    {
        var id = await SubmittedAsync(f);
        foreach (var client in new[] { f.Supervisor, f.Safety, f.Admin })
            Assert.Equal(HttpStatusCode.OK, (await client.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "approve" })).StatusCode);
        return id;
    }

    private static async Task<string> StatusAsync(HttpClient client, string id) => (await Json(await client.GetAsync($"/api/permits/{id}"))).GetProperty("status").GetString()!;

    // ---------------------------------------------------------------- the whole journey

    [Fact]
    public async Task A_permit_goes_from_draft_through_three_reviews_to_active_and_closed()
    {
        var f = await ReleasedTaskAsync();
        var draft = await Json(await f.Worker.PostJsonAsync("/api/permits", new { taskId = f.TaskId }));
        var id = draft.GetProperty("id").GetString()!;
        Assert.Equal("DRAFT", draft.GetProperty("status").GetString());
        Assert.StartsWith("PTW-", draft.GetProperty("permitNumber").GetString());
        Assert.True(int.Parse(draft.GetProperty("permitNumber").GetString()!.Split('-')[1]) >= 1201);
        Assert.Equal(1, draft.GetProperty("hazards").GetArrayLength()); // the supervisor's planned hazard, copied as a baseline
        Assert.Equal("BASELINE", draft.GetProperty("hazards")[0].GetProperty("source").GetString());
        Assert.Equal(10, draft.GetProperty("checklist").GetArrayLength());

        Assert.Equal(HttpStatusCode.OK, (await PutAsync(f.Worker, $"/api/permits/{id}/details", Details())).StatusCode);
        var risk = await Json(await PutAsync(f.Worker, $"/api/permits/{id}/risk", new { hazards = new[] { Hazard("Hot surface") } }));
        Assert.Equal(2, risk.GetProperty("hazards").GetArrayLength());
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(f.Worker, $"/api/permits/{id}/checklist", new { answers = Answers() })).StatusCode);
        var submitted = await Json(await f.Worker.PostJsonAsync($"/api/permits/{id}/submit"));
        Assert.Equal("PENDING_SUPERVISOR_REVIEW", submitted.GetProperty("status").GetString());
        Assert.Equal(1, submitted.GetProperty("reviewCycle").GetInt32());
        Assert.Equal(3, submitted.GetProperty("approvals").GetArrayLength());

        Assert.Equal("PENDING_SAFETY_REVIEW", (await Json(await f.Supervisor.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "approve" }))).GetProperty("status").GetString());
        Assert.Equal("PENDING_ADMIN_APPROVAL", (await Json(await f.Safety.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "approve" }))).GetProperty("status").GetString());
        var approved = await Json(await f.Admin.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "approve" }));
        Assert.Equal("APPROVED", approved.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.String, approved.GetProperty("approvedAt").ValueKind);

        var active = await Json(await f.Admin.PostJsonAsync($"/api/permits/{id}/activate"));
        Assert.Equal("ACTIVE", active.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.String, active.GetProperty("activatedAt").ValueKind);

        var withoutNote = await f.Admin.PostJsonAsync($"/api/permits/{id}/close", new { note = "short", withoutReport = true });
        Assert.Equal("CLOSURE_NOTE_REQUIRED", await withoutNote.ErrorCodeAsync());
        var noReport = await f.Admin.PostJsonAsync($"/api/permits/{id}/close", new { note = "Work finished and site left clean." });
        Assert.Equal(HttpStatusCode.Conflict, noReport.StatusCode);
        Assert.Equal("REPORT_REQUIRED", await noReport.ErrorCodeAsync());
        var closed = await Json(await f.Admin.PostJsonAsync($"/api/permits/{id}/close", new { note = "Work finished and site left clean.", withoutReport = true }));
        Assert.Equal("CLOSED", closed.GetProperty("status").GetString());
        Assert.True(closed.GetProperty("closedWithoutReport").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await f.Admin.PostJsonAsync($"/api/permits/{id}/cancel", new { reason = "Too late" })).StatusCode);

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
        var actions = await db.AuditLogs.Where(a => a.EntityId == id).Select(a => a.Action).ToListAsync();
        foreach (var expected in new[] { "PERMIT_CREATED", "PERMIT_SUBMITTED", "PERMIT_APPROVE", "PERMIT_ACTIVATED", "PERMIT_CLOSED_WITHOUT_REPORT" }) Assert.Contains(expected, actions);
        Assert.Equal(3, await db.PermitApprovals.CountAsync(a => a.PermitId == id && a.Decision == "APPROVED"));
        Assert.Equal(1, await db.PermitReviewCycles.CountAsync(c => c.PermitId == id));
    }

    [Fact]
    public async Task Permit_numbers_are_server_issued_unique_and_sequential_per_company()
    {
        var a = await ReleasedTaskAsync();
        var b = await ReleasedTaskAsync();
        var first = await Json(await a.Worker.PostJsonAsync("/api/permits", new { taskId = a.TaskId }));
        var second = await Json(await b.Worker.PostJsonAsync("/api/permits", new { taskId = b.TaskId }));
        var n1 = int.Parse(first.GetProperty("permitNumber").GetString()!.Split('-')[1]);
        var n2 = int.Parse(second.GetProperty("permitNumber").GetString()!.Split('-')[1]);
        Assert.Equal(n1 + 1, n2);
    }

    // ---------------------------------------------------------------- who may do what

    [Fact]
    public async Task Only_the_named_worker_can_prepare_a_permit_from_a_released_task_and_only_one_live_permit_exists()
    {
        var f = await ReleasedTaskAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.NewClient().GetAsync("/api/permits")).StatusCode);
        var (stranger, _) = await SignInAsync(RoleKeys.Worker, "p-stranger");
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostJsonAsync("/api/permits", new { taskId = f.TaskId })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await f.Supervisor.PostJsonAsync("/api/permits", new { taskId = f.TaskId })).StatusCode); // the supervisor is not named on the task
        Assert.Equal(HttpStatusCode.NotFound, (await f.Worker.PostJsonAsync("/api/permits", new { taskId = "no-such-task" })).StatusCode);

        var id = await DraftAsync(f);
        var again = await f.Worker.PostJsonAsync("/api/permits", new { taskId = f.TaskId });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("PERMIT_EXISTS", await again.ErrorCodeAsync());

        // A rejected permit frees the task for a new one.
        using (var scope = app.Services.CreateScope()) { var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>(); await db.Permits.Where(p => p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, "REJECTED")); }
        Assert.Equal(HttpStatusCode.Created, (await f.Worker.PostJsonAsync("/api/permits", new { taskId = f.TaskId })).StatusCode);
    }

    [Fact]
    public async Task A_task_that_is_not_released_or_has_ended_gives_no_permit()
    {
        var scope = await app.CreateScopeAsync();
        var (worker, workerUser) = await SignInAsync(RoleKeys.Worker, "p-un");
        var (supervisor, _) = await SignInAsync(RoleKeys.Supervisor, "p-un-sup");
        var created = await supervisor.PostJsonAsync("/api/tasks", new
        {
            title = "Unreleased", description = "Not yet released.", permitTypeId = scope.TypeId, siteId = scope.SiteId, areaId = scope.AreaId,
            plannedStartAt = DateTimeOffset.UtcNow.AddHours(1), plannedEndAt = DateTimeOffset.UtcNow.AddHours(4), workerIds = new[] { workerUser.Id }, hazards = new[] { Hazard() },
        });
        var taskId = (await Json(created)).GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.NotFound, (await worker.PostJsonAsync("/api/permits", new { taskId })).StatusCode);

        var ended = await ReleasedTaskAsync();
        using (var s = app.Services.CreateScope()) { var db = s.ServiceProvider.GetRequiredService<SafePermitDbContext>(); await db.Tasks.Where(t => t.Id == ended.TaskId).ExecuteUpdateAsync(x => x.SetProperty(t => t.PlannedEndAt, DateTime.UtcNow.AddMinutes(-5))); }
        Assert.Equal("SCHEDULE_PASSED", await (await ended.Worker.PostJsonAsync("/api/permits", new { taskId = ended.TaskId })).ErrorCodeAsync());
    }

    [Fact]
    public async Task Permits_are_visible_only_to_the_people_who_need_them()
    {
        var f = await ReleasedTaskAsync();
        var id = await DraftAsync(f);
        var (other, _) = await SignInAsync(RoleKeys.Worker, "p-other");
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/permits/{id}")).StatusCode);
        Assert.Equal(0, (await Json(await other.GetAsync("/api/permits"))).GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await f.Safety.GetAsync($"/api/permits/{id}")).StatusCode); // other people's drafts stay private
        Assert.Equal(HttpStatusCode.OK, (await f.Supervisor.GetAsync($"/api/permits/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.Admin.GetAsync($"/api/permits/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutJsonAsync($"/api/permits/{id}/details", Details())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await f.Supervisor.PutJsonAsync($"/api/permits/{id}/details", Details())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostJsonAsync($"/api/permits/{id}/submit")).StatusCode);

        var f2 = await ReleasedTaskAsync();
        var id2 = await SubmittedAsync(f2);
        Assert.Equal(HttpStatusCode.OK, (await f2.Safety.GetAsync($"/api/permits/{id2}")).StatusCode); // once submitted the Safety Officer sees it
        Assert.Contains((await Json(await f2.Safety.GetAsync("/api/permits"))).EnumerateArray(), p => p.GetProperty("id").GetString() == id2);
        Assert.Contains((await Json(await f2.Admin.GetAsync("/api/permits?status=PENDING_SUPERVISOR_REVIEW"))).EnumerateArray(), p => p.GetProperty("id").GetString() == id2);
    }

    // ---------------------------------------------------------------- preparation rules

    [Fact]
    public async Task Details_risk_and_checklist_rules_are_enforced_by_the_server()
    {
        var f = await ReleasedTaskAsync();
        var id = await DraftAsync(f);
        async Task<string> Code(HttpResponseMessage r) => await r.ErrorCodeAsync();
        Assert.Equal("WORKER_COUNT", await Code(await PutAsync(f.Worker, $"/api/permits/{id}/details", Details(workers: 0))));
        Assert.Equal("WORKER_COUNT", await Code(await PutAsync(f.Worker, $"/api/permits/{id}/details", Details(workers: 51))));

        Assert.Equal("HAZARD_RESIDUAL", await Code(await PutAsync(f.Worker, $"/api/permits/{id}/risk", new { hazards = new[] { Hazard(il: 5, isv: 5, rl: 4, rs: 3) } })));
        Assert.Equal("HAZARD_RATINGS", await Code(await PutAsync(f.Worker, $"/api/permits/{id}/risk", new { hazards = new[] { Hazard(il: 0) } })));
        Assert.Equal("HAZARD_NAME", await Code(await PutAsync(f.Worker, $"/api/permits/{id}/risk", new { hazards = new[] { Hazard("ab") } })));
        Assert.Equal("TOO_MANY_HAZARDS", await Code(await PutAsync(f.Worker, $"/api/permits/{id}/risk", new { hazards = Enumerable.Range(0, 21).Select(i => Hazard("Hazard " + i)).ToArray() })));

        Assert.Equal("CHECKLIST_INCOMPLETE", await Code(await PutAsync(f.Worker, $"/api/permits/{id}/checklist", new { answers = Answers().Take(9).ToArray() })));
        Assert.Equal("CHECKLIST_INCOMPLETE", await Code(await PutAsync(f.Worker, $"/api/permits/{id}/checklist", new { answers = Answers("maybe") })));
        Assert.Equal("CHECKLIST_REQUIRED_NOT_MET", await Code(await PutAsync(f.Worker, $"/api/permits/{id}/checklist", new { answers = Codes.Select(c => (object)new { item = c, answer = c == "ppe" ? "no" : "yes", comment = "explained" }).ToArray() })));
        Assert.Equal("CHECKLIST_COMMENT_REQUIRED", await Code(await PutAsync(f.Worker, $"/api/permits/{id}/checklist", new { answers = Codes.Select(c => (object)new { item = c, answer = c == "lighting" ? "no" : "yes", comment = (string?)null }).ToArray() })));
        // "No" on an optional item with a comment, and "not applicable" on mandatory items, are accepted.
        var accepted = await PutAsync(f.Worker, $"/api/permits/{id}/checklist", new { answers = Codes.Select(c => (object)new { item = c, answer = c == "lighting" ? "no" : "na", comment = c == "lighting" ? "Daylight work only" : null }).ToArray() });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
    }

    [Fact]
    public async Task A_permit_cannot_be_submitted_until_it_is_complete_and_the_risk_is_acceptable()
    {
        var f = await ReleasedTaskAsync();
        var id = await DraftAsync(f);
        await PutAsync(f.Worker, $"/api/permits/{id}/details", Details());
        Assert.Equal("CHECKLIST_INCOMPLETE", await (await f.Worker.PostJsonAsync($"/api/permits/{id}/submit")).ErrorCodeAsync());
        await PutAsync(f.Worker, $"/api/permits/{id}/checklist", new { answers = Answers() });

        // A baseline hazard that can no longer be accepted (the stored scores change under the permit) blocks submission.
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
            await db.RiskAssessments.Where(r => r.PermitId == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.ResidualRiskScore, 12));
        }
        Assert.Equal("RISK_NOT_ACCEPTABLE", await (await f.Worker.PostJsonAsync($"/api/permits/{id}/submit")).ErrorCodeAsync());
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
            await db.RiskAssessments.Where(r => r.PermitId == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.ResidualRiskScore, 4));
        }
        Assert.Equal(HttpStatusCode.OK, (await f.Worker.PostJsonAsync($"/api/permits/{id}/submit")).StatusCode);
        // After submission the worker can no longer edit or submit again.
        Assert.Equal("PERMIT_LOCKED", await (await PutAsync(f.Worker, $"/api/permits/{id}/details", Details())).ErrorCodeAsync());
        Assert.Equal("PERMIT_LOCKED", await (await f.Worker.PostJsonAsync($"/api/permits/{id}/submit")).ErrorCodeAsync());
    }

    [Fact]
    public async Task A_stale_version_is_refused_instead_of_overwriting_a_newer_change()
    {
        var f = await ReleasedTaskAsync();
        var id = await DraftAsync(f);
        var response = await f.Worker.PutJsonAsync($"/api/permits/{id}/details", new { workDetails = "Replace the valve on line 4", plannedWorkerCount = 2, requiredPpe = "Gloves", emergencyInstructions = "Call control room", version = 999 });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("CONCURRENT_UPDATE", await response.ErrorCodeAsync());
    }

    // ---------------------------------------------------------------- review rules

    [Fact]
    public async Task Only_the_right_role_decides_each_step_and_never_out_of_order()
    {
        var f = await ReleasedTaskAsync();
        var id = await SubmittedAsync(f);
        var approve = new { decision = "approve" };
        // Wrong role at the Supervisor step.
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Safety.PostJsonAsync($"/api/permits/{id}/decision", approve)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Admin.PostJsonAsync($"/api/permits/{id}/decision", approve)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Worker.PostJsonAsync($"/api/permits/{id}/decision", approve)).StatusCode);
        var (otherSupervisor, _) = await SignInAsync(RoleKeys.Supervisor, "p-sup2");
        Assert.Equal(HttpStatusCode.NotFound, (await otherSupervisor.PostJsonAsync($"/api/permits/{id}/decision", approve)).StatusCode); // not assigned, cannot even see it
        Assert.Equal("PENDING_SUPERVISOR_REVIEW", await StatusAsync(f.Admin, id));

        Assert.Equal(HttpStatusCode.OK, (await f.Supervisor.PostJsonAsync($"/api/permits/{id}/decision", approve)).StatusCode);
        // The supervisor cannot decide the Safety step.
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Supervisor.PostJsonAsync($"/api/permits/{id}/decision", approve)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Admin.PostJsonAsync($"/api/permits/{id}/decision", approve)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.Safety.PostJsonAsync($"/api/permits/{id}/decision", approve)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Safety.PostJsonAsync($"/api/permits/{id}/decision", approve)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.Admin.PostJsonAsync($"/api/permits/{id}/decision", approve)).StatusCode);
        Assert.Equal("APPROVED", await StatusAsync(f.Admin, id));
        Assert.Equal("NOT_UNDER_REVIEW", await (await f.Admin.PostJsonAsync($"/api/permits/{id}/decision", approve)).ErrorCodeAsync());
    }

    [Fact]
    public async Task Returning_or_rejecting_needs_a_reason_and_a_returned_permit_restarts_a_new_cycle_with_history()
    {
        var f = await ReleasedTaskAsync();
        var id = await SubmittedAsync(f);
        Assert.Equal("RATIONALE_REQUIRED", await (await f.Supervisor.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "return", comment = "no" })).ErrorCodeAsync());
        Assert.Equal("INVALID_DECISION", await (await f.Supervisor.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "maybe" })).ErrorCodeAsync());
        var returned = await Json(await f.Supervisor.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "return", comment = "Add the lifting plan details" }));
        Assert.Equal("RETURNED_FOR_CORRECTION", returned.GetProperty("status").GetString());

        // The worker corrects and resubmits: cycle 2, revision 1, a new set of approval steps, and the old decisions stay as history.
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(f.Worker, $"/api/permits/{id}/details", Details(work: "Replace the isolation valve on line 4 with lifting plan"))).StatusCode);
        var resubmitted = await Json(await f.Worker.PostJsonAsync($"/api/permits/{id}/submit"));
        Assert.Equal("PENDING_SUPERVISOR_REVIEW", resubmitted.GetProperty("status").GetString());
        Assert.Equal(2, resubmitted.GetProperty("reviewCycle").GetInt32());
        Assert.Equal(1, resubmitted.GetProperty("revision").GetInt32());
        Assert.Equal(6, resubmitted.GetProperty("approvals").GetArrayLength());
        Assert.Contains(resubmitted.GetProperty("approvals").EnumerateArray(), a => a.GetProperty("cycle").GetInt32() == 1 && a.GetProperty("decision").GetString() == "RETURNED");

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
        Assert.Equal(2, await db.PermitReviewCycles.CountAsync(c => c.PermitId == id));
        Assert.Equal(1, await db.PermitRevisions.CountAsync(r => r.PermitId == id));
        Assert.NotNull(await db.PermitReviewCycles.Where(c => c.PermitId == id && c.CycleNumber == 1).Select(c => c.ClosedAt).SingleAsync());

        // Rejection is final: the permit cannot be edited, submitted or reviewed again.
        var g = await ReleasedTaskAsync();
        var rejectedId = await SubmittedAsync(g);
        Assert.Equal(HttpStatusCode.OK, (await g.Supervisor.PostJsonAsync($"/api/permits/{rejectedId}/decision", new { decision = "approve" })).StatusCode);
        var rejected = await Json(await g.Safety.PostJsonAsync($"/api/permits/{rejectedId}/decision", new { decision = "reject", comment = "Unsafe method for this area" }));
        Assert.Equal("REJECTED", rejected.GetProperty("status").GetString());
        Assert.Equal("PERMIT_LOCKED", await (await g.Worker.PostJsonAsync($"/api/permits/{rejectedId}/submit")).ErrorCodeAsync());
        Assert.Equal("NOT_UNDER_REVIEW", await (await g.Admin.PostJsonAsync($"/api/permits/{rejectedId}/decision", new { decision = "approve" })).ErrorCodeAsync());
    }

    [Fact]
    public async Task One_person_cannot_review_their_own_permit_or_decide_two_steps_of_one_review()
    {
        var f = await ReleasedTaskAsync();
        var id = await SubmittedAsync(f);
        // A user who is both the Admin and the permit's worker cannot approve it.
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
            db.UserRoles.Add(new Data.Entities.UserRole { UserId = f.WorkerUser.Id, RoleId = (await db.Roles.SingleAsync(r => r.Key == RoleKeys.Supervisor)).Id });
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Worker.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "approve" })).StatusCode);

        // The supervisor who approved step one also holds the Safety role: they cannot approve step two as well.
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
            db.UserRoles.Add(new Data.Entities.UserRole { UserId = f.SupervisorUser.Id, RoleId = (await db.Roles.SingleAsync(r => r.Key == RoleKeys.SafetyOfficer)).Id });
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.OK, (await f.Supervisor.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "approve" })).StatusCode);
        var second = await f.Supervisor.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "approve" });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("REVIEWER_ALREADY_DECIDED", await second.ErrorCodeAsync());
        Assert.Equal("PENDING_SAFETY_REVIEW", await StatusAsync(f.Admin, id));
    }

    [Fact]
    public async Task Two_simultaneous_decisions_on_one_step_leave_exactly_one_winner()
    {
        var f = await ReleasedTaskAsync();
        var id = await SubmittedAsync(f);
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => f.Supervisor.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "approve" })));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal("PENDING_SAFETY_REVIEW", await StatusAsync(f.Admin, id));
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
        Assert.Equal(1, await db.PermitApprovals.CountAsync(a => a.PermitId == id && a.Decision == "APPROVED"));
    }

    [Fact]
    public async Task A_permit_whose_schedule_has_ended_cannot_be_approved()
    {
        var f = await ReleasedTaskAsync();
        var id = await SubmittedAsync(f);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
            await db.Permits.Where(p => p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.PlannedEndAt, DateTime.UtcNow.AddMinutes(-1)));
        }
        Assert.Equal("SCHEDULE_PASSED", await (await f.Supervisor.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "approve" })).ErrorCodeAsync());
    }

    // ---------------------------------------------------------------- activation, closing, cancelling, expiry

    [Fact]
    public async Task Approval_is_not_activation_and_only_an_admin_activates_after_the_start_time()
    {
        var f = await ReleasedTaskAsync(startOffsetHours: 1, endOffsetHours: 5);
        var id = await ApprovedAsync(f);
        Assert.Equal("APPROVED", await StatusAsync(f.Admin, id));
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Supervisor.PostJsonAsync($"/api/permits/{id}/activate")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Safety.PostJsonAsync($"/api/permits/{id}/activate")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Worker.PostJsonAsync($"/api/permits/{id}/activate")).StatusCode);
        var early = await f.Admin.PostJsonAsync($"/api/permits/{id}/activate");
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Equal("NOT_STARTED", await early.ErrorCodeAsync());

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
            await db.Permits.Where(p => p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.PlannedStartAt, DateTime.UtcNow.AddMinutes(-1)));
        }
        Assert.Equal(HttpStatusCode.OK, (await f.Admin.PostJsonAsync($"/api/permits/{id}/activate")).StatusCode);
        Assert.Equal("NOT_APPROVED", await (await f.Admin.PostJsonAsync($"/api/permits/{id}/activate")).ErrorCodeAsync());
    }

    [Fact]
    public async Task Only_approved_or_stopped_permits_can_be_cancelled_and_a_reason_is_required()
    {
        var f = await ReleasedTaskAsync();
        var id = await ApprovedAsync(f);
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Supervisor.PostJsonAsync($"/api/permits/{id}/cancel", new { reason = "Changed plan" })).StatusCode);
        Assert.Equal("REASON_REQUIRED", await (await f.Admin.PostJsonAsync($"/api/permits/{id}/cancel", new { reason = "x" })).ErrorCodeAsync());
        var cancelled = await Json(await f.Admin.PostJsonAsync($"/api/permits/{id}/cancel", new { reason = "Work postponed" }));
        Assert.Equal("CANCELLED", cancelled.GetProperty("status").GetString());
        Assert.Equal("Work postponed", cancelled.GetProperty("cancellationReason").GetString());

        var g = await ReleasedTaskAsync();
        var submitted = await SubmittedAsync(g);
        Assert.Equal("NOT_CANCELLABLE", await (await g.Admin.PostJsonAsync($"/api/permits/{submitted}/cancel", new { reason = "Not yet approved" })).ErrorCodeAsync());
        Assert.Equal("NOT_ACTIVE", await (await g.Admin.PostJsonAsync($"/api/permits/{submitted}/close", new { note = "Closing a permit that never started", withoutReport = true })).ErrorCodeAsync());
    }

    [Fact]
    public async Task A_permit_with_an_acknowledged_completion_report_closes_without_the_exception()
    {
        var f = await ReleasedTaskAsync();
        var id = await ApprovedAsync(f);
        Assert.Equal(HttpStatusCode.OK, (await f.Admin.PostJsonAsync($"/api/permits/{id}/activate")).StatusCode);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
            var organizationId = await db.Permits.Where(p => p.Id == id).Select(p => p.OrganizationId).SingleAsync();
            db.PermitCompletionReports.Add(new Data.Entities.PermitCompletionReport
            {
                OrganizationId = organizationId, PermitId = id, WorkCompleted = "YES", SiteLeftSafe = true, SubmittedById = f.WorkerUser.Id,
                Status = "ACKNOWLEDGED", ReviewDecision = "ACKNOWLEDGE", ReviewedById = f.SupervisorUser.Id, ReviewedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }
        var closed = await Json(await f.Admin.PostJsonAsync($"/api/permits/{id}/close", new { note = "Report acknowledged and site handed back." }));
        Assert.Equal("CLOSED", closed.GetProperty("status").GetString());
        Assert.False(closed.GetProperty("closedWithoutReport").GetBoolean());
    }

    [Fact]
    public async Task Overdue_permits_expire_by_system_action_and_everything_else_is_left_alone()
    {
        var f = await ReleasedTaskAsync();
        var approved = await ApprovedAsync(f);
        var g = await ReleasedTaskAsync();
        var active = await ApprovedAsync(g);
        Assert.Equal(HttpStatusCode.OK, (await g.Admin.PostJsonAsync($"/api/permits/{active}/activate")).StatusCode);
        var h = await ReleasedTaskAsync();
        var submitted = await SubmittedAsync(h);

        using (var scope = app.Services.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<PermitService>();
            Assert.Equal(0, await service.ExpireOverdueAsync(DateTime.UtcNow));            // nothing is overdue yet
            Assert.Equal("APPROVED", await StatusAsync(f.Admin, approved));
            await service.ExpireOverdueAsync(DateTime.UtcNow.AddHours(8));                  // 8 hours later every end has passed
        }
        Assert.Equal("EXPIRED", await StatusAsync(f.Admin, approved));
        Assert.Equal("EXPIRED", await StatusAsync(g.Admin, active));
        Assert.Equal("PENDING_SUPERVISOR_REVIEW", await StatusAsync(h.Admin, submitted)); // a permit still in review is not expired by this job
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
            var log = await db.AuditLogs.SingleAsync(a => a.EntityId == approved && a.Action == "PERMIT_EXPIRED");
            Assert.Null(log.ActorUserId);
        }
        Assert.Equal("NOT_APPROVED", await (await f.Admin.PostJsonAsync($"/api/permits/{approved}/activate")).ErrorCodeAsync());
    }

    // ---------------------------------------------------------------- safety records (slice 4f)

    private static async Task<string> ReadyWithLotoAsync(Flow f, string loto)
    {
        var id = await DraftAsync(f);
        await PutAsync(f.Worker, $"/api/permits/{id}/details", Details());
        await PutAsync(f.Worker, $"/api/permits/{id}/risk", new { hazards = new[] { Hazard("Hot surface") } });
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(f.Worker, $"/api/permits/{id}/checklist", new { answers = Answers("yes", loto) })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.Worker.PostJsonAsync($"/api/permits/{id}/submit")).StatusCode);
        return id;
    }

    private static async Task<JsonElement> SafetyOk(HttpResponseMessage response) { Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync()); return await Json(response); }

    [Fact]
    public async Task Gates_and_isolations_are_recorded_and_verified_only_by_the_safety_officer_and_block_approval_until_cleared()
    {
        var f = await ReleasedTaskAsync();
        var id = await ReadyWithLotoAsync(f, loto: "yes");
        Assert.Equal(HttpStatusCode.OK, (await f.Supervisor.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "approve" })).StatusCode); // the supervisor stage is exempt from LOTO

        // Nobody but a Safety Officer records gates or isolations.
        foreach (var client in new[] { f.Worker, f.Supervisor, f.Admin })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostJsonAsync("/api/safety/gates", new { permit = id, title = "Gas test", requiredEvidence = "Gas test certificate" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostJsonAsync("/api/safety/isolations", new { permit = id, title = "Pump isolation", energyAndControlDetails = "Electrical lock-out" })).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.NewClient().GetAsync("/api/safety/gates")).StatusCode);

        // LOTO "yes" and no isolation record: the Safety stage is blocked, and the reason is stated.
        var review = await Json(await f.Safety.GetAsync($"/api/safety/review/{id}"));
        Assert.False(review.GetProperty("eligible").GetBoolean());
        Assert.Contains("LOTO isolation verification required", review.GetProperty("blockers").EnumerateArray().Select(x => x.GetString()));
        var blocked = await f.Safety.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "approve" });
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal("SAFETY_BLOCKED", await blocked.ErrorCodeAsync());

        var gate = await SafetyOk(await f.Safety.PostJsonAsync("/api/safety/gates", new { permit = id, title = "Gas test", requiredEvidence = "Gas test certificate" }));
        var isolation = await SafetyOk(await f.Safety.PostJsonAsync("/api/safety/isolations", new { permit = id, title = "Pump isolation", location = "Pump house", energyAndControlDetails = "Electrical lock-out and tag" }));
        Assert.Equal("PENDING", gate.GetProperty("status").GetString());
        Assert.Equal("EVIDENCE_REQUIRED", await (await f.Safety.PostJsonAsync($"/api/safety/gates/{gate.GetProperty("id").GetString()}/verify", new { evidence = "short" })).ErrorCodeAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Admin.PostJsonAsync($"/api/safety/gates/{gate.GetProperty("id").GetString()}/verify", new { evidence = "Certificate checked on site" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await f.Safety.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "approve" })).StatusCode); // gate and isolation still open

        Assert.Equal("VERIFIED", (await SafetyOk(await f.Safety.PostJsonAsync($"/api/safety/gates/{gate.GetProperty("id").GetString()}/verify", new { evidence = "Certificate checked on site" }))).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await f.Safety.PostJsonAsync($"/api/safety/gates/{gate.GetProperty("id").GetString()}/verify", new { evidence = "Certificate checked again" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await f.Safety.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "approve" })).StatusCode); // isolation still pending
        Assert.Equal(HttpStatusCode.Conflict, (await f.Safety.PostJsonAsync($"/api/safety/isolations/{isolation.GetProperty("id").GetString()}/release", new { evidence = "Releasing before verifying" })).StatusCode);
        Assert.Equal("VERIFIED", (await SafetyOk(await f.Safety.PostJsonAsync($"/api/safety/isolations/{isolation.GetProperty("id").GetString()}/verify", new { evidence = "Zero energy verified with tester" }))).GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.OK, (await f.Safety.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "approve" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.Admin.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "approve" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.Admin.PostJsonAsync($"/api/permits/{id}/activate")).StatusCode);

        // An isolation applied for the work must be released before the permit can close.
        var closing = await f.Admin.PostJsonAsync($"/api/permits/{id}/close", new { note = "Work finished and handed back.", withoutReport = true });
        Assert.Equal(HttpStatusCode.Conflict, closing.StatusCode);
        Assert.Equal("CLOSURE_BLOCKED", await closing.ErrorCodeAsync());
        Assert.Equal("CLOSED", (await SafetyOk(await f.Safety.PostJsonAsync($"/api/safety/isolations/{isolation.GetProperty("id").GetString()}/release", new { evidence = "Locks removed and area restored" }))).GetProperty("status").GetString());
        Assert.Equal("CLOSED", (await Json(await f.Admin.PostJsonAsync($"/api/permits/{id}/close", new { note = "Work finished and handed back.", withoutReport = true }))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task An_unverified_gate_blocks_activation_too_even_after_approval()
    {
        var f = await ReleasedTaskAsync();
        var id = await ApprovedAsync(f);
        var gate = await SafetyOk(await f.Safety.PostJsonAsync("/api/safety/gates", new { permit = id, title = "Hot work area check", requiredEvidence = "Fire watch signed on" }));
        var refused = await f.Admin.PostJsonAsync($"/api/permits/{id}/activate");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("SAFETY_BLOCKED", await refused.ErrorCodeAsync());
        await SafetyOk(await f.Safety.PostJsonAsync($"/api/safety/gates/{gate.GetProperty("id").GetString()}/verify", new { evidence = "Fire watch signed on at 08:00" }));
        Assert.Equal(HttpStatusCode.OK, (await f.Admin.PostJsonAsync($"/api/permits/{id}/activate")).StatusCode);
    }

    [Fact]
    public async Task Stop_work_suspends_the_permit_and_resume_is_a_separate_authorized_step_that_reauthorizes_active_work()
    {
        var f = await ReleasedTaskAsync();
        var id = await ApprovedAsync(f);
        Assert.Equal(HttpStatusCode.OK, (await f.Admin.PostJsonAsync($"/api/permits/{id}/activate")).StatusCode);
        var (stranger, _) = await SignInAsync(RoleKeys.Worker, "p-stop-stranger");
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostJsonAsync("/api/safety/stop-work", new { permit = id, title = "Gas smell", unsafeCondition = "Gas smell at the bracket" })).StatusCode);
        Assert.Equal("INVALID_REQUEST", await (await f.Worker.PostJsonAsync("/api/safety/stop-work", new { permit = id, title = "x", unsafeCondition = "y" })).ErrorCodeAsync());

        var stopped = await SafetyOk(await f.Worker.PostJsonAsync("/api/safety/stop-work", new { permit = id, title = "Gas smell", unsafeCondition = "Gas smell near the bracket", location = "Pump house" }));
        var caseId = stopped.GetProperty("id").GetString()!;
        Assert.Equal("OPEN", stopped.GetProperty("status").GetString());
        var view = await Json(await f.Admin.GetAsync($"/api/permits/{id}"));
        Assert.Equal("STOPPED", view.GetProperty("status").GetString());
        Assert.Equal("ACTIVE", view.GetProperty("safety").GetProperty("previousStatusBeforeStop").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await f.Worker.PostJsonAsync("/api/safety/stop-work", new { permit = id, title = "Again", unsafeCondition = "Second report" })).StatusCode);

        // A stopped permit cannot be closed or approved, and resume cannot be requested while the case is open.
        Assert.Equal(HttpStatusCode.Conflict, (await f.Admin.PostJsonAsync($"/api/permits/{id}/close", new { note = "Closing a stopped permit", withoutReport = true })).StatusCode);
        Assert.Equal("CASE_OPEN", await (await f.Worker.PostJsonAsync("/api/safety/resume/request", new { permit = id, reason = "Gas cleared" })).ErrorCodeAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Worker.PostJsonAsync($"/api/safety/stop-work/{caseId}/close", new { evidence = "Worker trying to close it" })).StatusCode);
        Assert.Equal("EVIDENCE_REQUIRED", await (await f.Safety.PostJsonAsync($"/api/safety/stop-work/{caseId}/close", new { evidence = "short" })).ErrorCodeAsync());
        Assert.Equal("CLOSED", (await SafetyOk(await f.Safety.PostJsonAsync($"/api/safety/stop-work/{caseId}/close", new { evidence = "Leak repaired and gas test clear", resumptionConditions = "Gas test every hour" }))).GetProperty("status").GetString());
        Assert.Equal("STOPPED", await StatusAsync(f.Admin, id)); // closing the case does not resume the permit

        Assert.Equal("RATIONALE_REQUIRED", await (await f.Worker.PostJsonAsync("/api/safety/resume/request", new { permit = id, reason = "ok" })).ErrorCodeAsync());
        Assert.Equal(HttpStatusCode.OK, (await f.Worker.PostJsonAsync("/api/safety/resume/request", new { permit = id, reason = "Leak repaired and gas clear" })).StatusCode);
        Assert.Equal("RESUME_PENDING", await (await f.Worker.PostJsonAsync("/api/safety/resume/request", new { permit = id, reason = "Asking again" })).ErrorCodeAsync());
        Assert.Equal("PENDING", (await Json(await f.Admin.GetAsync($"/api/permits/{id}"))).GetProperty("safety").GetProperty("resumeRequest").GetProperty("status").GetString());

        // Only the Safety Officer decides; a rejection keeps the permit stopped.
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Admin.PostJsonAsync("/api/safety/resume/decide", new { permit = id, decision = "approve", evidence = "Admin is not the reviewer" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Supervisor.PostJsonAsync("/api/safety/resume/decide", new { permit = id, decision = "approve", evidence = "Supervisor is not the reviewer" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.Safety.PostJsonAsync("/api/safety/resume/decide", new { permit = id, decision = "reject", evidence = "Controls not sufficient yet" })).StatusCode);
        Assert.Equal("STOPPED", await StatusAsync(f.Admin, id));
        Assert.Equal("NO_PENDING_RESUME", await (await f.Safety.PostJsonAsync("/api/safety/resume/decide", new { permit = id, decision = "approve", evidence = "Nothing pending now" })).ErrorCodeAsync());

        // A second request is approved: Active work returns to Safety review, never straight to Active.
        Assert.Equal(HttpStatusCode.OK, (await f.Worker.PostJsonAsync("/api/safety/resume/request", new { permit = id, reason = "Additional ventilation installed" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.Safety.PostJsonAsync("/api/safety/resume/decide", new { permit = id, decision = "approve", evidence = "Ventilation and gas test verified" })).StatusCode);
        var resumed = await Json(await f.Admin.GetAsync($"/api/permits/{id}"));
        Assert.Equal("PENDING_SAFETY_REVIEW", resumed.GetProperty("status").GetString());
        Assert.Equal(1, resumed.GetProperty("revision").GetInt32());
        var current = resumed.GetProperty("approvals").EnumerateArray().Where(a => a.GetProperty("cycle").GetInt32() == resumed.GetProperty("reviewCycle").GetInt32()).ToList();
        Assert.Equal("APPROVED", current.Single(a => a.GetProperty("step").GetInt32() == 1).GetProperty("decision").GetString());
        Assert.All(current.Where(a => a.GetProperty("step").GetInt32() >= 2), a => Assert.Equal("PENDING", a.GetProperty("decision").GetString()));
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
        Assert.Equal(1, await db.PermitRevisions.CountAsync(r => r.PermitId == id && r.Reason == "Resumed work must be re-authorized"));
        Assert.Contains("PERMIT_STOPPED", await db.AuditLogs.Where(a => a.EntityId == id).Select(a => a.Action).ToListAsync());

        // The work then goes through the Safety and Admin decisions again.
        Assert.Equal(HttpStatusCode.OK, (await f.Safety.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "approve" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.Admin.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "approve" })).StatusCode);
        Assert.Equal("APPROVED", await StatusAsync(f.Admin, id));
    }

    [Fact]
    public async Task A_permit_stopped_before_activation_resumes_to_its_previous_stage_and_only_live_permits_can_be_stopped()
    {
        var f = await ReleasedTaskAsync();
        var draft = await DraftAsync(f);
        Assert.Equal(HttpStatusCode.Conflict, (await f.Worker.PostJsonAsync("/api/safety/stop-work", new { permit = draft, title = "Too early", unsafeCondition = "A draft is not live work" })).StatusCode);
        var id = await ApprovedAsync(await ReleasedTaskAsync());
        var g = await ReleasedTaskAsync();
        var approved = await ApprovedAsync(g);
        var stopped = await SafetyOk(await g.Supervisor.PostJsonAsync("/api/safety/stop-work", new { permit = approved, title = "Crane nearby", unsafeCondition = "Crane operating over the area" })); // the assigned supervisor may stop
        Assert.Equal("STOPPED", await StatusAsync(g.Admin, approved));
        Assert.Equal(HttpStatusCode.Conflict, (await g.Admin.PostJsonAsync($"/api/permits/{approved}/activate")).StatusCode);
        await SafetyOk(await g.Safety.PostJsonAsync($"/api/safety/stop-work/{stopped.GetProperty("id").GetString()}/close", new { evidence = "Crane moved to another area" }));
        await SafetyOk(await g.Supervisor.PostJsonAsync("/api/safety/resume/request", new { permit = approved, reason = "Crane moved away from the area" }));
        await SafetyOk(await g.Safety.PostJsonAsync("/api/safety/resume/decide", new { permit = approved, decision = "approve", evidence = "Area clear and verified" }));
        Assert.Equal("APPROVED", await StatusAsync(g.Admin, approved));
        Assert.Equal(HttpStatusCode.OK, (await g.Admin.PostJsonAsync($"/api/permits/{approved}/activate")).StatusCode);
        _ = id;
    }
}
