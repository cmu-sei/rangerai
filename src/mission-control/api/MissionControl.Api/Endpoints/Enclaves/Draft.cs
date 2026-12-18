// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using MissionControl.Api.Domain;
using MissionControl.Api.Endpoints.GraySpace;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Enclaves;

/// <summary>
/// POST /scenarios/{id}/enclave/draft — drafts the enclave from the scenario's stage 3 answers and what the connected
/// GraySpace offers when the scenario is deployed there for review (<see cref="EnclaveDrafter"/>), and saves it as the draft. Its slug and prefix stay; everything
/// else is replaced. A scenario with no segments or hosts in stage 3 yet gets a small office network, so the draft
/// always has something to deploy.
/// </summary>
public class DraftEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/scenarios/{id:int}/enclave/draft", async (int id, HttpContext http, BuilderDb db, ScenarioTypeCatalog scenarioTypes, GraySpaceClient grayspace,
                IOptions<EnclaveDraftOptions> options, CancellationToken ct) =>
            {
                if (await ScenarioState.Load(db, scenarioTypes, id, ct) is not { } state)
                    return ScenarioState.Missing(id);
                if (await EnclaveRules.Find(db, id, ct) is not { } enclave)
                    return ScenarioState.Missing(id);
                // With no review deployment there is no GraySpace to ask what it offers: the draft is made from the
                // scenario alone, and an execution fits it to what GraySpace has when it deploys.
                JsonObject capabilities = [];
                JsonArray points = [];
                try
                {
                    capabilities = await grayspace.ForCore("capabilities", ct) as JsonObject ?? [];
                    points = await grayspace.AttachmentPoints(ct);
                }
                catch (GraySpaceException e) when (e.Code == GraySpaceClient.NoScenarioDeployment)
                {
                }
                var doc = ScenarioDocument.Build(state.ScenarioType, state.Scenario, state.Decisions);
                enclave.Spec = EnclaveDrafter.Draft(doc, EnclaveRules.Spec(enclave), capabilities, points, options.Value).ToJsonString();
                EnclaveRules.Touch(db, enclave, http);
                await db.SaveChangesAsync(ct);
                return Results.Ok(EnclaveView.From(enclave));
            })
            .AddEndpointFilter<GraySpaceFilter>().Requires(Need.EditScenario).SyncsChronicle().WithTags(tag);
}
