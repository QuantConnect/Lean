namespace QuantConnect.Lean.Platform.Api.Migrations;

using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using QuantConnect.Lean.Platform.Api.Data;
using QuantConnect.Lean.Platform.Api.Jobs;
using QuantConnect.Lean.Platform.Api.Models;

[DbContext(typeof(AppDbContext))]
partial class AppDbContextModelSnapshot : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder modelBuilder) => BuildSnapshot(modelBuilder);

    internal static void BuildSnapshot(ModelBuilder modelBuilder)
    {
        modelBuilder.HasAnnotation("ProductVersion", "10.0.0");
        modelBuilder.HasAnnotation("Relational:MaxIdentifierLength", 63);

        modelBuilder.Entity("QuantConnect.Lean.Platform.Api.Models.User", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uuid");
            b.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamp with time zone");
            b.Property<string>("Email").IsRequired().HasMaxLength(320).HasColumnType("character varying(320)");
            b.Property<bool>("IsActive").HasColumnType("boolean");
            b.Property<DateTimeOffset?>("LastLoginAt").HasColumnType("timestamp with time zone");
            b.Property<string>("PasswordHash").IsRequired().HasColumnType("text");
            b.Property<UserRole>("Role").IsRequired().HasConversion<string>().HasMaxLength(16).HasColumnType("character varying(16)");
            b.HasKey("Id");
            b.HasIndex("Email").IsUnique();
            b.ToTable("users");
        });

        modelBuilder.Entity("QuantConnect.Lean.Platform.Api.Models.Workspace", b =>
        {
            b.Property<Guid>("Id").HasColumnType("uuid");
            b.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamp with time zone");
            b.Property<string>("Name").IsRequired().HasMaxLength(160).HasColumnType("character varying(160)");
            b.Property<Guid>("OwnerId").HasColumnType("uuid");
            b.Property<string>("Slug").IsRequired().HasMaxLength(80).HasColumnType("character varying(80)");
            b.HasKey("Id");
            b.HasIndex("OwnerId");
            b.HasIndex("Slug").IsUnique();
            b.ToTable("workspaces");
        });

        modelBuilder.Entity("QuantConnect.Lean.Platform.Api.Models.ApiKey", b =>
        {
            b.Property<Guid>("Id").HasColumnType("uuid");
            b.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamp with time zone");
            b.Property<byte[]>("EncryptedValue").IsRequired().HasColumnType("bytea");
            b.Property<DateTimeOffset?>("ExpiresAt").HasColumnType("timestamp with time zone");
            b.Property<byte[]>("Iv").IsRequired().HasColumnType("bytea");
            b.Property<DateTimeOffset?>("LastUsedAt").HasColumnType("timestamp with time zone");
            b.Property<string>("Name").IsRequired().HasMaxLength(120).HasColumnType("character varying(120)");
            b.Property<bool>("Revoked").HasColumnType("boolean");
            b.Property<Guid>("UserId").HasColumnType("uuid");
            b.HasKey("Id");
            b.HasIndex("Name").IsUnique();
            b.HasIndex("UserId", "Revoked");
            b.ToTable("api_keys");
        });

        modelBuilder.Entity("QuantConnect.Lean.Platform.Api.Jobs.LeanJob", b =>
        {
            b.Property<Guid>("Id").HasColumnType("uuid");
            b.Property<string>("AlgorithmLanguage").IsRequired().HasMaxLength(32).HasColumnType("character varying(32)");
            b.Property<string>("AlgorithmName").IsRequired().HasMaxLength(200).HasColumnType("character varying(200)");
            b.Property<string>("BrokerageModel").IsRequired().HasMaxLength(64).HasColumnType("character varying(64)");
            b.Property<DateTime>("EndDate").HasColumnType("timestamp without time zone");
            b.Property<string>("ErrorMessage").HasColumnType("text");
            b.Property<decimal>("InitialCapital").HasPrecision(28, 8).HasColumnType("numeric(28,8)");
            b.Property<string>("ResultJson").HasColumnType("jsonb");
            b.Property<DateTime>("StartDate").HasColumnType("timestamp without time zone");
            b.Property<JobStatus>("Status").HasColumnType("integer");
            b.Property<DateTimeOffset?>("StartedAt").HasColumnType("timestamp with time zone");
            b.Property<DateTimeOffset?>("CompletedAt").HasColumnType("timestamp with time zone");
            b.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamp with time zone");
            b.Property<string>("Type").IsRequired().HasMaxLength(32).HasColumnType("character varying(32)");
            b.Property<Guid>("UserId").HasColumnType("uuid");
            b.Property<Guid>("WorkspaceId").HasColumnType("uuid");
            b.HasKey("Id");
            b.HasIndex("Status");
            b.HasIndex("UserId", "CreatedAt");
            b.HasIndex("WorkspaceId", "CreatedAt");
            b.ToTable("lean_jobs");
        });

        modelBuilder.Entity("QuantConnect.Lean.Platform.Api.Jobs.JobLog", b =>
        {
            b.Property<Guid>("Id").HasColumnType("uuid");
            b.Property<Guid>("JobId").HasColumnType("uuid");
            b.Property<string>("Level").IsRequired().HasMaxLength(16).HasColumnType("character varying(16)");
            b.Property<string>("Message").IsRequired().HasColumnType("text");
            b.Property<DateTimeOffset>("Timestamp").HasColumnType("timestamp with time zone");
            b.HasKey("Id");
            b.HasIndex("JobId", "Timestamp");
            b.ToTable("job_logs");
        });

        modelBuilder.Entity("QuantConnect.Lean.Platform.Api.Models.Workspace", b =>
        {
            b.HasOne("QuantConnect.Lean.Platform.Api.Models.User", "Owner")
                .WithMany()
                .HasForeignKey("OwnerId")
                .OnDelete(DeleteBehavior.Restrict)
                .IsRequired();
            b.Navigation("Owner");
        });

        modelBuilder.Entity("QuantConnect.Lean.Platform.Api.Models.ApiKey", b =>
        {
            b.HasOne("QuantConnect.Lean.Platform.Api.Models.User", "User")
                .WithMany()
                .HasForeignKey("UserId")
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();
            b.Navigation("User");
        });

        modelBuilder.Entity("QuantConnect.Lean.Platform.Api.Jobs.LeanJob", b =>
        {
            b.HasOne("QuantConnect.Lean.Platform.Api.Models.User", null)
                .WithMany()
                .HasForeignKey("UserId")
                .OnDelete(DeleteBehavior.Restrict)
                .IsRequired();
            b.HasOne("QuantConnect.Lean.Platform.Api.Models.Workspace", null)
                .WithMany()
                .HasForeignKey("WorkspaceId")
                .OnDelete(DeleteBehavior.Restrict)
                .IsRequired();
        });

        modelBuilder.Entity("QuantConnect.Lean.Platform.Api.Jobs.JobLog", b =>
        {
            b.HasOne("QuantConnect.Lean.Platform.Api.Jobs.LeanJob", null)
                .WithMany()
                .HasForeignKey("JobId")
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();
        });
    }
}
