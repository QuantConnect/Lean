namespace QuantConnect.Lean.Platform.Api.Controllers;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using QuantConnect.Lean.Platform.Api.Jobs;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

[ApiController]
[Route("api/jobs")]
[Authorize(AuthenticationSchemes = Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerDefaults.AuthenticationScheme)]
public sealed class JobsController : ControllerBase
{
    private readonly IJobService _jobs;

    public JobsController(IJobService jobs) => _jobs = jobs;

    private Guid CurrentUserId()
    {
        var sub = User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                  ?? User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
        if (string.IsNullOrEmpty(sub) || !Guid.TryParse(sub, out var id))
            throw new UnauthorizedAccessException("not authenticated");
        return id;
    }

    [HttpPost]
    public async Task<IActionResult> Submit([FromBody] SubmitRequest request, CancellationToken ct)
    {
        var userId = CurrentUserId();
        var workspaceIdClaim = User.FindFirst("workspace_id")?.Value;
        if (string.IsNullOrEmpty(workspaceIdClaim) || !Guid.TryParse(workspaceIdClaim, out var workspaceId))
            return BadRequest(new { error = "workspace not found in token" });

        var job = await _jobs.SubmitAsync(userId, workspaceId, request, ct);
        return AcceptedAtAction(nameof(Get), new { id = job.Id }, new { job.Id, job.Status });
    }

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var userId = CurrentUserId();
        var jobs = await _jobs.ListAsync(userId, ct);
        return Ok(jobs.Select(j => new { j.Id, j.Type, j.AlgorithmName, j.Status, j.CreatedAt, j.CompletedAt, j.ErrorMessage }));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var userId = CurrentUserId();
        var job = await _jobs.GetAsync(id, userId, ct);
        if (job is null) return NotFound(new { error = "job not found" });
        return Ok(new
        {
            job.Id, job.Type, job.AlgorithmName, job.Status, job.StartDate, job.EndDate,
            job.InitialCapital, job.BrokerageModel, job.CreatedAt, job.StartedAt, job.CompletedAt,
            job.ErrorMessage, Result = job.Result
        });
    }

    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct)
    {
        var userId = CurrentUserId();
        try
        {
            await _jobs.CancelAsync(id, userId, ct);
            return NoContent();
        }
        catch (KeyNotFoundException) { return NotFound(new { error = "job not found" }); }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
    }

    [HttpGet("{id:guid}/logs")]
    public async Task<IActionResult> Logs(Guid id, CancellationToken ct)
    {
        var userId = CurrentUserId();
        try
        {
            var logs = await _jobs.GetLogsAsync(id, userId, ct);
            return Ok(logs.Select(l => new { l.Id, l.Message, l.Level, l.Timestamp }));
        }
        catch (KeyNotFoundException) { return NotFound(new { error = "job not found" }); }
    }
}
