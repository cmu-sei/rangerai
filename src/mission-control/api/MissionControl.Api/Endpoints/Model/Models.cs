// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.Extensions.Options;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Model;

/// <summary>GET /model/models — the configured model, in the OpenAI list shape, with its context window.</summary>
public class ModelsEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/model/models", (IOptions<ModelOptions> options) => new
            {
                @object = "list",
                data = new[] { new { id = options.Value.Name, @object = "model", context_window = options.Value.ContextWindow } }
            })
            .Requires(Need.SignedIn).WithTags(tag);
}
