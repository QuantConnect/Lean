namespace QuantConnect.Lean.Platform.Api.Repositories;

using Microsoft.EntityFrameworkCore;
using QuantConnect.Lean.Platform.Api.Data;
using QuantConnect.Lean.Platform.Api.Jobs;
using QuantConnect.Lean.Platform.Api.Models;

public sealed class EfUserRepository : IUserRepository
{
    private readonly AppDbContext _db;
    public EfUserRepository(AppDbContext db) => _db = db;

    public Task<User?> GetByEmailAsync(string email, CancellationToken ct = default)
        => _db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);

    public Task<User?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => _db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);

    public Task AddAsync(User user, CancellationToken ct = default)
    {
        _db.Users.Add(user);
        return _db.SaveChangesAsync(ct);
    }

    public Task UpdateAsync(User user, CancellationToken ct = default)
    {
        _db.Users.Update(user);
        return _db.SaveChangesAsync(ct);
    }
}

public sealed class EfWorkspaceRepository : IWorkspaceRepository
{
    private readonly AppDbContext _db;
    public EfWorkspaceRepository(AppDbContext db) => _db = db;

    public Task<Workspace?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => _db.Workspaces.FirstOrDefaultAsync(w => w.Id == id, ct);

    public Task<Workspace?> GetBySlugAsync(string slug, CancellationToken ct = default)
        => _db.Workspaces.FirstOrDefaultAsync(w => w.Slug == slug, ct);

    public Task AddAsync(Workspace workspace, CancellationToken ct = default)
    {
        _db.Workspaces.Add(workspace);
        return _db.SaveChangesAsync(ct);
    }
}

public sealed class EfApiKeyRepository : IApiKeyRepository
{
    private readonly AppDbContext _db;
    public EfApiKeyRepository(AppDbContext db) => _db = db;

    public Task<ApiKey?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => _db.ApiKeys.FirstOrDefaultAsync(k => k.Id == id, ct);

    public Task<List<ApiKey>> GetByUserAsync(Guid userId, CancellationToken ct = default)
        => _db.ApiKeys.Where(k => k.UserId == userId && !k.Revoked).ToListAsync(ct);

    public Task AddAsync(ApiKey apiKey, CancellationToken ct = default)
    {
        _db.ApiKeys.Add(apiKey);
        return _db.SaveChangesAsync(ct);
    }

    public Task UpdateAsync(ApiKey apiKey, CancellationToken ct = default)
    {
        _db.ApiKeys.Update(apiKey);
        return _db.SaveChangesAsync(ct);
    }
}

public sealed class EfJobRepository : IJobRepository
{
    private readonly AppDbContext _db;
    public EfJobRepository(AppDbContext db) => _db = db;

    public Task<LeanJob?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => _db.Jobs.FirstOrDefaultAsync(j => j.Id == id, ct);

    public Task<List<LeanJob>> GetByUserAsync(Guid userId, CancellationToken ct = default)
        => _db.Jobs.Where(j => j.UserId == userId).OrderByDescending(j => j.CreatedAt).ToListAsync(ct);

    public Task AddAsync(LeanJob job, CancellationToken ct = default)
    {
        _db.Jobs.Add(job);
        return _db.SaveChangesAsync(ct);
    }

    public Task UpdateAsync(LeanJob job, CancellationToken ct = default)
    {
        _db.Jobs.Update(job);
        return _db.SaveChangesAsync(ct);
    }
}

public sealed class EfJobLogRepository : IJobLogRepository
{
    private readonly AppDbContext _db;
    public EfJobLogRepository(AppDbContext db) => _db = db;

    public Task AddAsync(JobLog log, CancellationToken ct = default)
    {
        _db.JobLogs.Add(log);
        return _db.SaveChangesAsync(ct);
    }

    public Task<List<JobLog>> GetByJobAsync(Guid jobId, CancellationToken ct = default)
        => _db.JobLogs.Where(l => l.JobId == jobId).OrderBy(l => l.Timestamp).ToListAsync(ct);
}
