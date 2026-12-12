// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;

namespace MissionControl.Api.Infrastructure;

/// <summary>
/// One call Mission Control made to GraySpace: when, what it asked (its body, if any), and what came back: the status
/// and body, or why there was no answer. <see cref="Scenario"/> is the scenario whose request made it, none for an
/// execution's steps, which run on their own; <see cref="Deployment"/> is the GraySpace deployment it went to, none
/// for the server's own routes. <see cref="Operation"/> is the same for every call one request (or one background
/// step) made, and <see cref="Attempt"/> counts the tries of a call that was repeated.
/// </summary>
public sealed record GraySpaceCall(long Id, DateTime At, string Method, string Url, string? Deployment, int? Scenario, int? Status, long Milliseconds,
    string? Request, string? Response, string? Error, string? Operation = null, int Attempt = 1);

/// <summary>
/// The last <see cref="Capacity"/> calls to GraySpace, kept in memory for an administrator to read when a deployment
/// doesn't do what was expected (GET /api/grayspace/calls). Nothing is written to disk and a restart empties it.
/// Bodies are cut to <see cref="BodyLimit"/> characters, and anything named like a password, token or secret is
/// blanked before it is kept, so the log never holds GraySpace's token, a router password or a role's credentials.
/// </summary>
public sealed class GraySpaceCallLog
{
    public const int Capacity = 500;
    public const int BodyLimit = 20_000;

    private readonly LinkedList<GraySpaceCall> calls = new();
    private long next;

    public void Add(DateTime at, string method, string url, int? scenario, int? status, long milliseconds, string? request, string? response, string? error,
        string? operation = null, int attempt = 1)
    {
        var call = new GraySpaceCall(Interlocked.Increment(ref next), at, method, url, DeploymentOf(url), scenario, status, milliseconds, Kept(request), Kept(response), error, operation, attempt);
        lock (calls)
        {
            calls.AddLast(call);
            if (calls.Count > Capacity)
                calls.RemoveFirst();
        }
    }

    /// <summary>The newest calls first: those a scenario's requests made or that went to one of <paramref name="deployments"/>; all of them when both are left out.</summary>
    public List<GraySpaceCall> Read(int? scenario, IReadOnlyCollection<string>? deployments, int limit)
    {
        lock (calls)
            return calls.Reverse()
                .Where(c => (scenario is null && deployments is null) || (scenario is not null && c.Scenario == scenario)
                    || (c.Deployment is not null && deployments?.Contains(c.Deployment) == true))
                .Take(limit).ToList();
    }

    private static string? DeploymentOf(string url)
    {
        const string marker = "/deployments/";
        var at = url.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (at < 0)
            return null;
        var id = url[(at + marker.Length)..];
        var end = id.IndexOfAny(['/', '?']);
        return end < 0 ? id : id[..end];
    }

    /// <summary>A body as it is kept: secrets blanked when it is JSON, and cut short.</summary>
    private static string? Kept(string? body)
    {
        if (string.IsNullOrEmpty(body))
            return null;
        try
        {
            var json = JsonNode.Parse(body);
            Blank(json);
            body = json?.ToJsonString() ?? body;
        }
        catch (System.Text.Json.JsonException)
        {
            // Not JSON (a job's log): kept as it is.
        }
        return body.Length > BodyLimit ? body[..BodyLimit] + $"… ({body.Length - BodyLimit} more characters)" : body;
    }

    private static void Blank(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var key in o.Select(p => p.Key).ToList())
                    if (Secret(key) && o[key] is JsonValue)
                        o[key] = "•••";
                    else
                        Blank(o[key]);
                break;
            case JsonArray a:
                foreach (var item in a)
                    Blank(item);
                break;
        }
    }

    private static bool Secret(string key) =>
        key.Contains("password", StringComparison.OrdinalIgnoreCase) || key.Contains("token", StringComparison.OrdinalIgnoreCase)
        || key.Contains("secret", StringComparison.OrdinalIgnoreCase) || key.Contains("credential", StringComparison.OrdinalIgnoreCase);
}
