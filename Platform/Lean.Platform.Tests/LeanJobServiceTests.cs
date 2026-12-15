using Microsoft.Extensions.Logging;
using NUnit.Framework;
using QuantConnect.Lean.Platform.Api.Jobs;
using QuantConnect.Lean.Platform.Api.Repositories;

namespace QuantConnect.Lean.Platform.Tests;

public sealed class FakeJobRunner : IJobRunner
{
    public JobExecutionResult ResultToReturn { get; set; } = new() { Status = JobStatus.Completed };
    public List<LeanJob> RunCalls { get; } = new();

    public Task<JobExecutionResult> RunAsync(LeanJob job, CancellationToken cancellationToken = default)
    {
        RunCalls.Add(job);
        return Task.FromResult(ResultToReturn);
    }
}

[TestFixture]
public sealed class LeanJobServiceTests
{
    private static IJobService CreateService(FakeJobRunner runner, IJobRepository jobs, IJobLogRepository jobLogs)
        => new LeanJobService(runner, jobs, jobLogs, new TestLogger());

    private sealed class TestLogger : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null!;
        public bool IsEnabled(LogLevel logLevel) => false;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) { }
    }

    [Test]
    public async Task Submit_CreatesQueuedJobAndRunsIt()
    {
        var runner = new FakeJobRunner();
        var jobs = new InMemoryJobRepository();
        var jobLogs = new InMemoryJobLogRepository();
        var service = CreateService(runner, jobs, jobLogs);

        var job = await service.SubmitAsync(Guid.NewGuid(), Guid.NewGuid(), new SubmitRequest
        {
            AlgorithmName = "My Algo",
            StartDate = new DateTime(2024, 1, 1),
            EndDate = new DateTime(2024, 1, 31),
            InitialCapital = 50000m
        }, CancellationToken.None);

        Assert.That(job.Status, Is.EqualTo(JobStatus.Completed));
        Assert.That(runner.RunCalls, Has.Count.EqualTo(1));
        Assert.That(runner.RunCalls[0].Id, Is.EqualTo(job.Id));
        Assert.That(runner.RunCalls[0].InitialCapital, Is.EqualTo(50000m));
        var stored = await jobs.GetByIdAsync(job.Id);
        Assert.That(stored, Is.Not.Null);
        Assert.That(stored.Status, Is.EqualTo(JobStatus.Completed));
    }

    [Test]
    public async Task Submit_RejectsInvalidDateRange()
    {
        var service = CreateService(new FakeJobRunner(), new InMemoryJobRepository(), new InMemoryJobLogRepository());
        Assert.ThrowsAsync<ArgumentException>(() => service.SubmitAsync(Guid.NewGuid(), Guid.NewGuid(), new SubmitRequest
        {
            AlgorithmName = "Algo",
            StartDate = new DateTime(2024, 2, 1),
            EndDate = new DateTime(2024, 1, 1)
        }, CancellationToken.None));
    }

    [Test]
    public async Task RunnerFailure_MarksJobFailed()
    {
        var runner = new FakeJobRunner { ResultToReturn = new JobExecutionResult { Status = JobStatus.Failed, ErrorMessage = "boom" } };
        var jobs = new InMemoryJobRepository();
        var service = CreateService(runner, jobs, new InMemoryJobLogRepository());

        var job = await service.SubmitAsync(Guid.NewGuid(), Guid.NewGuid(), new SubmitRequest
        {
            AlgorithmName = "Algo",
            StartDate = new DateTime(2024, 1, 1),
            EndDate = new DateTime(2024, 1, 31)
        }, CancellationToken.None);

        Assert.That(job.Status, Is.EqualTo(JobStatus.Failed));
        Assert.That(job.ErrorMessage, Is.EqualTo("boom"));
    }

    [Test]
    public async Task Get_ReturnsNullForOtherUsersJob()
    {
        var service = CreateService(new FakeJobRunner(), new InMemoryJobRepository(), new InMemoryJobLogRepository());
        var job = await service.SubmitAsync(Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.NewGuid(), new SubmitRequest
        {
            AlgorithmName = "Algo",
            StartDate = new DateTime(2024, 1, 1),
            EndDate = new DateTime(2024, 1, 31)
        }, CancellationToken.None);

        var result = await service.GetAsync(job.Id, Guid.Parse("22222222-2222-2222-2222-222222222222"));
        Assert.That(result, Is.Null);
    }

    [Test]
    public async Task Cancel_MarksJobCancelled()
    {
        var runner = new FakeJobRunner { ResultToReturn = new JobExecutionResult { Status = JobStatus.Running } };
        var jobs = new InMemoryJobRepository();
        var service = CreateService(runner, jobs, new InMemoryJobLogRepository());

        var job = await service.SubmitAsync(Guid.NewGuid(), Guid.NewGuid(), new SubmitRequest
        {
            AlgorithmName = "Algo",
            StartDate = new DateTime(2024, 1, 1),
            EndDate = new DateTime(2024, 1, 31)
        }, CancellationToken.None);

        // Manually set to running since the fake runner returns running (ExecuteAsync awaits runner).
        job.Status = JobStatus.Running;
        await jobs.UpdateAsync(job);

        await service.CancelAsync(job.Id, job.UserId);
        var cancelled = await jobs.GetByIdAsync(job.Id);
        Assert.That(cancelled.Status, Is.EqualTo(JobStatus.Cancelled));
    }

    private sealed class InMemoryJobRepository : IJobRepository
    {
        private readonly List<LeanJob> _jobs = new();
        public Task<LeanJob?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(_jobs.FirstOrDefault(j => j.Id == id));
        public Task<List<LeanJob>> GetByUserAsync(Guid userId, CancellationToken ct = default)
            => Task.FromResult(_jobs.Where(j => j.UserId == userId).ToList());
        public Task AddAsync(LeanJob job, CancellationToken ct = default)
        {
            _jobs.Add(job);
            return Task.CompletedTask;
        }
        public Task UpdateAsync(LeanJob job, CancellationToken ct = default)
        {
            var idx = _jobs.FindIndex(j => j.Id == job.Id);
            if (idx >= 0) _jobs[idx] = job;
            return Task.CompletedTask;
        }
    }

    private sealed class InMemoryJobLogRepository : IJobLogRepository
    {
        private readonly List<JobLog> _logs = new();
        public Task AddAsync(JobLog log, CancellationToken ct = default)
        {
            _logs.Add(log);
            return Task.CompletedTask;
        }
        public Task<List<JobLog>> GetByJobAsync(Guid jobId, CancellationToken ct = default)
            => Task.FromResult(_logs.Where(l => l.JobId == jobId).ToList());
    }
}
