// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

namespace MissionControl.Api.Endpoints;

/// <summary>One of the Ranger apps, for the top bar's switcher; unlinked without a URL.</summary>
public record RangerApp(string Id, string Name, string? Url);

/// <summary>
/// What each app is called, as <c>Apps</c> in appsettings.json lists them: an app publishes to Chronicle under its id
/// (<c>ghosts</c>), and a person reads its name (GHOSTS). An app the settings don't list keeps the name it published as.
/// </summary>
public sealed class AppNames(IConfiguration config)
{
    private readonly Dictionary<string, string> names = (config.GetSection("Apps").Get<List<RangerApp>>() ?? [])
        .Where(a => !string.IsNullOrWhiteSpace(a.Id) && !string.IsNullOrWhiteSpace(a.Name))
        .GroupBy(a => a.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Name, StringComparer.OrdinalIgnoreCase);

    public string Of(string by) => names.GetValueOrDefault(by.Trim(), by);
}

/// <summary>GET /apps — the Ranger apps, for the top bar's switcher, as <c>Apps</c> in appsettings.json lists them.</summary>
public class AppsEndpoint : IEndpoint
{
    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapGet("/apps", (IConfiguration config) => config.GetSection("Apps").Get<List<RangerApp>>() ?? [])
            .AllowAnonymous()
            .WithTags("Apps");
}
