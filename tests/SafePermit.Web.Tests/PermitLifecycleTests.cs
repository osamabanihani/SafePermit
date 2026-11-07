using System.Reflection;
using SafePermit.Web.Permits;

namespace SafePermit.Web.Tests;

/// <summary>
/// The lifecycle model is data that describes today's (legacy) behaviour. These tests keep that description honest against the sets of statuses used elsewhere in the code, so the staged model of
/// docs/ptw-audit/d3 can be added beside it without anyone misreading what exists.
/// </summary>
public sealed class PermitLifecycleTests
{
    private static IEnumerable<string> Constants() => typeof(PermitStatus).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!);

    [Fact]
    public void The_model_lists_exactly_the_statuses_the_server_defines()
    {
        Assert.Equal(Constants().Order().ToArray(), PermitLifecycle.Statuses.Order().ToArray());
        Assert.Equal(12, PermitLifecycle.Statuses.Count);
    }

    [Fact]
    public void Terminal_states_lead_nowhere_every_other_state_leads_somewhere_and_everything_is_reachable_from_draft()
    {
        var edges = PermitLifecycle.LegacyTransitions;
        foreach (var status in PermitLifecycle.Statuses)
        {
            var outgoing = edges.Count(e => e.From == status);
            if (PermitLifecycle.Terminal.Contains(status)) Assert.True(outgoing == 0, status + " is terminal but has outgoing transitions");
            else Assert.True(outgoing > 0, status + " is a dead end");
        }
        var seen = new HashSet<string> { PermitStatus.Draft }; var queue = new Queue<string>(seen);
        while (queue.Count > 0) { var current = queue.Dequeue(); foreach (var (_, to) in edges.Where(e => e.From == current)) if (seen.Add(to)) queue.Enqueue(to); }
        Assert.Equal(PermitLifecycle.Statuses.Order().ToArray(), seen.Order().ToArray());
        Assert.All(edges, e => { Assert.Contains(e.From, PermitLifecycle.Statuses); Assert.Contains(e.To, PermitLifecycle.Statuses); Assert.NotEqual(e.From, e.To); });
    }

    [Fact]
    public void The_review_chain_follows_the_model_one_stage_at_a_time()
    {
        Assert.Equal(PermitLifecycle.ReviewStages.ToArray(), PermitStatus.Chain.Select(c => c.Status).ToArray());
        foreach (var (status, _, _, _, next) in PermitStatus.Chain)
        {
            Assert.True(PermitLifecycle.IsAllowed(status, next), $"{status} to {next}");
            Assert.True(PermitLifecycle.IsAllowed(status, PermitStatus.Returned)); Assert.True(PermitLifecycle.IsAllowed(status, PermitStatus.Rejected));
            Assert.False(PermitLifecycle.IsAllowed(status, PermitStatus.Active));               // no review stage jumps to active
        }
        Assert.False(PermitLifecycle.IsAllowed(PermitStatus.PendingAdmin, PermitStatus.Active)); // approval is not activation
        Assert.False(PermitLifecycle.IsAllowed(PermitStatus.Draft, PermitStatus.Approved));
        Assert.False(PermitLifecycle.IsAllowed(PermitStatus.Stopped, PermitStatus.Active));      // a stopped permit never goes straight back to active
        Assert.False(PermitLifecycle.IsAllowed(PermitStatus.Closed, PermitStatus.Active));
    }

    [Fact]
    public void The_status_sets_used_across_the_code_agree_with_the_model()
    {
        var toStopped = PermitLifecycle.LegacyTransitions.Where(e => e.To == PermitStatus.Stopped).Select(e => e.From).Order().ToArray();
        Assert.Equal(SafetyStatus.Stoppable.Order().ToArray(), toStopped);                         // where work can be stopped
        Assert.Equal(SafetyService.LiveStatuses.Order().ToArray(), toStopped);                     // live work for SIMOPS is the same set
        Assert.Equal(PermitLifecycle.Terminal.Order().ToArray(), SafetyStatus.Finished.Order().ToArray());
        Assert.All(PermitStatus.Finished, s => Assert.Contains(s, PermitLifecycle.Terminal));      // finished permits free the task
        var resumeTargets = PermitLifecycle.LegacyTransitions.Where(e => e.From == PermitStatus.Stopped && !PermitLifecycle.Terminal.Contains(e.To) && e.To != PermitStatus.Cancelled).Select(e => e.To);
        Assert.All(resumeTargets, t => Assert.Contains(t, SafetyStatus.Resumable));                // everything a resume can reach is resumable
        var expiring = PermitLifecycle.LegacyTransitions.Where(e => e.To == PermitStatus.Expired).Select(e => e.From).Order().ToArray();
        Assert.Equal(new[] { PermitStatus.Approved, PermitStatus.Active, PermitStatus.Stopped }.Order().ToArray(), expiring);   // what the expiry job touches
    }
}
