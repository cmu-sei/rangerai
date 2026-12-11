// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.GraySpace;

/// <summary>
/// GraySpace's address and token, and the root password its cores' containers get (<c>router_password</c>) in the
/// deployments Mission Control makes. Left out, the password saved for the same server is kept.
/// </summary>
public record ConnectGraySpace(string? Url, string? Token, string? RouterPassword = null);

/// <summary>
/// PUT /grayspace — an admin connects GraySpace, or moves it, by its address and its GRAYSPACE_API_TOKEN. The address is
/// the server's (<c>http://grayspace.local:8080</c>): Mission Control then makes a deployment of its own there, marked
/// <see cref="Marker"/>, or takes the one it made before, and never one somebody else made. Nothing is deployed in it:
/// it is where Mission Control reads what GraySpace offers and has enclaves checked. An address that names a
/// deployment (<c>.../deployments/abc</c>) connects that one instead. They are saved only once GraySpace answers
/// GET /deployments/{id} with them, which it does with or without a deployed core. It can't move to another server
/// while executions have deployments on this one. A router password given with them is saved too, and goes to GraySpace
/// with every deployment Mission Control makes there, its own and each execution's.
/// </summary>
public class ConnectEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPut("/grayspace", async (ConnectGraySpace body, HttpContext http, BuilderDb db, GraySpaceClient grayspace, CancellationToken ct) =>
            {
                if (!Uri.TryCreate(body.Url?.Trim(), UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https"))
                    return ErrorResults.BadRequest("URL_INVALID", "Give GraySpace's address in full, starting with http:// or https://, such as http://grayspace.local:8080.");
                if (string.IsNullOrWhiteSpace(body.Token))
                    return ErrorResults.BadRequest("TOKEN_REQUIRED", "Give GraySpace's token: its GRAYSPACE_API_TOKEN.");

                var given = string.IsNullOrEmpty(body.RouterPassword) ? null : body.RouterPassword;
                // GraySpace's own rule: Proxmox refuses a container password under 5 characters, and control characters break its files.
                if (given is not null && (given.Length < 5 || given.Any(char.IsControl)))
                    return ErrorResults.BadRequest("ROUTER_PASSWORD_INVALID", "A router password has 5 characters or more, and no control characters.");

                var url = Address(body.Url!);
                var token = body.Token.Trim();
                var connection = await db.GraySpaceConnections.FirstOrDefaultAsync(ct);
                var kept = connection is not null && SameServer(connection.Url, url) ? connection.RouterPassword : null;
                var password = given ?? kept;
                if (GraySpaceClient.Split(url).Deployment is null)
                    url = $"{url}/deployments/{Uri.EscapeDataString(await Own(grayspace, url, token, password, changed: given is not null && given != kept, ct))}";
                await grayspace.Check(url, token, ct);

                if (connection is not null && !SameServer(connection.Url, url) && await Executions.ExecutionRules.Active(db, ct) is { Count: > 0 } active)
                    return Executions.ExecutionRules.ActiveRuns(active, "move GraySpace to another server");
                if (connection is null)
                    db.GraySpaceConnections.Add(connection = new GraySpaceConnection());
                connection.Url = url;
                connection.Token = token;
                connection.RouterPassword = password;
                connection.ConnectedBy = Caller.From(http).User;
                connection.Connected = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                return Results.Ok(GraySpaceView.From(connection, answering: true));
            })
            .Requires(Need.Administrator).AddEndpointFilter<GraySpaceFilter>().WithTags(tag);

    /// <summary>The description that marks a deployment as the one Mission Control made for itself.</summary>
    public const string Marker = "Mission Control";

    /// <summary>How many deployment IDs GraySpace may have taken before the connection gives up.</summary>
    private const int IdAttempts = 10;

    private const string IdLetters = "abcdefghijklmnopqrstuvwxyz0123456789";

    /// <summary>
    /// The ID of Mission Control's own deployment on the server at <paramref name="server"/>: the one it made before,
    /// else a new one, <c>mc</c> or <c>mc</c> and two letters or digits when that is taken (an ID is 1 to 4 characters).
    /// </summary>
    private static async Task<string> Own(GraySpaceClient grayspace, string server, string token, string? routerPassword, bool changed, CancellationToken ct)
    {
        var deployments = JsonNode.Parse(await grayspace.Send(server, token, HttpMethod.Get, "deployments", null, ct)) as JsonArray ?? [];
        if (deployments.FirstOrDefault(d => (string?)d?["description"] == Marker)?["id"] is JsonValue made && made.TryGetValue(out string? mine) && mine.Length > 0)
        {
            if (changed)
                try
                {
                    await grayspace.Send(server, token, HttpMethod.Patch, $"deployments/{Uri.EscapeDataString(mine)}", new JsonObject { ["router_password"] = routerPassword }, ct);
                }
                catch (GraySpaceException e) when (e.Upstream == StatusCodes.Status409Conflict)
                {
                    // Something is deployed there, so its password stays; the deployments made from now on get the new one.
                }
            return mine;
        }
        for (var attempt = 0; attempt < IdAttempts; attempt++)
        {
            var id = attempt == 0 ? "mc" : "mc" + RandomNumberGenerator.GetString(IdLetters, 2);
            try
            {
                await grayspace.Send(server, token, HttpMethod.Post, "deployments",
                    GraySpaceClient.NewDeployment(id, "Mission Control", Marker, routerPassword), ct);
                return id;
            }
            catch (GraySpaceException e) when (e.Upstream == StatusCodes.Status409Conflict)
            {
                // Taken by somebody else's deployment: another ID.
            }
        }
        throw new GraySpaceException(StatusCodes.Status409Conflict, "DEPLOYMENT_IDS_TAKEN",
            $"GraySpace at {server} had {IdAttempts} deployment IDs taken in a row. Connect again.");
    }

    private static bool SameServer(string a, string b) =>
        string.Equals(GraySpaceClient.Split(a).Server, GraySpaceClient.Split(b).Server, StringComparison.OrdinalIgnoreCase);

    /// <summary>The address without a trailing slash or /api/v1, which every call adds.</summary>
    private static string Address(string url)
    {
        var address = url.Trim().TrimEnd('/');
        return address.EndsWith("/api/v1", StringComparison.OrdinalIgnoreCase) ? address[..^"/api/v1".Length] : address;
    }
}
