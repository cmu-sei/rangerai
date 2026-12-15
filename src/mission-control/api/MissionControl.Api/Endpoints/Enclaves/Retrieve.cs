// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using MissionControl.Api.Endpoints.GraySpace;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Enclaves;

/// <summary>
/// GET /scenarios/{id}/enclave — the scenario's enclave; a new one, named from the scenario, until it's first changed.
/// It is how the range is built, what is planted in it too: a Participant is refused (403 NOT_FOR_PARTICIPANTS).
/// </summary>
public class RetrieveEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/scenarios/{id:int}/enclave", async (int id, HttpContext http, BuilderDb db, CancellationToken ct) =>
                await EnclaveRules.Find(db, id, ct) is not { } enclave ? ScenarioState.Missing(id)
                : !Access.SeesFindings(http) ? Access.NotForParticipants("The enclave")
                : Results.Ok(EnclaveView.From(enclave)))
            .AddEndpointFilter<GraySpaceFilter>().Requires(Need.ReadScenario).WithTags(tag);
}
