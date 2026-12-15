// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Outputs;

public record DocumentView(string Library, string LibraryName, int Version, string Template, string Name, Audience Audience, TemplateFormat Format);

/// <summary>GET /scenarios/{id}/documents — every template in the latest published version of each library for the scenario's scenario type. A Participant is listed those written for participants (<see cref="Access.ReadsAs"/>).</summary>
public class DocumentsEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/documents", async (int id, HttpContext http, BuilderDb db, CancellationToken ct) =>
                await db.Scenarios.FindAsync([id], ct) is { } scenario
                    ? Results.Ok((await Published(db, scenario.ScenarioTypeId, ct))
                        // A Participant is listed the documents written for participants: the others they can't open.
                        .SelectMany(f => f.Templates.Where(t => t.Audience <= Access.ReadsAs(http))
                            .Select(t => new DocumentView(f.Slug, f.Name, f.Version, t.Id, t.Name, t.Audience, t.Format))))
                    : ScenarioState.Missing(id))
            .Requires(Need.ReadScenario).WithTags(tag);

    /// <summary>The latest version of every library serving <paramref name="scenarioTypeId"/>, by library name.</summary>
    public static async Task<List<LibraryFile>> Published(BuilderDb db, string scenarioTypeId, CancellationToken ct) =>
        (await db.LibraryVersions.ToListAsync(ct))
        .GroupBy(v => v.LibraryId)
        .Select(g => LibraryFile.Read(g.MaxBy(v => v.Number)!.Content))
        .Where(f => f.ScenarioTypes.Contains(scenarioTypeId))
        .OrderBy(f => f.Name)
        .ToList();
}
