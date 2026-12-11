// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Chronicle.Api.Controllers.Api;

/// <summary>The API's release number.</summary>
/// <summary>The release number, and the commit this build was made from (seven characters), when the build was told it.</summary>
public sealed record VersionView(string Version, string? Commit);

/// <summary>
/// GET /api/version — the API's release number (<c>Version</c> in the csproj), shown in the UI's footer, as Scenario
/// Builder's is. Open, so the footer shows it before sign-in.
/// </summary>
[Route("api/version")]
[AllowAnonymous]
public sealed class VersionController : ApiControllerBase
{
    // The informational version is "<number>+<commit>" when the build was given the commit (the image's COMMIT
    // build argument, as SourceRevisionId), and the number alone otherwise.
    private static readonly string[] Parts =
        (typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0")
            .Split('+', 2);

    private static readonly VersionView View = new(Parts[0], Parts.Length > 1 && Parts[1].Length > 0 ? Parts[1][..Math.Min(7, Parts[1].Length)] : null);

    [HttpGet]
    [ProducesResponseType<VersionView>(StatusCodes.Status200OK)]
    public VersionView Get() => View;
}
