// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MissionControl.Api.Domain;
using MissionControl.Api.Endpoints;

namespace MissionControl.Api.Infrastructure;

/// <summary>The model_calls table, made at startup in a file EnsureCreated made before it.</summary>
public static class ModelCallTable
{
    /// <summary>The same shape as <see cref="Map"/>.</summary>
    public static void Prepare(BuilderDb db)
    {
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "model_calls" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_model_calls" PRIMARY KEY AUTOINCREMENT,
                "scenario_id" INTEGER NULL,
                "user" TEXT NOT NULL,
                "via" TEXT NOT NULL,
                "model_name" TEXT NOT NULL,
                "model" TEXT NOT NULL,
                "input_tokens" INTEGER NULL,
                "output_tokens" INTEGER NULL,
                "cache_read_tokens" INTEGER NULL,
                "cache_write_tokens" INTEGER NULL,
                "stop_reason" TEXT NOT NULL,
                "attempts" INTEGER NOT NULL,
                "started" TEXT NOT NULL,
                "duration_ms" INTEGER NOT NULL);
            """);
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_model_calls_scenario_id" ON "model_calls" ("scenario_id");""");
    }

    public static void Map(ModelBuilder modelBuilder) => modelBuilder.Entity<ModelCall>(c =>
    {
        c.ToTable("model_calls");
        c.HasKey(x => x.Id).HasName("PK_model_calls");
        c.HasIndex(x => x.ScenarioId).HasDatabaseName("IX_model_calls_scenario_id");
        c.Property(x => x.Id).HasColumnName("id");
        c.Property(x => x.ScenarioId).HasColumnName("scenario_id");
        c.Property(x => x.User).HasColumnName("user");
        c.Property(x => x.Via).HasColumnName("via").HasConversion<string>();
        c.Property(x => x.ModelName).HasColumnName("model_name");
        c.Property(x => x.Model).HasColumnName("model");
        c.Property(x => x.InputTokens).HasColumnName("input_tokens");
        c.Property(x => x.OutputTokens).HasColumnName("output_tokens");
        c.Property(x => x.CacheReadTokens).HasColumnName("cache_read_tokens");
        c.Property(x => x.CacheWriteTokens).HasColumnName("cache_write_tokens");
        c.Property(x => x.StopReason).HasColumnName("stop_reason");
        c.Property(x => x.Attempts).HasColumnName("attempts");
        c.Property(x => x.Started).HasColumnName("started");
        c.Property(x => x.DurationMs).HasColumnName("duration_ms");
    });
}

/// <summary>
/// Records each call to the model, for the request it is made in. <see cref="Begin"/> starts the clock before the
/// provider is called; <see cref="End"/> writes the row however the call ended. A record that can't be written is
/// logged and never fails the call it describes.
/// </summary>
public sealed class ModelCallLog(BuilderDb db, IServiceScopeFactory scopes, IOptions<ModelOptions> options, IHttpContextAccessor http, ILogger<ModelCallLog> logger)
{
    public const string ScenarioHeader = "X-Scenario";

    /// <summary>A call by the request's caller, for the scenario its X-Scenario header names when the caller may read it.</summary>
    public async Task<Pending> Begin(CancellationToken ct)
    {
        var context = http.HttpContext ?? throw new InvalidOperationException("A model call is recorded for a request.");
        var caller = Caller.From(context);
        var call = new ModelCall
        {
            ScenarioId = await ScenarioOf(context, caller, ct),
            User = caller.User, Via = caller.Via,
            ModelName = options.Value.Name, Model = options.Value.Name,
            Started = DateTime.UtcNow
        };
        return new Pending(this, call);
    }

    /// <summary>A header naming a scenario the caller can't read counts for no scenario: nobody adds to another's record.</summary>
    private async Task<int?> ScenarioOf(HttpContext context, Caller caller, CancellationToken ct)
    {
        if (!int.TryParse(context.Request.Headers[ScenarioHeader].ToString().Trim(), out var id))
            return null;
        if (!await db.Scenarios.AsNoTracking().AnyAsync(s => s.Id == id, ct))
            return null;
        return caller.SeesAll || await Memberships.RoleOf(db, id, caller.User, ct) is not null ? id : null;
    }

    private async Task Save(ModelCall call)
    {
        try
        {
            // Its own context, so the row is written alone, whatever the request's has pending.
            await using var scope = scopes.CreateAsyncScope();
            var own = scope.ServiceProvider.GetRequiredService<BuilderDb>();
            own.Add(call);
            // The caller may have left, which is itself an ending to record.
            await own.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "A model call's record couldn't be written.");
        }
    }

    /// <summary>A call under way.</summary>
    public sealed class Pending(ModelCallLog log, ModelCall call)
    {
        private readonly Stopwatch _watch = Stopwatch.StartNew();
        private bool _ended;

        /// <summary>The provider was called again.</summary>
        public void Retried() => call.Attempts++;

        /// <summary>Writes the row, once: how the call ended, what the provider counted, and the model id it named, if any.</summary>
        public async Task End(string? stopReason, ModelUsage? usage = null, string? model = null)
        {
            if (_ended)
                return;
            _ended = true;
            call.StopReason = string.IsNullOrWhiteSpace(stopReason) ? ModelCall.None : stopReason;
            call.InputTokens = usage?.Input;
            call.OutputTokens = usage?.Output;
            call.CacheReadTokens = usage?.CacheRead;
            call.CacheWriteTokens = usage?.CacheWrite;
            if (!string.IsNullOrWhiteSpace(model))
                call.Model = model;
            call.DurationMs = _watch.ElapsedMilliseconds;
            await log.Save(call);
        }
    }
}
