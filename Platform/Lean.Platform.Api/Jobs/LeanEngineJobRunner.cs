namespace QuantConnect.Lean.Platform.Api.Jobs;

using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

/// <summary>
/// Default LEAN engine job runner.
///
/// Attempts to execute a backtest by shelling out to the LEAN launcher process.
/// When no engine path is configured, the runner reports a clear failure rather
/// than fabricating a result. This is the integration point for real engine
/// execution; data-feed and brokerage wiring is completed in later milestones.
/// </summary>
public sealed class LeanEngineJobRunner : IJobRunner
{
    private readonly string? _enginePath;
    private readonly ILogger<LeanEngineJobRunner> _logger;

    public LeanEngineJobRunner(IConfiguration configuration, ILogger<LeanEngineJobRunner> logger)
    {
        _enginePath = configuration["Lean:EnginePath"];
        _logger = logger;
    }

    public async Task<JobExecutionResult> RunAsync(LeanJob job, CancellationToken cancellationToken = default)
    {
        var logs = new List<JobLog>
        {
            new() { Message = $"Preparing LEAN backtest for {job.AlgorithmName}", Level = "Info" }
        };

        if (string.IsNullOrEmpty(_enginePath))
        {
            _logger.LogWarning("Lean:EnginePath is not configured; backtest execution is unavailable.");
            return new JobExecutionResult
            {
                Status = JobStatus.Failed,
                Logs = logs,
                ErrorMessage = "LEAN engine runner is not configured. Set Lean:EnginePath to the LEAN launcher entry point."
            };
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = _enginePath,
                Arguments = $"--job-id {job.Id} --algorithm {job.AlgorithmName} --start {job.StartDate:yyyy-MM-dd} --end {job.EndDate:yyyy-MM-dd} --capital {job.InitialCapital}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var process = Process.Start(psi);
            if (process is null)
            {
                return new JobExecutionResult { Status = JobStatus.Failed, Logs = logs, ErrorMessage = "Failed to start LEAN engine process." };
            }

            var output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errors = await process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);

            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                logs.Add(new() { Message = line, Level = "Info" });
            foreach (var line in errors.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                logs.Add(new() { Message = line, Level = "Error" });

            return process.ExitCode == 0
                ? new JobExecutionResult { Status = JobStatus.Completed, Logs = logs }
                : new JobExecutionResult { Status = JobStatus.Failed, Logs = logs, ErrorMessage = errors };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "LEAN engine execution failed for job {JobId}", job.Id);
            return new JobExecutionResult { Status = JobStatus.Failed, Logs = logs, ErrorMessage = ex.Message };
        }
    }
}
