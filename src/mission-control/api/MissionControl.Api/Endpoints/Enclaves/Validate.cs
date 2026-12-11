// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using MissionControl.Api.Endpoints.GraySpace;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Enclaves;

/// <summary>POST /scenarios/{id}/enclave/validate — GraySpace checks the draft without storing it: valid, and its findings.</summary>
public class ValidateEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/scenarios/{id:int}/enclave/validate", async (int id, BuilderDb db, GraySpaceClient grayspace, CancellationToken ct) =>
            {
                if (await EnclaveRules.Find(db, id, ct) is not { } enclave)
                    return ScenarioState.Missing(id);
                if (EnclaveRules.Slug(enclave) is not { } slug)
                    return EnclaveRules.Unnamed();
                var result = await grayspace.Json(HttpMethod.Post, $"enclaves/{Uri.EscapeDataString(slug)}/validate{await grayspace.Undeployed("core", ct)}", Named(enclave), ct);
                return Results.Ok(new EnclaveAnswer(EnclaveView.From(enclave), result));
            })
            .AddEndpointFilter<GraySpaceFilter>().Requires(Need.EditScenario).WithTags(tag);

    /// <summary>The spec as it would be saved: with the names GraySpace takes.</summary>
    private static System.Text.Json.Nodes.JsonObject Named(MissionControl.Api.Domain.Enclave enclave)
    {
        var spec = EnclaveRules.Spec(enclave);
        MissionControl.Api.Domain.EnclaveDrafter.Names(spec);
        return spec;
    }
}
