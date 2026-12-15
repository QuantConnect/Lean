namespace QuantConnect.Lean.Platform.Api.Data;

using Microsoft.EntityFrameworkCore;
using QuantConnect.Lean.Platform.Api.Jobs;
using QuantConnect.Lean.Platform.Api.Models;

public sealed class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<User> Users => Set<User>();
    public DbSet<Workspace> Workspaces => Set<Workspace>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<LeanJob> Jobs => Set<LeanJob>();
    public DbSet<JobLog> JobLogs => Set<JobLog>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("users");
            entity.HasKey(u => u.Id);
            entity.Property(u => u.Email).HasMaxLength(320).IsRequired();
            entity.Property(u => u.PasswordHash).IsRequired();
            entity.Property(u => u.Role).HasConversion<string>().HasMaxLength(16);
            entity.HasIndex(u => u.Email).IsUnique();
        });

        modelBuilder.Entity<Workspace>(entity =>
        {
            entity.ToTable("workspaces");
            entity.HasKey(w => w.Id);
            entity.Property(w => w.Name).HasMaxLength(160).IsRequired();
            entity.Property(w => w.Slug).HasMaxLength(80).IsRequired();
            entity.HasIndex(w => w.Slug).IsUnique();
            entity.HasIndex(w => w.OwnerId);
            entity.HasOne(w => w.Owner)
                .WithMany()
                .HasForeignKey(w => w.OwnerId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ApiKey>(entity =>
        {
            entity.ToTable("api_keys");
            entity.HasKey(k => k.Id);
            entity.Property(k => k.Name).HasMaxLength(120).IsRequired();
            entity.Property(k => k.EncryptedValue).IsRequired();
            entity.Property(k => k.Iv).IsRequired();
            entity.HasIndex(k => k.Name).IsUnique();
            entity.HasIndex(k => new { k.UserId, k.Revoked });
            entity.HasOne(k => k.User)
                .WithMany()
                .HasForeignKey(k => k.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.Property(k => k.LastUsedAt).IsRequired(false);
        });

        modelBuilder.Entity<LeanJob>(entity =>
        {
            entity.ToTable("lean_jobs");
            entity.HasKey(j => j.Id);
            entity.Property(j => j.Type).HasMaxLength(32).IsRequired();
            entity.Property(j => j.AlgorithmName).HasMaxLength(200).IsRequired();
            entity.Property(j => j.AlgorithmLanguage).HasMaxLength(32).IsRequired();
            entity.Property(j => j.BrokerageModel).HasMaxLength(64).IsRequired();
            entity.Property(j => j.InitialCapital).HasPrecision(28, 8);
            entity.Property(j => j.Status).HasConversion<int>();
            entity.Property(j => j.ResultJson).HasColumnType("jsonb");
            entity.HasIndex(j => new { j.UserId, j.CreatedAt });
            entity.HasIndex(j => new { j.WorkspaceId, j.CreatedAt });
            entity.HasIndex(j => j.Status);
            entity.HasOne<User>().WithMany().HasForeignKey(j => j.UserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Workspace>().WithMany().HasForeignKey(j => j.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<JobLog>(entity =>
        {
            entity.ToTable("job_logs");
            entity.HasKey(l => l.Id);
            entity.Property(l => l.Message).IsRequired();
            entity.Property(l => l.Level).HasMaxLength(16).IsRequired();
            entity.HasIndex(l => new { l.JobId, l.Timestamp });
            entity.HasOne<LeanJob>().WithMany().HasForeignKey(l => l.JobId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
