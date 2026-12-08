// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.Extensions.Options;
using ScenarioBuilder.Api.Domain;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints;

/// <summary>
/// Who is calling. With a sign-in (<c>Authorization:Mode</c> Local or Keycloak) the user is the session's (named by
/// <c>Authorization:UserClaim</c>: the Keycloak user, or the Local user's username) or the API key's name, with its
/// Crucible roles, and headers can't say otherwise. In None mode, everyone is an Administrator: the user is only named,
/// by the auth proxy's <c>X-Forwarded-User</c>, or is <c>dev</c> without one.
/// The agent's API client always sends <c>X-Via: agent</c>. That isn't security, since the agent acts as the
/// same user with the same roles, but the model can't set headers, so the authority rules built on it hold whichever
/// model runs.
/// </summary>
public record Caller(string User, Via Via)
{
    public const string DefaultUser = "dev";

    /// <summary>The person's Crucible roles; the agent acting for them has the same.</summary>
    public IReadOnlyList<string> Roles { get; init; } = [];

    public bool IsAgent => Via == Via.Agent;

    public bool Has(string role) => Roles.Contains(role);

    /// <summary>An Administrator acting as a person: the agent never manages the app.</summary>
    public bool IsAdmin => !IsAgent && Has(AppRoles.Administrator);

    /// <summary>Sees every scenario, and may deploy any.</summary>
    public bool SeesAll => Has(AppRoles.Administrator) || Has(AppRoles.RangeOperator);

    public bool CanCreateScenarios => Has(AppRoles.Administrator) || Has(AppRoles.ContentDeveloper);

    public static Caller From(HttpContext context)
    {
        var login = context.RequestServices.GetService<IOptions<LoginOptions>>()?.Value;
        var signedIn = login is { Active: true };
        var user = signedIn
            ? login!.UserOf(context.User) ?? throw new InvalidOperationException("No signed-in user: the endpoint should require one.")
            : context.Request.Headers["X-Forwarded-User"].ToString().Trim();
        var via = string.Equals(context.Request.Headers["X-Via"].ToString().Trim(), "agent", StringComparison.OrdinalIgnoreCase)
            ? Via.Agent
            : Via.Person;
        return new Caller(user.Length > 0 ? user : DefaultUser, via)
        {
            Roles = signedIn ? LoginOptions.RolesOf(context.User) : [AppRoles.Administrator]
        };
    }
}

/// <summary>Every error body. Messages are instructions to whoever acts next; the agent's tools pass them to the model.</summary>
public record ApiError(string Code, string Message);

public static class ErrorResults
{
    public static IResult NotFound(string code, string message) => Error(StatusCodes.Status404NotFound, code, message);

    public static IResult Conflict(string code, string message) => Error(StatusCodes.Status409Conflict, code, message);

    public static IResult BadRequest(string code, string message) => Error(StatusCodes.Status400BadRequest, code, message);

    public static IResult Unauthorized(string code, string message) => Error(StatusCodes.Status401Unauthorized, code, message);

    public static IResult Forbidden(string code, string message) => Error(StatusCodes.Status403Forbidden, code, message);

    public static IResult BadGateway(string code, string message) => Error(StatusCodes.Status502BadGateway, code, message);

    public static IResult NotImplemented(string code, string message) => Error(StatusCodes.Status501NotImplemented, code, message);

    public static IResult Unprocessable(string code, string message) => Error(StatusCodes.Status422UnprocessableEntity, code, message);

    public static IResult TooLarge(string code, string message) => Error(StatusCodes.Status413PayloadTooLarge, code, message);

    public static IResult Unsupported(string code, string message) => Error(StatusCodes.Status415UnsupportedMediaType, code, message);

    private static IResult Error(int status, string code, string message) => Results.Json(new ApiError(code, message), statusCode: status);
}
