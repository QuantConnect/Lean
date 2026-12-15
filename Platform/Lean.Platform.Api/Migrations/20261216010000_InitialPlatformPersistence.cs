namespace QuantConnect.Lean.Platform.Api.Migrations;

using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using QuantConnect.Lean.Platform.Api.Data;

[DbContext(typeof(AppDbContext))]
[Migration("20261216010000_InitialPlatformPersistence")]
public partial class InitialPlatformPersistence : Migration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
        => AppDbContextModelSnapshot.BuildSnapshot(modelBuilder);

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "users",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                PasswordHash = table.Column<string>(type: "text", nullable: false),
                Role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                IsActive = table.Column<bool>(type: "boolean", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                LastLoginAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_users", x => x.Id));

        migrationBuilder.CreateTable(
            name: "workspaces",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                Name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                Slug = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_workspaces", x => x.Id);
                table.ForeignKey("FK_workspaces_users_OwnerId", x => x.OwnerId, "users", "Id", onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "api_keys",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                EncryptedValue = table.Column<byte[]>(type: "bytea", nullable: false),
                Iv = table.Column<byte[]>(type: "bytea", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                LastUsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                Revoked = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_api_keys", x => x.Id);
                table.ForeignKey("FK_api_keys_users_UserId", x => x.UserId, "users", "Id", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "lean_jobs",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                Type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                AlgorithmName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                AlgorithmLanguage = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                StartDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                EndDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                InitialCapital = table.Column<decimal>(type: "numeric(28,8)", precision: 28, scale: 8, nullable: false),
                BrokerageModel = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                Status = table.Column<int>(type: "integer", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                ErrorMessage = table.Column<string>(type: "text", nullable: true),
                ResultJson = table.Column<string>(type: "jsonb", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_lean_jobs", x => x.Id);
                table.ForeignKey("FK_lean_jobs_users_UserId", x => x.UserId, "users", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_lean_jobs_workspaces_WorkspaceId", x => x.WorkspaceId, "workspaces", "Id", onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "job_logs",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                JobId = table.Column<Guid>(type: "uuid", nullable: false),
                Message = table.Column<string>(type: "text", nullable: false),
                Level = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                Timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_job_logs", x => x.Id);
                table.ForeignKey("FK_job_logs_lean_jobs_JobId", x => x.JobId, "lean_jobs", "Id", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex("IX_users_Email", "users", "Email", unique: true);
        migrationBuilder.CreateIndex("IX_workspaces_Slug", "workspaces", "Slug", unique: true);
        migrationBuilder.CreateIndex("IX_workspaces_OwnerId", "workspaces", "OwnerId");
        migrationBuilder.CreateIndex("IX_api_keys_Name", "api_keys", "Name", unique: true);
        migrationBuilder.CreateIndex("IX_api_keys_UserId_Revoked", "api_keys", new[] { "UserId", "Revoked" });
        migrationBuilder.CreateIndex("IX_lean_jobs_UserId_CreatedAt", "lean_jobs", new[] { "UserId", "CreatedAt" });
        migrationBuilder.CreateIndex("IX_lean_jobs_WorkspaceId_CreatedAt", "lean_jobs", new[] { "WorkspaceId", "CreatedAt" });
        migrationBuilder.CreateIndex("IX_lean_jobs_Status", "lean_jobs", "Status");
        migrationBuilder.CreateIndex("IX_job_logs_JobId_Timestamp", "job_logs", new[] { "JobId", "Timestamp" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "api_keys");
        migrationBuilder.DropTable(name: "job_logs");
        migrationBuilder.DropTable(name: "lean_jobs");
        migrationBuilder.DropTable(name: "workspaces");
        migrationBuilder.DropTable(name: "users");
    }
}
