// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.GraySpace;

/// <summary>
/// Where GraySpace is connected, and whether it answered just now (why not, if it didn't). The token and the router
/// password are never in it; only whether a router password is saved.
/// </summary>
public record GraySpaceView(bool Connected, string? Url, string? ConnectedBy, DateTime? Since, bool Answering, string? Problem, bool RouterPassword)
{
    public static GraySpaceView From(GraySpaceConnection? c, bool answering = false, string? problem = null) =>
        new(c is not null, c?.Url, c?.ConnectedBy, c?.Connected, answering, problem, c?.RouterPassword is { Length: > 0 });
}

/// <summary>A GraySpace call that didn't succeed: the builder's code and message, and GraySpace's own detail (its findings, if any).</summary>
public record GraySpaceError(string Code, string Message, JsonNode? Detail);

/// <summary>On every GraySpace and enclave route: only a person deploys, and a failed GraySpace call answers as a <see cref="GraySpaceError"/>.</summary>
public sealed class GraySpaceFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (Caller.From(context.HttpContext).IsAgent)
            return ErrorResults.Forbidden("AGENT_CANNOT_DEPLOY", "Only a person works with GraySpace, on the Topology page.");
        try
        {
            return await next(context);
        }
        catch (GraySpaceException e)
        {
            return Results.Json(new GraySpaceError(e.Code, e.Message, e.Detail), statusCode: e.Status);
        }
    }
}
