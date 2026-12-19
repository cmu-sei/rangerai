// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.GraySpace;

/// <summary>What GraySpace offers an enclave, each part as GraySpace wrote it; <c>problems</c> says why a part is missing.</summary>
/// <remarks><c>base</c> is <c>core</c> again, and a <c>core</c> problem is a <c>base</c> one too, for a page from before the core names.</remarks>
public record OffersView(JsonNode? Server, JsonNode? Capabilities, JsonNode? Core, JsonNode? Versions, JsonNode? AttachmentPoints, JsonNode? Map, JsonNode? Enclaves, Dictionary<string, string> Problems)
{
    public JsonNode? Base => Core?.DeepClone();
}

/// <summary>
/// GET /grayspace/offers — the connected deployment's server part (images, roles, jobs, capacity), the deployed core's
/// capabilities (DNS, CAs, ISPs), core, the core versions it ships, attachment points, map and enclaves. The deployment
/// must answer, and a scenario with no review deployment has none to ask (409 NO_SCENARIO_DEPLOYMENT); any part GraySpace can't give, such as capabilities with no core deployed, is left out, with its reason.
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
                    catch (GraySpaceException e) when (e.Code != GraySpaceClient.NoScenarioDeployment)
                    {
                        problems[name] = e.Message;
                        return null;
                    }
                }

                // With no core deployed, as in a scenario's new deployment, everything is what the core an execution
                // would deploy offers: its images, roles, DNS, CAs and ISPs, its attachment points and its map.
                (string? Version, string? Scope, bool Deployed) target = (null, null, true);
                try
                {
                    target = await grayspace.CoreTarget(ct);
                }
                catch (GraySpaceException e) when (e.Code != GraySpaceClient.NoScenarioDeployment)
                {
                    // The core won't say: each part asks as it would have, and says so itself.
                }
                var capabilities = await Ask("capabilities", async () => GraySpaceClient.CoreNames(await grayspace.ForCore("capabilities", ct)));
                if (!target.Deployed && capabilities is JsonObject shippedOnly)
                    shippedOnly["core"] = shippedOnly["base"] = null;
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
                    await Ask("attachmentPoints", async () => await grayspace.AttachmentPoints(ct)), await Ask("map", Map), await Part("enclaves", "enclaves"), problems));

                // The deployed core's map; with none deployed, the map of the version an execution would deploy.
                async Task<JsonNode?> Map()
                {
                    if (!target.Deployed && target.Version is { } version)
                        try
                        {
                            return await grayspace.Get($"core/preview?version={Uri.EscapeDataString(version)}&scope={target.Scope ?? GraySpaceClient.DefaultScope}", ct);
                        }
                        catch (GraySpaceException)
                        {
                            // A GraySpace without the preview: its map, such as it is.
                        }
                    return await grayspace.Get("map", ct);
                }
            })
            .AddEndpointFilter<GraySpaceFilter>().Requires(Need.SignedIn).WithTags(tag);
}
