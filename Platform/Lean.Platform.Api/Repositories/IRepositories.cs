namespace QuantConnect.Lean.Platform.Api.Repositories;

using QuantConnect.Lean.Platform.Api.Jobs;
using QuantConnect.Lean.Platform.Api.Models;

public interface IUserRepository
{
    Task<User?> GetByEmailAsync(string email, CancellationToken ct = default);
    Task<User?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task AddAsync(User user, CancellationToken ct = default);
    Task UpdateAsync(User user, CancellationToken ct = default);
}

public interface IWorkspaceRepository
{
    Task<Workspace?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<Workspace?> GetBySlugAsync(string slug, CancellationToken ct = default);
    Task AddAsync(Workspace workspace, CancellationToken ct = default);
}

public interface IApiKeyRepository
{
    Task<ApiKey?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<List<ApiKey>> GetByUserAsync(Guid userId, CancellationToken ct = default);
    Task AddAsync(ApiKey apiKey, CancellationToken ct = default);
    Task UpdateAsync(ApiKey apiKey, CancellationToken ct = default);
}

public interface IJobRepository
{
    Task<LeanJob?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<List<LeanJob>> GetByUserAsync(Guid userId, CancellationToken ct = default);
    Task AddAsync(LeanJob job, CancellationToken ct = default);
    Task UpdateAsync(LeanJob job, CancellationToken ct = default);
}

public interface IJobLogRepository
{
    Task AddAsync(JobLog log, CancellationToken ct = default);
    Task<List<JobLog>> GetByJobAsync(Guid jobId, CancellationToken ct = default);
}
