// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.Extensions.Options;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Users;

public record CreateUser(string? Username, string? Password, string? DisplayName, List<string>? Roles);

public record UpdateUser(string? DisplayName, List<string>? Roles, bool? Disabled);

public record ResetPassword(string? Password);

/// <summary>GET /users — Local mode's users, for an Administrator's users page.</summary>
public class ListUsersEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/users", (IOptions<LoginOptions> login, LocalUsers users) =>
                UserRules.NotLocal(login) ?? Results.Ok(users.List().Select(LocalUserView.Of)))
            .Requires(Need.Administrator).WithTags(tag);
}

/// <summary>POST /users — an Administrator adds a user.</summary>
public class CreateUserEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/users", (CreateUser body, IOptions<LoginOptions> login, LocalUsers users) =>
            {
                if (UserRules.NotLocal(login) is { } notLocal)
                    return notLocal;
                if (UserRules.UnknownRole(body.Roles) is { } unknown)
                    return unknown;
                var result = users.Create(body.Username ?? "", body.Password ?? "", body.Roles ?? [], body.DisplayName);
                return result == UserChange.Done
                    ? Results.Created($"/api/users/{Uri.EscapeDataString(body.Username!.Trim())}", LocalUserView.Of(users.Find(body.Username!)!))
                    : UserRules.Error(result, login, body.Username);
            })
            .Requires(Need.Administrator).WithTags(tag);
}

/// <summary>PUT /users/{username} — an Administrator renames a user, sets their roles, or disables or enables them.</summary>
public class UpdateUserEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPut("/users/{username}", (string username, UpdateUser body, IOptions<LoginOptions> login, LocalUsers users) =>
            {
                if (UserRules.NotLocal(login) is { } notLocal)
                    return notLocal;
                if (UserRules.UnknownRole(body.Roles) is { } unknown)
                    return unknown;
                var result = users.Update(username, body.DisplayName, body.Roles, body.Disabled);
                return result == UserChange.Done ? Results.Ok(LocalUserView.Of(users.Find(username)!)) : UserRules.Error(result, login, username);
            })
            .Requires(Need.Administrator).WithTags(tag);
}

/// <summary>POST /users/{username}/password — an Administrator sets a user's password. It unlocks them and ends their sessions.</summary>
public class ResetPasswordEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/users/{username}/password", (string username, ResetPassword body, IOptions<LoginOptions> login, LocalUsers users) =>
            {
                if (UserRules.NotLocal(login) is { } notLocal)
                    return notLocal;
                var result = users.ResetPassword(username, body.Password ?? "");
                return result == UserChange.Done ? Results.NoContent() : UserRules.Error(result, login, username);
            })
            .Requires(Need.Administrator).WithTags(tag);
}

internal static class UserRules
{
    public static IResult? NotLocal(IOptions<LoginOptions> login) =>
        login.Value.CurrentMode == AuthMode.Local
            ? null
            : ErrorResults.NotFound("NOT_LOCAL", "Users are kept here only in Local mode (Authorization:Mode); otherwise Keycloak keeps them.");

    public static IResult? UnknownRole(IEnumerable<string>? roles) =>
        roles?.FirstOrDefault(r => AppRoles.Canonical(r) is null) is { } unknown
            ? ErrorResults.BadRequest("ROLE_UNKNOWN", $"'{unknown}' isn't a role. Roles: {string.Join(", ", AppRoles.All)}.")
            : null;

    public static IResult Error(UserChange result, IOptions<LoginOptions> login, string? username) => result switch
    {
        UserChange.NotFound => ErrorResults.NotFound("NOT_FOUND", $"There is no user {username}."),
        UserChange.Exists => ErrorResults.Conflict("USER_EXISTS", $"There is already a user {username?.Trim()}."),
        UserChange.TooShort => ErrorResults.BadRequest("PASSWORD_TOO_SHORT", $"A password needs at least {login.Value.Local.MinPasswordLength} characters."),
        UserChange.BadUsername => ErrorResults.BadRequest("BAD_USERNAME", "A username needs 1 to 100 characters, with no spaces."),
        UserChange.LastAdministrator => ErrorResults.Conflict("LAST_ADMINISTRATOR",
            "That would leave no enabled Administrator, and nobody could manage users. Make someone else an Administrator first."),
        _ => throw new InvalidOperationException($"{result} isn't an error.")
    };
}
