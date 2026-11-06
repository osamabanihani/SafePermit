using Microsoft.EntityFrameworkCore;
using SafePermit.Data;
using SafePermit.Data.Entities;

namespace SafePermit.Web.Permits;

public static class SafetyStatus
{
    public const string Pending = "PENDING", Verified = "VERIFIED", Released = "CLOSED";
    public const string CaseOpen = "OPEN", CaseClosed = "CLOSED";
    public const string ResumePending = "PENDING", ResumeApproved = "APPROVED", ResumeRejected = "REJECTED";
    /// <summary>Permit states in which work can still be stopped (a live permit; drafts, returned, finished and already stopped permits cannot).</summary>
    public static readonly string[] Stoppable = [PermitStatus.PendingSupervisor, PermitStatus.PendingSafety, PermitStatus.PendingAdmin, PermitStatus.Approved, PermitStatus.Active];
    /// <summary>Permit states a stopped permit may return to when resumption is approved.</summary>
    public static readonly string[] Resumable = [PermitStatus.PendingSupervisor, PermitStatus.PendingSafety, PermitStatus.PendingAdmin, PermitStatus.Approved, PermitStatus.Active, PermitStatus.Returned];
    public static readonly string[] Finished = [PermitStatus.Closed, PermitStatus.Rejected, PermitStatus.Cancelled, PermitStatus.Expired];
}

public sealed record SafetyReview(string PermitId, string PermitNumber, bool Eligible, IReadOnlyList<string> Blockers, int UnverifiedGates, int OpenStopWork, int IsolationsToVerify, bool IsolationMissing);

/// <summary>The safety records that can stop a permit: gates, isolations (LOTO) and stop-work cases, evaluated from the database for every approval, activation, resume and closure.</summary>
public sealed class SafetyService(SafePermitDbContext db)
{
    public const string Stopped = "Permit stopped — authorized resume required";
    public const string ResumePendingBlocker = "Pending resumption authorization";

    public async Task<SafetyReview> ReviewAsync(Permit permit, CancellationToken cancel)
    {
        var gates = await db.PermitSafetyGates.AsNoTracking().Where(g => g.PermitId == permit.Id).Select(g => g.Status).ToListAsync(cancel);
        var isolations = await db.PermitIsolations.AsNoTracking().Where(i => i.PermitId == permit.Id).Select(i => i.Status).ToListAsync(cancel);
        var openCases = await db.StopWorkCases.AsNoTracking().CountAsync(c => c.PermitId == permit.Id && c.Status != SafetyStatus.CaseClosed, cancel);
        var pendingResume = await db.PermitResumeRequests.AsNoTracking().AnyAsync(r => r.PermitId == permit.Id && r.Status == SafetyStatus.ResumePending, cancel);
        var lotoAnswered = await (from r in db.PermitChecklistResponses.AsNoTracking()
                                  join i in db.ChecklistTemplateItems on r.TemplateItemId equals i.Id
                                  where r.PermitId == permit.Id && i.Code == "loto" && r.YesNoNa == "YES"
                                  select r.Id).AnyAsync(cancel);
        // The supervisor stage is exempt: the Safety Officer records the isolation after it, so requiring it earlier would deadlock the chain.
        var lotoRequired = lotoAnswered && permit.Status is not (PermitStatus.PendingSupervisor or PermitStatus.Returned);
        var unverifiedGates = gates.Count(s => s != SafetyStatus.Verified);
        var toVerify = isolations.Count(s => s is not (SafetyStatus.Verified or SafetyStatus.Released));
        var missing = lotoRequired && isolations.Count == 0;
        var blockers = new List<string>();
        if (pendingResume) blockers.Add(ResumePendingBlocker);
        if (permit.Status == PermitStatus.Stopped) blockers.Add(Stopped);
        if (openCases > 0) blockers.Add("Active stop-work case");
        if (unverifiedGates > 0) blockers.Add("Unverified safety gates");
        if (toVerify > 0 || missing) blockers.Add("LOTO isolation verification required");
        return new SafetyReview(permit.Id, permit.PermitNumber, blockers.Count == 0, blockers, unverifiedGates, openCases, toVerify, missing);
    }

    /// <summary>What stops a permit from closing: an open stop-work case, or an isolation still applied (verified but not released).</summary>
    public async Task<string?> ClosureBlockerAsync(Permit permit, CancellationToken cancel)
    {
        if (await db.StopWorkCases.AnyAsync(c => c.PermitId == permit.Id && c.Status != SafetyStatus.CaseClosed, cancel))
            return "An open stop-work case is linked to this permit. Resolve it before closing the permit.";
        var applied = await db.PermitIsolations.AsNoTracking().Where(i => i.PermitId == permit.Id && i.Status == SafetyStatus.Verified).Select(i => i.Title).ToListAsync(cancel);
        return applied.Count == 0 ? null : "Isolation is still applied: " + string.Join(", ", applied) + ". The safety officer must release it before the permit can be closed.";
    }
}
