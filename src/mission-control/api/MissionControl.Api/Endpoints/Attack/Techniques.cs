// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using MissionControl.Api.Domain;

namespace MissionControl.Api.Endpoints.Attack;

/// <summary>What the lookup found, and the build of ATT&amp;CK it looked in.</summary>
public record TechniqueLookup(List<AttackTechnique> Techniques, string? SourceCommit, string? SourceDate);

/// <summary>
/// GET /attack/techniques?q= — MITRE ATT&amp;CK techniques by id or name, from the index built into the API: the exact
/// id first, then ids that start with the query, then names that contain it. Revoked and deprecated techniques are
/// returned with their flags, never hidden. It only reads, so the agent may call it in any stage.
/// </summary>
public class TechniquesEndpoint : IEndpoint
{
    public const int DefaultLimit = 10;
    public const int MostLimit = 50;

    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/attack/techniques", (string? q, int? limit) =>
            {
                if (string.IsNullOrWhiteSpace(q))
                    return ErrorResults.BadRequest("QUERY_REQUIRED", "Give a technique id or some words of its name as q, such as T1566 or phishing.");
                var index = AttackIndex.Default;
                return Results.Ok(new TechniqueLookup(index.Search(q, Math.Clamp(limit ?? DefaultLimit, 1, MostLimit)), index.SourceCommit, index.SourceDate));
            })
            .Requires(Need.SignedIn).WithTags(tag);
}
