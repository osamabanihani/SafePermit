using System.Net;
using SafePermit.Web.Permits;

namespace SafePermit.Web.Tests;

/// <summary>Characterization of the legacy lifecycle through the real API: every status change the server makes during complete journeys is a transition the model knows (and nothing else happens).</summary>
public sealed partial class PermitsApiTests
{
    private sealed class Trail(Func<Task<string>> read)
    {
        public readonly List<string> Seen = [];
        public async Task Mark() { var s = await read(); if (Seen.Count == 0 || Seen[^1] != s) Seen.Add(s); }
        public void AssertAllKnown(string journey)
        {
            for (var i = 1; i < Seen.Count; i++) Assert.True(PermitLifecycle.IsAllowed(Seen[i - 1], Seen[i]), $"{journey}: {Seen[i - 1]} to {Seen[i]} is not a transition of the lifecycle model");
        }
    }

    [Fact]
    public async Task A_complete_journey_with_return_stop_and_resume_only_uses_transitions_the_lifecycle_model_knows()
    {
        var f = await ReleasedTaskAsync();
        var id = await DraftAsync(f);
        var trail = new Trail(() => StatusAsync(f.Admin, id));
        await trail.Mark();
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(f.Worker, $"/api/permits/{id}/details", Details())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(f.Worker, $"/api/permits/{id}/risk", new { hazards = new[] { Hazard("Hot surface") } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(f.Worker, $"/api/permits/{id}/checklist", new { answers = Answers() })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.Worker.PostJsonAsync($"/api/permits/{id}/submit")).StatusCode); await trail.Mark();
        Assert.Equal(HttpStatusCode.OK, (await f.Supervisor.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "return", comment = "Please add the emergency details" })).StatusCode); await trail.Mark();
        Assert.Equal(HttpStatusCode.OK, (await f.Worker.PostJsonAsync($"/api/permits/{id}/submit")).StatusCode); await trail.Mark();
        foreach (var client in new[] { f.Supervisor, f.Safety, f.Admin }) { Assert.Equal(HttpStatusCode.OK, (await client.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "approve" })).StatusCode); await trail.Mark(); }
        Assert.Equal(HttpStatusCode.OK, (await f.Admin.PostJsonAsync($"/api/permits/{id}/activate")).StatusCode); await trail.Mark();

        var stopped = await SafetyOk(await f.Worker.PostJsonAsync("/api/safety/stop-work", new { permit = id, title = "Gas smell", unsafeCondition = "Gas smell near the bracket" })); await trail.Mark();
        var caseId = stopped.GetProperty("id").GetString()!;
        await SafetyOk(await f.Safety.PostJsonAsync($"/api/safety/stop-work/{caseId}/close", new { evidence = "Leak repaired and gas test clear" }));
        Assert.Equal(HttpStatusCode.OK, (await f.Worker.PostJsonAsync("/api/safety/resume/request", new { permit = id, reason = "Leak repaired and gas clear" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.Safety.PostJsonAsync("/api/safety/resume/decide", new { permit = id, decision = "approve", evidence = "Controls verified on site" })).StatusCode); await trail.Mark();
        foreach (var client in new[] { f.Safety, f.Admin }) { Assert.Equal(HttpStatusCode.OK, (await client.PostJsonAsync($"/api/permits/{id}/decision", new { decision = "approve" })).StatusCode); await trail.Mark(); }
        Assert.Equal(HttpStatusCode.OK, (await f.Admin.PostJsonAsync($"/api/permits/{id}/activate")).StatusCode); await trail.Mark();
        Assert.Equal(HttpStatusCode.OK, (await f.Admin.PostJsonAsync($"/api/permits/{id}/close", new { note = "Work finished and handed back.", withoutReport = true })).StatusCode); await trail.Mark();

        Assert.Equal(["DRAFT", "PENDING_SUPERVISOR_REVIEW", "RETURNED_FOR_CORRECTION", "PENDING_SUPERVISOR_REVIEW", "PENDING_SAFETY_REVIEW", "PENDING_ADMIN_APPROVAL", "APPROVED", "ACTIVE", "STOPPED",
            "PENDING_SAFETY_REVIEW", "PENDING_ADMIN_APPROVAL", "APPROVED", "ACTIVE", "CLOSED"], trail.Seen);
        trail.AssertAllKnown("return, stop and resume");
    }

    [Fact]
    public async Task Rejection_cancellation_and_stop_before_activation_also_stay_inside_the_lifecycle_model()
    {
        var rejected = await ReleasedTaskAsync();
        var rejectedId = await SubmittedAsync(rejected);
        var t1 = new Trail(() => StatusAsync(rejected.Admin, rejectedId)); await t1.Mark();
        Assert.Equal(HttpStatusCode.OK, (await rejected.Supervisor.PostJsonAsync($"/api/permits/{rejectedId}/decision", new { decision = "reject", comment = "Not a job for this permit type" })).StatusCode); await t1.Mark();
        Assert.Equal(["PENDING_SUPERVISOR_REVIEW", "REJECTED"], t1.Seen); t1.AssertAllKnown("rejection");

        var cancelled = await ReleasedTaskAsync();
        var cancelledId = await ApprovedAsync(cancelled);
        var t2 = new Trail(() => StatusAsync(cancelled.Admin, cancelledId)); await t2.Mark();
        Assert.Equal(HttpStatusCode.OK, (await cancelled.Admin.PostJsonAsync($"/api/permits/{cancelledId}/cancel", new { reason = "Job postponed" })).StatusCode); await t2.Mark();
        Assert.Equal(["APPROVED", "CANCELLED"], t2.Seen); t2.AssertAllKnown("cancellation");

        var early = await ReleasedTaskAsync();
        var earlyId = await SubmittedAndSupervisedAsync(early);
        var t3 = new Trail(() => StatusAsync(early.Admin, earlyId)); await t3.Mark();
        var stopped = await SafetyOk(await early.Safety.PostJsonAsync("/api/safety/stop-work", new { permit = earlyId, title = "Unsafe access", unsafeCondition = "Scaffold not inspected" })); await t3.Mark();
        await SafetyOk(await early.Safety.PostJsonAsync($"/api/safety/stop-work/{stopped.GetProperty("id").GetString()}/close", new { evidence = "Scaffold inspected and tagged" }));
        Assert.Equal(HttpStatusCode.OK, (await early.Worker.PostJsonAsync("/api/safety/resume/request", new { permit = earlyId, reason = "Scaffold inspected and tagged" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await early.Safety.PostJsonAsync("/api/safety/resume/decide", new { permit = earlyId, decision = "approve", evidence = "Inspection record seen" })).StatusCode); await t3.Mark();
        Assert.Equal(["PENDING_SAFETY_REVIEW", "STOPPED", "PENDING_SAFETY_REVIEW"], t3.Seen); t3.AssertAllKnown("stop before activation");
    }
}
