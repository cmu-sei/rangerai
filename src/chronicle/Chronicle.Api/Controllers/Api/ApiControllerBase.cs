// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Chronicle.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Chronicle.Api.Controllers.Api;

/// <summary>What every API controller shares: JSON in and out, and problem responses that carry a code.</summary>
[ApiController]
[Produces("application/json")]
public abstract class ApiControllerBase : ControllerBase
{
    /// <summary>A problem response, with <paramref name="code"/> for clients to switch on.</summary>
    protected ObjectResult Problem(int status, string code, string detail) =>
        new(new ProblemDetails { Status = status, Title = code, Detail = detail, Extensions = { ["code"] = code } })
        {
            StatusCode = status,
            ContentTypes = { "application/problem+json" }
        };

    /// <summary>Who is calling.</summary>
    protected Caller Caller => HttpContext.RequestServices.GetRequiredService<Access>().Of(HttpContext);

    /// <summary>The caller's rung on the record in the route, as <see cref="RequiresFilter"/> found it.</summary>
    protected Audience Rung => HttpContext.Items[Access.RungItem] is Audience rung ? rung : Audience.Participant;

    /// <summary>
    /// The author an entry is stored with. A person (or their agent) is the author, whatever the entry says, writing through
    /// Chronicle itself. Only an app with the Integration role names the author, for the person it writes for; the app is
    /// recorded as the caller (an API key's name, or the service account's client).
    /// </summary>
    protected Author AuthorFor(Author sent)
    {
        var caller = Caller;
        if (HttpContext.RequestServices.GetRequiredService<Access>().Mode == AuthMode.None)
            return sent;
        if (caller.NamesAuthors)
            return sent with { App = AppName(caller.User) };
        return new Author { App = "chronicle", Actor = caller.User, Via = caller.Agent ? Via.Agent : Via.Person };
    }

    /// <summary>Keycloak names a client's service account service-account-&lt;client&gt;; the app is the client.</summary>
    private static string AppName(string user) =>
        user.StartsWith("service-account-", StringComparison.Ordinal) ? user["service-account-".Length..] : user;

    /// <summary>Excon may write only what happened and what was learned; the rest is the Designers'.</summary>
    protected ObjectResult? PartRefused(Entry entry) =>
        Rung == Audience.Designer || entry.Part is Part.AsRun or Part.Lessons
            ? null
            : Problem(StatusCodes.Status403Forbidden, "PART_NOT_ALLOWED",
                "Exercise control writes as-run and lessons entries; the other parts are the Designers'.");

    /// <summary>404: there is no such Chronicle.</summary>
    protected ObjectResult ChronicleNotFound(string id) =>
        Problem(StatusCodes.Status404NotFound, "NOT_FOUND", $"There is no Chronicle '{id}'.");
}
