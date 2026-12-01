// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;

namespace ScenarioBuilder.Api.Infrastructure;

/// <summary>A person's role on one scenario. A scenario's Owners manage its members; it always has one.</summary>
public enum MembershipRole
{
    Owner,
    Editor,
    Deployer,
    Participant
}

/// <summary>One user's role on one scenario, keyed by username (whatever its case), so someone can be added before they first sign in.</summary>
public class Membership
{
    public int ScenarioId { get; set; }
    public string Username { get; set; } = string.Empty;
    public MembershipRole Role { get; set; }
}

/// <summary>Scenario members: the table, the backfill from Scenario.Owner, and who holds what.</summary>
public static class Memberships
{
    /// <summary>
    /// Run at startup in every mode, right after EnsureCreated, which leaves an existing file alone: makes the table if an
    /// older file lacks it, and makes each scenario's Owner column its first Owner membership when it has no members.
    /// </summary>
    public static void Prepare(BuilderDb db)
    {
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "memberships" (
                "scenario_id" INTEGER NOT NULL,
                "username" TEXT NOT NULL COLLATE NOCASE,
                "role" TEXT NOT NULL,
                CONSTRAINT "PK_memberships" PRIMARY KEY ("scenario_id", "username"));
            """);
        db.Database.ExecuteSqlRaw("""
            INSERT INTO "memberships" ("scenario_id", "username", "role")
            SELECT s."Id", s."Owner", 'Owner' FROM "Scenarios" s
            WHERE s."Owner" <> '' AND NOT EXISTS (SELECT 1 FROM "memberships" m WHERE m."scenario_id" = s."Id");
            """);
    }

    public static async Task<MembershipRole?> RoleOf(BuilderDb db, int scenarioId, string username, CancellationToken ct) =>
        (await db.Memberships.AsNoTracking().FirstOrDefaultAsync(m => m.ScenarioId == scenarioId && m.Username == username, ct))?.Role;

    /// <summary>The caller's role on each of these scenarios.</summary>
    public static async Task<Dictionary<int, MembershipRole>> RolesOf(BuilderDb db, string username, CancellationToken ct) =>
        await db.Memberships.AsNoTracking().Where(m => m.Username == username).ToDictionaryAsync(m => m.ScenarioId, m => m.Role, ct);

    public static async Task<List<Membership>> Of(BuilderDb db, int scenarioId, CancellationToken ct) =>
        await db.Memberships.AsNoTracking().Where(m => m.ScenarioId == scenarioId).OrderBy(m => m.Role).ThenBy(m => m.Username).ToListAsync(ct);

    public static bool TryParse(string? role, out MembershipRole parsed) =>
        Enum.TryParse(role?.Trim(), ignoreCase: true, out parsed) && Enum.IsDefined(parsed) && role!.Trim().All(char.IsLetter);
}
