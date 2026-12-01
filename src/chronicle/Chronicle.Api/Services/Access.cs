// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Security.Claims;
using Chronicle.Api.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace Chronicle.Api.Services;

/// <summary>What Chronicle lets a caller do beyond reading the records they hold a rung on. <c>/api/me</c> lists them.</summary>
public static class Permissions
{
    /// <summary>Start a Chronicle (and check one): Administrator, Content Developer, Integration.</summary>
    public const string CreateRecords = "CreateRecords";

    /// <summary>Publish entries on others' behalf, naming their author: Integration.</summary>
    public const string PublishEntries = "PublishEntries";

    /// <summary>The users page, in Local mode: Administrator.</summary>
    public const string ManageUsers = "ManageUsers";

    /// <summary>A rung on every record: Administrator and Integration (Designer), Range Operator (Excon).</summary>
    public const string ReadAllRecords = "ReadAllRecords";
}

/// <summary>
/// Who is calling. In None mode the caller is an Administrator named by the auth proxy's <c>X-Forwarded-User</c>, or
/// <c>Authorization:DefaultUser</c> (default admin); nothing is enforced there, so authors are taken as sent.
/// </summary>
public sealed record Caller(string User, IReadOnlyList<string> Roles, bool Agent, bool NamesAuthors)
{
    public bool Has(string role) => Roles.Contains(role);

    /// <summary>The rung every record gives this caller through their roles, if any.</summary>
    public Audience? RoleRung =>
        Has(AppRoles.Administrator) || Has(AppRoles.Integration) ? Audience.Designer
        : Has(AppRoles.RangeOperator) ? Audience.Excon
        : null;
}

/// <summary>Callers, their permissions, and their rung on each record.</summary>
public sealed class Access(MembershipStore members, IOptions<LoginOptions> login, IConfiguration config)
{
    public const string RungItem = "chronicle.rung";

    public AuthMode Mode => login.Value.CurrentMode;

    public Caller Of(HttpContext http)
    {
        var agent = string.Equals(http.Request.Headers["X-Via"].ToString().Trim(), "agent", StringComparison.OrdinalIgnoreCase);
        if (Mode == AuthMode.None)
        {
            var named = http.Request.Headers["X-Forwarded-User"].ToString().Trim();
            return new Caller(named.Length > 0 ? named : config["Authorization:DefaultUser"] ?? "admin", [AppRoles.Administrator], agent, true);
        }
        var roles = LoginOptions.RolesOf(http.User);
        return new Caller(login.Value.UserOf(http.User) ?? "", roles, agent, roles.Contains(AppRoles.Integration));
    }

    public IReadOnlyList<string> PermissionsOf(Caller caller)
    {
        var granted = new List<string>();
        if (caller.Has(AppRoles.Administrator) || caller.Has(AppRoles.ContentDeveloper) || caller.Has(AppRoles.Integration))
            granted.Add(Permissions.CreateRecords);
        if (caller.Has(AppRoles.Integration))
            granted.Add(Permissions.PublishEntries);
        if (caller.Has(AppRoles.Administrator) && Mode == AuthMode.Local)
            granted.Add(Permissions.ManageUsers);
        if (caller.RoleRung is not null)
            granted.Add(Permissions.ReadAllRecords);
        return granted;
    }

    /// <summary>The highest audience <paramref name="caller"/> reads on the record: their membership or their roles' rung.</summary>
    public Audience? RungOf(Caller caller, string chronicleId)
    {
        var member = caller.User.Length > 0 ? members.RungOf(chronicleId, caller.User) : null;
        var role = caller.RoleRung;
        return member is null ? role : role is null ? member : (Audience)Math.Max((int)member, (int)role);
    }
}

/// <summary>What an endpoint needs. Every non-anonymous action says one, and <see cref="RequiresFilter"/> enforces it.</summary>
public enum Need
{
    /// <summary>A signed-in caller (anyone, in None mode).</summary>
    SignedIn,

    /// <summary><see cref="Permissions.CreateRecords"/>.</summary>
    CreateRecords,

    /// <summary><see cref="Permissions.ManageUsers"/>, in Local mode.</summary>
    ManageUsers,

