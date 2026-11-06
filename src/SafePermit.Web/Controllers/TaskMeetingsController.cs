using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SafePermit.Data;
using SafePermit.Data.Entities;
using SafePermit.Data.ReferenceData;
using SafePermit.Web.Security;

namespace SafePermit.Web.Controllers;

public sealed record MeetingResult(string MeetingId, string JoinUrl);

/// <summary>Creates and removes video meetings. Credentials stay in server configuration; the host start link is never kept.</summary>
public interface IMeetingGateway
{
    bool Configured { get; }
    Task<MeetingResult> CreateAsync(string topic, DateTime startsAtUtc, int durationMinutes, CancellationToken cancel);
    Task DeleteAsync(string meetingId, CancellationToken cancel);
}

/// <summary>Zoom with a Server-to-Server OAuth app: Zoom:AccountId, Zoom:ClientId and Zoom:ClientSecret (server configuration or user-secrets only).</summary>
public sealed class ZoomGateway(HttpClient http, IConfiguration configuration) : IMeetingGateway
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static string? _token; private static DateTime _tokenUntil;

    public bool Configured => !string.IsNullOrEmpty(configuration["Zoom:AccountId"]) && !string.IsNullOrEmpty(configuration["Zoom:ClientId"]) && !string.IsNullOrEmpty(configuration["Zoom:ClientSecret"]);
    private string Api => (configuration["Zoom:ApiBase"] ?? "https://api.zoom.us/v2").TrimEnd('/');
    private string OAuth => (configuration["Zoom:OAuthBase"] ?? "https://zoom.us").TrimEnd('/');

    private async Task<string> TokenAsync(CancellationToken cancel)
    {
        await Gate.WaitAsync(cancel);
        try
        {
            if (_token is not null && _tokenUntil > DateTime.UtcNow.AddMinutes(1)) return _token;
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{OAuth}/oauth/token?grant_type=account_credentials&account_id={Uri.EscapeDataString(configuration["Zoom:AccountId"]!)}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(configuration["Zoom:ClientId"] + ":" + configuration["Zoom:ClientSecret"])));
            using var response = await http.SendAsync(request, cancel);
            if (!response.IsSuccessStatusCode) throw new MeetingProviderException();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
            _token = json.RootElement.GetProperty("access_token").GetString();
            _tokenUntil = DateTime.UtcNow.AddSeconds(json.RootElement.TryGetProperty("expires_in", out var s) ? s.GetInt32() : 3000);
            return _token ?? throw new MeetingProviderException();
        }
        finally { Gate.Release(); }
    }

    public async Task<MeetingResult> CreateAsync(string topic, DateTime startsAtUtc, int durationMinutes, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Api}/users/{Uri.EscapeDataString(configuration["Zoom:UserId"] ?? "me")}/meetings")
        {
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                topic, type = 2, start_time = startsAtUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), duration = durationMinutes, timezone = "UTC",
                settings = new { join_before_host = false, waiting_room = true, host_video = true, participant_video = false },
            }), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(cancel));
        using var response = await http.SendAsync(request, cancel);
        if (!response.IsSuccessStatusCode) throw new MeetingProviderException();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
        var id = json.RootElement.GetProperty("id").GetRawText().Trim('"');
        var url = json.RootElement.GetProperty("join_url").GetString();
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || id.Length > 40 || url.Length > 500) throw new MeetingProviderException();
        return new MeetingResult(id, url);
    }

    public async Task DeleteAsync(string meetingId, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"{Api}/meetings/{Uri.EscapeDataString(meetingId)}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(cancel));
        using var response = await http.SendAsync(request, cancel);
        if (!response.IsSuccessStatusCode && (int)response.StatusCode != 404) throw new MeetingProviderException();
    }
}

public sealed class MeetingProviderException : Exception;
public sealed record MeetingRequest(string? Topic, DateTime StartAt, int DurationMinutes);

/// <summary>One meeting per released task, created by the supervisor who owns the task; the supervisor and the workers named on the task see the join link.</summary>
[ApiController]
[Route("api/tasks/{taskId}/meeting")]
[AutoValidateAntiforgeryToken]
[Authorize(Policy = Policies.AnyRole)]
public sealed class TaskMeetingsController(SafePermitDbContext db, IMeetingGateway gateway, AuditWriter audit) : ControllerBase
{
    private string UserId => User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value;
    private static object View(TaskMeeting m) => new { topic = m.Topic, startAt = DateTime.SpecifyKind(m.StartsAt, DateTimeKind.Utc), durationMinutes = m.DurationMinutes, joinUrl = m.JoinUrl };

