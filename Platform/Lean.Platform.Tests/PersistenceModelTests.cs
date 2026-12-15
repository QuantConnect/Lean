namespace QuantConnect.Lean.Platform.Tests;

using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using QuantConnect.Lean.Platform.Api.Data;
using QuantConnect.Lean.Platform.Api.Jobs;

[TestFixture]
public sealed class PersistenceModelTests
{
    private static AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=lean_platform_model_test;Username=postgres;Password=postgres")
            .Options;
        return new AppDbContext(options);
    }

    [Test]
    public void Model_MapsAllPlatformEntitiesToExpectedTables()
    {
        using var db = CreateContext();

        Assert.That(db.Model.FindEntityType(typeof(QuantConnect.Lean.Platform.Api.Models.User))?.GetTableName(), Is.EqualTo("users"));
        Assert.That(db.Model.FindEntityType(typeof(QuantConnect.Lean.Platform.Api.Models.Workspace))?.GetTableName(), Is.EqualTo("workspaces"));
        Assert.That(db.Model.FindEntityType(typeof(QuantConnect.Lean.Platform.Api.Models.ApiKey))?.GetTableName(), Is.EqualTo("api_keys"));
        Assert.That(db.Model.FindEntityType(typeof(LeanJob))?.GetTableName(), Is.EqualTo("lean_jobs"));
        Assert.That(db.Model.FindEntityType(typeof(JobLog))?.GetTableName(), Is.EqualTo("job_logs"));
    }

    [Test]
    public void BacktestResult_IsPersistedAsPostgresJsonb()
    {
        using var db = CreateContext();
        var job = db.Model.FindEntityType(typeof(LeanJob))!;
        Assert.That(job.FindProperty(nameof(LeanJob.ResultJson))?.GetColumnType(), Is.EqualTo("jsonb"));
        Assert.That(job.FindProperty(nameof(LeanJob.Result)), Is.Null);
    }

    [Test]
    public void JobLogs_AreCascadeDeletedWithTheirJob()
    {
        using var db = CreateContext();
        var log = db.Model.FindEntityType(typeof(JobLog))!;
        var foreignKey = log.GetForeignKeys().Single();
        Assert.That(foreignKey.DeleteBehavior, Is.EqualTo(DeleteBehavior.Cascade));
    }

    [Test]
    public void Jobs_AreIndexedByTenantAndCreationTime()
    {
        using var db = CreateContext();
        var job = db.Model.FindEntityType(typeof(LeanJob))!;
        Assert.That(job.GetIndexes().Any(index =>
            index.Properties.Select(property => property.Name).SequenceEqual(new[] { nameof(LeanJob.UserId), nameof(LeanJob.CreatedAt) })), Is.True);
        Assert.That(job.GetIndexes().Any(index =>
            index.Properties.Select(property => property.Name).SequenceEqual(new[] { nameof(LeanJob.WorkspaceId), nameof(LeanJob.CreatedAt) })), Is.True);
    }
}
