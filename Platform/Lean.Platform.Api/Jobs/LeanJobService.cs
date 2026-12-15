namespace QuantConnect.Lean.Platform.Api.Jobs;

using QuantConnect.Lean.Platform.Api.Repositories;

using Microsoft.Extensions.Logging;

using System.Threading;
using System.Threading.Tasks;

public interface IJobRunner
{
    Task<JobExecutionResult> RunAsync(LeanJob job, CancellationToken cancellationToken = default);
}

public interface IJobService
{
    Task<LeanJob> SubmitAsync(Guid userId, Guid workspaceId, SubmitRequest request, CancellationToken ct = default);
    Task<LeanJob?> GetAsync(Guid jobId, Guid userId, CancellationToken ct = default);
    Task<List<LeanJob>> ListAsync(Guid userId, CancellationToken ct = default);
    Task CancelAsync(Guid jobId, Guid userId, CancellationToken ct = default);
    Task<List<JobLog>> GetLogsAsync(Guid jobId, Guid userId, CancellationToken ct = default);
}

public sealed class SubmitRequest
{
    public string AlgorithmName { get; set; } = string.Empty;
    public string AlgorithmLanguage { get; set; } = "C#";
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public decimal InitialCapital { get; set; } = 100000m;
    public string BrokerageModel { get; set; } = "paper";
}

public sealed class LeanJobService : IJobService
{
    private readonly IJobRunner _runner;
    private readonly IJobRepository _jobs;
    private readonly IJobLogRepository _jobLogs;
    private readonly ILogger _logger;

    public LeanJobService(IJobRunner runner, IJobRepository jobs, IJobLogRepository jobLogs, ILogger logger)
    {
        _runner = runner;
        _jobs = jobs;
        _jobLogs = jobLogs;
        _logger = logger;
    }

    public async Task<LeanJob> SubmitAsync(Guid userId, Guid workspaceId, SubmitRequest request, CancellationToken ct = default)
    {
        if (request.EndDate <= request.StartDate)
            throw new ArgumentException("end date must be after start date");
        if (request.InitialCapital <= 0)
            throw new ArgumentException("initial capital must be positive");

        var job = new LeanJob
        {
            UserId = userId,
            WorkspaceId = workspaceId,
            Type = JobType.Backtest,
            AlgorithmName = request.AlgorithmName,
            AlgorithmLanguage = request.AlgorithmLanguage,
            StartDate = request.StartDate,
            EndDate = request.EndDate,
            InitialCapital = request.InitialCapital,
            BrokerageModel = request.BrokerageModel,
            Status = JobStatus.Queued
        };
        await _jobs.AddAsync(job, ct);

        await _jobLogs.AddAsync(new JobLog
        {
            JobId = job.Id,
            Message = $"Backtest job queued: {request.AlgorithmName} ({request.StartDate:yyyy-MM-dd} to {request.EndDate:yyyy-MM-dd})",
            Level = "Info"
        }, ct);

        // Fire-and-forget execution; progress is polled via GetAsync/GetLogsAsync.
        _ = ExecuteAsync(job, ct);

        return job;
    }

    public async Task<LeanJob?> GetAsync(Guid jobId, Guid userId, CancellationToken ct = default)
    {
        var job = await _jobs.GetByIdAsync(jobId, ct);
        if (job is null || job.UserId != userId) return null;
        return job;
    }

    public async Task<List<LeanJob>> ListAsync(Guid userId, CancellationToken ct = default)
        => await _jobs.GetByUserAsync(userId, ct);

    public async Task CancelAsync(Guid jobId, Guid userId, CancellationToken ct = default)
    {
        var job = await _jobs.GetByIdAsync(jobId, ct);
        if (job is null || job.UserId != userId) throw new KeyNotFoundException("job not found");
        if (job.Status is JobStatus.Completed or JobStatus.Failed or JobStatus.Cancelled)
            throw new InvalidOperationException($"job cannot be cancelled in state {job.Status}");
        job.Status = JobStatus.Cancelled;
        job.CompletedAt = DateTimeOffset.UtcNow;
        await _jobs.UpdateAsync(job, ct);
        await _jobLogs.AddAsync(new JobLog { JobId = job.Id, Message = "Backtest cancelled by user.", Level = "Info" }, ct);
    }

    public async Task<List<JobLog>> GetLogsAsync(Guid jobId, Guid userId, CancellationToken ct = default)
    {
        var job = await _jobs.GetByIdAsync(jobId, ct);
        if (job is null || job.UserId != userId) throw new KeyNotFoundException("job not found");
        return await _jobLogs.GetByJobAsync(jobId, ct);
    }

    private async Task ExecuteAsync(LeanJob job, CancellationToken ct)
    {
        try
        {
            job.Status = JobStatus.Running;
            job.StartedAt = DateTimeOffset.UtcNow;
            await _jobs.UpdateAsync(job, ct);
            await _jobLogs.AddAsync(new JobLog { JobId = job.Id, Message = "Backtest execution started.", Level = "Info" }, ct);

            var result = await _runner.RunAsync(job, ct);

            job.Status = result.Status;
            job.CompletedAt = DateTimeOffset.UtcNow;
            if (result.Result is not null) job.Result = result.Result;
            if (!string.IsNullOrEmpty(result.ErrorMessage)) job.ErrorMessage = result.ErrorMessage;

            foreach (var log in result.Logs)
            {
                log.JobId = job.Id;
                await _jobLogs.AddAsync(log, ct);
            }

            await _jobLogs.AddAsync(new JobLog
            {
                JobId = job.Id,
                Message = $"Backtest finished with status {job.Status}.{(!string.IsNullOrEmpty(job.ErrorMessage) ? $" Error: {job.ErrorMessage}" : string.Empty)}",
                Level = job.Status == JobStatus.Failed ? "Error" : "Info"
            }, ct);

            await _jobs.UpdateAsync(job, ct);
        }
        catch (OperationCanceledException)
        {
            job.Status = JobStatus.Cancelled;
            job.CompletedAt = DateTimeOffset.UtcNow;
            await _jobs.UpdateAsync(job, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Backtest job {JobId} failed", job.Id);
            job.Status = JobStatus.Failed;
            job.ErrorMessage = ex.Message;
            job.CompletedAt = DateTimeOffset.UtcNow;
            await _jobs.UpdateAsync(job, ct);
            await _jobLogs.AddAsync(new JobLog { JobId = job.Id, Message = $"Backtest failed: {ex.Message}", Level = "Error" }, ct);
        }
    }
}
