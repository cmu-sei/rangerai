// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.GraySpace;

/// <summary>What GraySpace offers an enclave, each part as GraySpace wrote it; <c>problems</c> says why a part is missing.</summary>
/// <remarks><c>base</c> is <c>core</c> again, and a <c>core</c> problem is a <c>base</c> one too, for a page from before the core names.</remarks>
public record OffersView(JsonNode? Server, JsonNode? Capabilities, JsonNode? Core, JsonNode? Versions, JsonNode? AttachmentPoints, JsonNode? Map, JsonNode? Enclaves, Dictionary<string, string> Problems)
{
    public JsonNode? Base => Core?.DeepClone();
}

/// <summary>
/// GET /grayspace/offers — the connected deployment's server part (images, roles, jobs, capacity), the deployed core's
/// capabilities (DNS, CAs, ISPs), core, the core versions it ships, attachment points, map and enclaves. The deployment
/// must answer; any part GraySpace can't give, such as capabilities with no core deployed, is left out, with its reason.
/// The server part is GET /capabilities without what a core adds. With no core deployed it is asked for a shipped
/// version, and its <c>core</c> is null. Capabilities carry the core names of contract 1.26 from an older GraySpace too.
/// </summary>
public class OffersEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/grayspace/offers", async (GraySpaceClient grayspace, CancellationToken ct) =>
            {
                await grayspace.Check(ct);
                var problems = new Dictionary<string, string>();

                Task<JsonNode?> Part(string name, string path) => Ask(name, () => grayspace.Get(path, ct));
                Task<JsonNode?> CorePart(string name, string path) => Ask(name, () => grayspace.Core(HttpMethod.Get, path, null, ct));

                async Task<JsonNode?> Ask(string name, Func<Task<JsonNode?>> ask)
                {
                    try
                    {
                        return await ask();
                    }
                    catch (GraySpaceException e)
                    {
                        problems[name] = e.Message;
                        return null;
                    }
                }

                var capabilities = await Ask("capabilities", () => grayspace.Capabilities(null, ct));
                var versions = await CorePart("versions", "versions");
                var server = capabilities;
                if (server is null)
                {
                    var shipped = (versions as JsonArray)?.Select(v => (string?)v?["name"]).FirstOrDefault(name => name is not null);
                    server = shipped is null ? null : await Ask("server", () => grayspace.Capabilities(shipped, ct));
                    if (server is JsonObject undeployed)
                        undeployed["core"] = undeployed["base"] = null;
                    else
                        problems.TryAdd("server", problems.GetValueOrDefault("capabilities") ?? "GraySpace gave no capabilities.");
                }

                var core = await CorePart("core", "");
                if (problems.TryGetValue("core", out var coreProblem))
                    problems["base"] = coreProblem;
                return Results.Ok(new OffersView(server, capabilities, core, versions,
                    await Ask("attachmentPoints", async () => await grayspace.AttachmentPoints(ct)), await Part("map", "map"), await Part("enclaves", "enclaves"), problems));
            })
            .AddEndpointFilter<GraySpaceFilter>().Requires(Need.SignedIn).WithTags(tag);
}