    private async Task<WorkTask?> VisibleTaskAsync(string taskId, CancellationToken cancel)
    {
        var task = await db.Tasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == taskId, cancel);
        if (task is null) return null;
        if (task.SupervisorId == UserId) return task;
        return task.Stage == "RELEASED" && await db.TaskWorkers.AnyAsync(w => w.TaskId == taskId && w.WorkerId == UserId, cancel) ? task : null;
    }

    [HttpGet]
    public async Task<IActionResult> Get(string taskId, CancellationToken cancel)
    {
        if (await VisibleTaskAsync(taskId, cancel) is null) return NotFound(new ErrorResponse("TASK_NOT_FOUND", "No such task."));
        var meeting = await db.TaskMeetings.AsNoTracking().SingleOrDefaultAsync(m => m.TaskId == taskId, cancel);
        return meeting is null ? NotFound(new ErrorResponse("MEETING_NOT_FOUND", "This task has no meeting.")) : Ok(View(meeting));
    }

    [HttpPost]
    public async Task<IActionResult> Create(string taskId, [FromBody] MeetingRequest request, CancellationToken cancel)
    {
        var task = await db.Tasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == taskId, cancel);
        if (task is null || task.SupervisorId != UserId) return NotFound(new ErrorResponse("TASK_NOT_FOUND", "No such task of yours."));
        if (task.Stage != "RELEASED") return Conflict(new ErrorResponse("TASK_NOT_RELEASED", "A meeting can be created once the task is released."));
        if (!gateway.Configured) return StatusCode(StatusCodes.Status503ServiceUnavailable, new ErrorResponse("MEETINGS_NOT_CONFIGURED", "Video meetings are not configured."));
        var start = request.StartAt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(request.StartAt, DateTimeKind.Utc) : request.StartAt.ToUniversalTime();
        var topic = string.IsNullOrWhiteSpace(request.Topic) ? task.Title : request.Topic.Trim();
        if (topic.Length > 200 || request.DurationMinutes is < 15 or > 240 || start < DateTime.UtcNow.AddMinutes(-5) || start > task.PlannedEndAt)
            return BadRequest(new ErrorResponse("INVALID_MEETING", "Choose a start time between now and the end of the task, a duration of 15 to 240 minutes, and a topic of up to 200 characters."));
        if (await db.TaskMeetings.AnyAsync(m => m.TaskId == taskId, cancel)) return Conflict(new ErrorResponse("MEETING_EXISTS", "This task already has a meeting."));
        MeetingResult created;
        try { created = await gateway.CreateAsync(topic, start, request.DurationMinutes, cancel); }
        catch (MeetingProviderException) { return StatusCode(StatusCodes.Status502BadGateway, new ErrorResponse("MEETING_PROVIDER_ERROR", "The meeting could not be created. Nothing was saved. Try again later.")); }
        var meeting = new TaskMeeting { TaskId = taskId, ProviderMeetingId = created.MeetingId, Topic = topic, StartsAt = start, DurationMinutes = request.DurationMinutes, JoinUrl = created.JoinUrl, CreatedById = UserId };
        db.TaskMeetings.Add(meeting);
        audit.Add("TASK_MEETING_CREATED", UserId, "task", taskId);
        try { await db.SaveChangesAsync(cancel); }
        catch (DbUpdateException)
        {
            // Two creations raced: the unique index kept one row. Remove the extra meeting at the provider.
            try { await gateway.DeleteAsync(created.MeetingId, cancel); } catch (MeetingProviderException) { /* best effort */ }
            return Conflict(new ErrorResponse("MEETING_EXISTS", "This task already has a meeting."));
        }
        return Created($"/api/tasks/{taskId}/meeting", View(meeting));
    }

    [HttpDelete]
    public async Task<IActionResult> Delete(string taskId, CancellationToken cancel)
    {
        var task = await db.Tasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == taskId, cancel);
        if (task is null || task.SupervisorId != UserId) return NotFound(new ErrorResponse("TASK_NOT_FOUND", "No such task of yours."));
        var meeting = await db.TaskMeetings.SingleOrDefaultAsync(m => m.TaskId == taskId, cancel);
        if (meeting is null) return NotFound(new ErrorResponse("MEETING_NOT_FOUND", "This task has no meeting."));
        try { await gateway.DeleteAsync(meeting.ProviderMeetingId, cancel); }
        catch (MeetingProviderException) { return StatusCode(StatusCodes.Status502BadGateway, new ErrorResponse("MEETING_PROVIDER_ERROR", "The meeting could not be cancelled. Try again later.")); }
        db.TaskMeetings.Remove(meeting);
        audit.Add("TASK_MEETING_REMOVED", UserId, "task", taskId);
        await db.SaveChangesAsync(cancel);
        return NoContent();
    }
}
