// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using MissionControl.Api.Domain;

namespace MissionControl.Api.Infrastructure;

/// <summary>One SQLite file, created at startup. Deleting it resets everything; there are no migrations yet.</summary>
public class BuilderDb(DbContextOptions<BuilderDb> options) : DbContext(options)
{
    public DbSet<Scenario> Scenarios => Set<Scenario>();
    public DbSet<Decision> Decisions => Set<Decision>();
    public DbSet<Proposal> Proposals => Set<Proposal>();
    public DbSet<Edit> Edits => Set<Edit>();
    public DbSet<TemplateLibrary> Libraries => Set<TemplateLibrary>();
    public DbSet<LibraryVersion> LibraryVersions => Set<LibraryVersion>();
    public DbSet<Source> Sources => Set<Source>();
    public DbSet<PluginConnection> PluginConnections => Set<PluginConnection>();
    public DbSet<GraySpaceConnection> GraySpaceConnections => Set<GraySpaceConnection>();
    public DbSet<Enclave> Enclaves => Set<Enclave>();
    public DbSet<ScenarioTypeRecord> ScenarioTypes => Set<ScenarioTypeRecord>();
    public DbSet<PublishedScenarioType> PublishedScenarioTypes => Set<PublishedScenarioType>();
    public DbSet<Membership> Memberships => Set<Membership>();
    public DbSet<Run> Runs => Set<Run>();
    public DbSet<ModelCall> ModelCalls => Set<ModelCall>();

    /// <summary>
    /// The scenario this request changes, on a route that changes what its Chronicle record or an execution is made
    /// from (<see cref="ChronicleSyncFilter"/> sets it). Each save then moves the scenario's revision on and marks its
    /// record as behind in the same transaction, so a change is never committed without its mark: a process that stops
    /// right after still finds the scenario to write at startup.
    /// </summary>
    public int? Changing { get; set; }

    /// <summary>Whether a save marked <see cref="Changing"/> as changed.</summary>
    public bool Marked { get; private set; }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        if (Changing is not { } scenarioId || !ChangeTracker.HasChanges())
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        // Its own transaction, unless the caller has one open: the mark then commits with whatever that holds.
        await using var transaction = Database.CurrentTransaction is null ? await Database.BeginTransactionAsync(cancellationToken) : null;
        var saved = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        await ScenarioRecord.Changed(this, scenarioId, cancellationToken);
        if (transaction is not null)
            await transaction.CommitAsync(cancellationToken);
        Marked = true;
        return saved;
    }

    /// <summary>SQLite keeps no time zone; every time written is UTC, so read it back as UTC.</summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<NullableUtcConverter>();
    }

    private sealed class UtcConverter() : ValueConverter<DateTime, DateTime>(
        v => v.ToUniversalTime(), v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    private sealed class NullableUtcConverter() : ValueConverter<DateTime?, DateTime?>(
        v => v.HasValue ? v.Value.ToUniversalTime() : v, v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Scenario>().HasIndex(s => s.Slug).IsUnique();
        // Two columns keep the names they had when a person released a scenario, so a file made then still opens.
        modelBuilder.Entity<Scenario>().Property(s => s.Version).HasColumnName("ReleasedVersion");
        modelBuilder.Entity<Scenario>().Property(s => s.ChroniclePending).HasColumnName("ReleasePending");
        modelBuilder.Entity<Decision>().HasIndex(d => new { d.ScenarioId, d.QuestionId }).IsUnique();
        modelBuilder.Entity<Proposal>().HasIndex(p => p.ScenarioId);
        modelBuilder.Entity<Edit>().HasIndex(e => e.ScenarioId);
        modelBuilder.Entity<TemplateLibrary>().HasIndex(l => l.Slug).IsUnique();
        modelBuilder.Entity<LibraryVersion>().HasIndex(v => new { v.LibraryId, v.Number }).IsUnique();
        modelBuilder.Entity<Source>().HasIndex(s => s.ScenarioId);
        modelBuilder.Entity<PluginConnection>().HasIndex(c => c.Plugin).IsUnique();
        modelBuilder.Entity<Enclave>().HasIndex(e => e.ScenarioId).IsUnique();
        modelBuilder.Entity<ScenarioTypeRecord>().HasIndex(k => k.ScenarioTypeId).IsUnique();
        modelBuilder.Entity<PublishedScenarioType>().HasIndex(p => new { p.ScenarioTypeId, p.Version }).IsUnique();
        // The same shape as Memberships.Prepare's DDL, which makes the table in files EnsureCreated made before it.
        modelBuilder.Entity<Membership>(m =>
        {
            m.ToTable("memberships");
            m.HasKey(x => new { x.ScenarioId, x.Username }).HasName("PK_memberships");
            m.Property(x => x.ScenarioId).HasColumnName("scenario_id");
            m.Property(x => x.Username).HasColumnName("username").UseCollation("NOCASE");
            m.Property(x => x.Role).HasColumnName("role").HasConversion<string>();
        });
        // The same shape as RunTable.Prepare's DDL, for the same reason.
        RunTable.Map(modelBuilder);
        ModelCallTable.Map(modelBuilder);
    }
}
