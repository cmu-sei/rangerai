// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Members;

/// <summary>One member of a scenario: a username and their role (Owner, Editor, Deployer or Participant).</summary>
public record MemberView(string Username, string Role);

public record PutMember(string? Role);

/// <summary>GET /scenarios/{id}/members — who is on the scenario, Owners first. Any member (or a Range Operator) may look.</summary>
public class ListMembersEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/members", async (int id, BuilderDb db, CancellationToken ct) =>
                await db.Scenarios.FindAsync([id], ct) is null
                    ? ScenarioState.Missing(id)
                    : Results.Ok((await Memberships.Of(db, id, ct)).Select(m => new MemberView(m.Username, m.Role.ToString()))))
            .Requires(Need.ReadScenario).WithTags(tag);
}

/// <summary>
/// PUT /scenarios/{id}/members/{username} — an Owner (or an Administrator) adds someone, or changes their role. They need not
/// have signed in yet. The last Owner can't stop being one.
/// </summary>
public class PutMemberEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPut("/scenarios/{id:int}/members/{username}", async (int id, string username, PutMember body, HttpContext http, BuilderDb db, CancellationToken ct) =>
            {
                if (await db.Scenarios.FindAsync([id], ct) is null)
                    return ScenarioState.Missing(id);
                if (MemberRules.AgentRefused(http) is { } refused)
                    return refused;
                var name = username.Trim();
                if (name.Length == 0 || name.Length > 100 || name.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
                    return ErrorResults.BadRequest("BAD_USERNAME", "Name a member by their username, with no spaces.");
                if (!Memberships.TryParse(body.Role, out var role))
                    return ErrorResults.BadRequest("ROLE_UNKNOWN", $"'{body.Role}' isn't a role. Roles: {string.Join(", ", Enum.GetNames<MembershipRole>())}.");
                var member = await db.Memberships.FirstOrDefaultAsync(m => m.ScenarioId == id && m.Username == name, ct);
                if (member is null)
                    db.Memberships.Add(new Membership { ScenarioId = id, Username = name, Role = role });
                else
                {
                    if (member.Role == MembershipRole.Owner && role != MembershipRole.Owner && await MemberRules.LastOwner(db, id, ct))
                        return MemberRules.LastOwnerError();
                    member.Role = role;
                }
                await db.SaveChangesAsync(ct);
                return Results.Ok(new MemberView(member?.Username ?? name, role.ToString()));
            })
            .Requires(Need.OwnScenario).SyncsChronicle().WithTags(tag);
}

/// <summary>DELETE /scenarios/{id}/members/{username} — an Owner (or an Administrator) takes someone off. Not the last Owner.</summary>
public class DeleteMemberEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapDelete("/scenarios/{id:int}/members/{username}", async (int id, string username, HttpContext http, BuilderDb db, CancellationToken ct) =>
            {
                if (await db.Scenarios.FindAsync([id], ct) is null)
                    return ScenarioState.Missing(id);
                if (MemberRules.AgentRefused(http) is { } refused)
                    return refused;
                var name = username.Trim();
                var member = await db.Memberships.FirstOrDefaultAsync(m => m.ScenarioId == id && m.Username == name, ct);
                if (member is null)
                    return ErrorResults.NotFound("MEMBER_UNKNOWN", $"{name} isn't a member of scenario {id}.");
                if (member.Role == MembershipRole.Owner && await MemberRules.LastOwner(db, id, ct))
                    return MemberRules.LastOwnerError();
                db.Memberships.Remove(member);
                await db.SaveChangesAsync(ct);
                return Results.NoContent();
            })
            .Requires(Need.OwnScenario).SyncsChronicle().WithTags(tag);
}

internal static class MemberRules
{
    public static IResult? AgentRefused(HttpContext http) =>
        Caller.From(http).IsAgent
            ? ErrorResults.Forbidden("AGENT_CANNOT_DECIDE", "Only an owner, as a person, decides who is on the scenario, on its Members panel.")
            : null;

    public static async Task<bool> LastOwner(BuilderDb db, int id, CancellationToken ct) =>
        await db.Memberships.CountAsync(m => m.ScenarioId == id && m.Role == MembershipRole.Owner, ct) <= 1;

    public static IResult LastOwnerError() =>
        ErrorResults.Conflict("LAST_OWNER", "Every scenario keeps at least one owner. Make someone else an owner first.");
}
