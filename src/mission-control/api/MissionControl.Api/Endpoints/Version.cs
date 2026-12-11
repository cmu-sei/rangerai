// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Reflection;

namespace MissionControl.Api.Endpoints;

/// <summary>The release number, and the commit this build was made from (seven characters), when the build was told it.</summary>
public record VersionView(string Version, string? Commit);

/// <summary>
/// GET /version — the API's release number (<c>Version</c> in the csproj) and the commit its image was built from,
/// both shown in the UI's footer. The number stays the same from one image to the next; the commit doesn't, so it
/// tells which build is running.
/// </summary>
public class VersionEndpoint : IEndpoint
{
    // The informational version is "<number>+<commit>" when the build was given the commit (the image's COMMIT
    // build argument, as SourceRevisionId), and the number alone otherwise.
    private static readonly string[] Parts =
        (typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0")
            .Split('+', 2);

    private static readonly VersionView View = new(Parts[0], Parts.Length > 1 && Parts[1].Length > 0 ? Parts[1][..Math.Min(7, Parts[1].Length)] : null);

    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/version", () => View)
            .AllowAnonymous()
            .WithTags("Version");
}
