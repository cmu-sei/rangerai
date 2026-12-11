// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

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
/// the server's (<c>http://grayspace.local:8080</c>), and only ever the server's: a deployment named in it is dropped.
/// Each scenario then gets a deployment of its own there, named after the scenario, the first time it asks GraySpace
/// anything, and none somebody else made is ever used. They are saved only once
/// GraySpace answers with them (GET /deployments). It can't move to another server while
/// executions have deployments on this one. A router password given with them is saved too, and goes to GraySpace with
/// every deployment Mission Control makes there: each scenario's and each execution's.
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

                // GraySpace is connected as a server: a deployment in the address is dropped, and each scenario gets its own.
                var url = grayspace.SharedDeployment ? Address(body.Url!) : GraySpaceClient.Split(Address(body.Url!)).Server;
                var token = body.Token.Trim();
                var connection = await db.GraySpaceConnections.FirstOrDefaultAsync(ct);
                var sameServer = connection is not null && SameServer(connection.Url, url);
                var password = given ?? (sameServer ? connection!.RouterPassword : null);
                await grayspace.Check(url, token, ct);

                if (connection is not null && !SameServer(connection.Url, url) && await Executions.ExecutionRules.Active(db, ct) is { Count: > 0 } active)
                    return Executions.ExecutionRules.ActiveRuns(active, "move GraySpace to another server");
                if (connection is null)
                    db.GraySpaceConnections.Add(connection = new GraySpaceConnection());
                // The scenarios' deployments are on the server it was connected to: another server has none of them.
                if (!sameServer)
                    await db.Scenarios.Where(x => x.GraySpaceDeployment != null).ExecuteUpdateAsync(x => x.SetProperty(y => y.GraySpaceDeployment, (string?)null), ct);
                connection.Url = url;
                connection.Token = token;
                connection.RouterPassword = password;
                connection.ConnectedBy = Caller.From(http).User;
                connection.Connected = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                return Results.Ok(GraySpaceView.From(connection, answering: true));
            })
            .Requires(Need.Administrator).AddEndpointFilter<GraySpaceFilter>().WithTags(tag);

    private static bool SameServer(string a, string b) =>
        string.Equals(GraySpaceClient.Split(a).Server, GraySpaceClient.Split(b).Server, StringComparison.OrdinalIgnoreCase);

    /// <summary>The address without a trailing slash or /api/v1, which every call adds.</summary>
    private static string Address(string url)
    {
        var address = url.Trim().TrimEnd('/');
        return address.EndsWith("/api/v1", StringComparison.OrdinalIgnoreCase) ? address[..^"/api/v1".Length] : address;
    }
}