    /// <summary>Any rung on the record named by the route's chronicleId (or id).</summary>
    Participant,

    /// <summary>Excon or Designer on the record.</summary>
    Excon,

    /// <summary>Designer on the record.</summary>
    Designer
}

[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class RequiresAttribute(Need need) : Attribute
{
    public Need Need { get; } = need;
}

/// <summary>
/// Enforces each action's <see cref="RequiresAttribute"/>. An action with neither that nor AllowAnonymous is refused, so a
/// new endpoint can't be open by mistake. For a record, a caller with no rung gets 404 (as if it weren't there); a rung too
/// low gets 403. Reads that take an audience are capped at the caller's rung: asking for more is 403
/// AUDIENCE_NOT_ALLOWED, and asking for none gets the rung itself.
/// </summary>
public sealed class RequiresFilter(Access access, ChronicleStore store) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var endpoint = context.HttpContext.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is not null)
        {
            await next();
            return;
        }
        if (endpoint?.Metadata.GetOrderedMetadata<RequiresAttribute>().LastOrDefault() is not { } requires)
        {
            context.Result = Refuse(StatusCodes.Status500InternalServerError, "NO_REQUIREMENT", "This endpoint doesn't say who may call it, so nobody may.");
            return;
        }
        var caller = access.Of(context.HttpContext);
        switch (requires.Need)
        {
            case Need.SignedIn:
                break;
            case Need.CreateRecords when !access.PermissionsOf(caller).Contains(Permissions.CreateRecords):
                context.Result = Refuse(StatusCodes.Status403Forbidden, "NOT_ALLOWED",
                    "Starting a Chronicle takes the Content Developer, Integration or Administrator role.");
                return;
            case Need.ManageUsers when access.Mode != AuthMode.Local:
                context.Result = Refuse(StatusCodes.Status404NotFound, "NOT_LOCAL", "Users are kept by Chronicle only in Local mode (Authorization:Mode).");
                return;
            case Need.ManageUsers when !access.PermissionsOf(caller).Contains(Permissions.ManageUsers):
                context.Result = Refuse(StatusCodes.Status403Forbidden, "NOT_ALLOWED", "Managing users takes the Administrator role.");
                return;
            case Need.Participant or Need.Excon or Need.Designer:
                var id = context.RouteData.Values["chronicleId"]?.ToString() ?? context.RouteData.Values["id"]?.ToString();
                if (id is null || store.Get(id) is null)
                    break; // the action answers 404
                if (access.RungOf(caller, id) is not { } rung)
                {
                    context.Result = Refuse(StatusCodes.Status404NotFound, "NOT_FOUND", $"There is no Chronicle '{id}'.");
                    return;
                }
                var needed = requires.Need switch { Need.Designer => Audience.Designer, Need.Excon => Audience.Excon, _ => Audience.Participant };
                if (rung < needed)
                {
                    context.Result = Refuse(StatusCodes.Status403Forbidden, "NOT_ALLOWED",
                        $"This takes {Name(needed)} on Chronicle '{id}', and you read it as {Name(rung)}.");
                    return;
                }
                context.HttpContext.Items[Access.RungItem] = rung;
                context.HttpContext.Response.Headers[RungHeader] = Name(rung);
                foreach (var view in context.ActionArguments.Values.OfType<ViewQuery>())
                {
                    if (view.Audience > rung)
                    {
                        context.Result = Refuse(StatusCodes.Status403Forbidden, "AUDIENCE_NOT_ALLOWED",
                            $"You read Chronicle '{id}' as {Name(rung)}, so you can't ask for {Name(view.Audience.Value)}.");
                        return;
                    }
                    view.Audience ??= rung;
                }
                break;
        }
        await next();
    }

    /// <summary>The caller's rung on the record a response is about.</summary>
    public const string RungHeader = "X-Chronicle-Rung";

    public static string Name(Audience audience) => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(audience.ToString());

    private static ObjectResult Refuse(int status, string code, string detail) =>
        new(new ProblemDetails { Status = status, Title = code, Detail = detail, Extensions = { ["code"] = code } })
        {
            StatusCode = status,
            ContentTypes = { "application/problem+json" }
        };
}
