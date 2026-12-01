// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Chronicle.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Chronicle.Api.Controllers.Api;

/// <summary>An administrator adds a Local user.</summary>
public sealed record PostUser(string? Username = null, string? Password = null, string? DisplayName = null, List<string>? Roles = null);

/// <summary>An administrator changes a Local user; anything left out stays as it is.</summary>
public sealed record PutUser(string? DisplayName = null, List<string>? Roles = null, bool? Disabled = null);

/// <summary>An administrator sets a Local user's password.</summary>
public sealed record PostUserPassword(string? Password = null);

/// <summary>
/// Local mode's users page: Administrators add users, disable them, reset passwords and assign roles. There is always an
/// enabled Administrator left. In the other modes there are no users here (404 NOT_LOCAL).
/// </summary>
[Route("api/users")]
[ApiExplorerSettings(IgnoreApi = true)]
[Requires(Need.ManageUsers)]
public sealed class UsersController(LocalUsers users, Microsoft.Extensions.Options.IOptions<LoginOptions> login) : ApiControllerBase
{
    [HttpGet]
    public IReadOnlyList<LocalUserView> List() => [.. users.List().Select(LocalUserView.Of)];

    [HttpPost]
    public IActionResult Create([FromBody] PostUser body)
    {
        if (body.Roles?.FirstOrDefault(r => AppRoles.Canonical(r) is null) is { } unknown)
            return UnknownRole(unknown);
        var result = users.Create(body.Username ?? "", body.Password ?? "", body.Roles ?? [], body.DisplayName);
        return result == UserChange.Done && users.Find(body.Username!) is { } user
            ? StatusCode(StatusCodes.Status201Created, LocalUserView.Of(user))
            : Refused(result, body.Username ?? "");
    }

    [HttpPut("{username}")]
    public IActionResult Update(string username, [FromBody] PutUser body)
    {
        if (body.Roles?.FirstOrDefault(r => AppRoles.Canonical(r) is null) is { } unknown)
            return UnknownRole(unknown);
        var result = users.Update(username, body.DisplayName, body.Roles, body.Disabled);
        return result == UserChange.Done && users.Find(username) is { } user ? Ok(LocalUserView.Of(user)) : Refused(result, username);
    }

    /// <summary>Sets the password, unlocks the user and ends their sessions.</summary>
    [HttpPost("{username}/password")]
    public IActionResult ResetPassword(string username, [FromBody] PostUserPassword body)
    {
        var result = users.ResetPassword(username, body.Password ?? "");
        return result == UserChange.Done ? NoContent() : Refused(result, username);
    }

    private ObjectResult UnknownRole(string role) =>
        Problem(StatusCodes.Status400BadRequest, "UNKNOWN_ROLE", $"'{role}' isn't a role. Roles are {string.Join(", ", AppRoles.All)}.");

    private ObjectResult Refused(UserChange result, string username) => result switch
    {
        UserChange.NotFound => Problem(StatusCodes.Status404NotFound, "NOT_FOUND", $"There is no user '{username}'."),
        UserChange.Exists => Problem(StatusCodes.Status409Conflict, "USER_EXISTS", $"There is already a user '{username}'."),
        UserChange.TooShort => Problem(StatusCodes.Status400BadRequest, "PASSWORD_TOO_SHORT",
            $"A password needs at least {login.Value.Local.MinPasswordLength} characters."),
        UserChange.BadUsername => Problem(StatusCodes.Status400BadRequest, "BAD_USERNAME", "A username is 1 to 100 characters, with no spaces."),
        UserChange.LastAdministrator => Problem(StatusCodes.Status409Conflict, "LAST_ADMINISTRATOR",
            "That would leave no enabled Administrator, and nobody could manage users. Make someone else an Administrator first."),
        _ => Problem(StatusCodes.Status400BadRequest, "REFUSED", "That change wasn't made.")
    };
}
