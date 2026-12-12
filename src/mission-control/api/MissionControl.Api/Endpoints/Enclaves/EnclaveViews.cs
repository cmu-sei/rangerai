// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MissionControl.Api.Domain;
using MissionControl.Api.Endpoints.GraySpace;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Enclaves;

/// <summary>A scenario's enclave: its enclave spec as GraySpace takes it, the version last saved, and the last instance and job.</summary>
public record EnclaveView(JsonNode Spec, string? Version, string? InstanceId, string? JobId, string? UpdatedBy, DateTime? Updated)
{
    public static EnclaveView From(Enclave e) =>
        new(JsonNode.Parse(e.Spec)!, e.Version, e.InstanceId, e.JobId, e.Id == 0 ? null : e.UpdatedBy, e.Id == 0 ? null : e.Updated);
}

/// <summary>What GraySpace answered an enclave action, and the enclave after it.</summary>
public record EnclaveAnswer(EnclaveView Enclave, JsonNode? GraySpace);

public static partial class EnclaveRules
{
    /// <summary>The scenario's enclave, or a new one named from the scenario, stored once something changes it. Null when there's no such scenario.</summary>
    public static async Task<Enclave?> Find(BuilderDb db, int scenarioId, CancellationToken ct)
    {
        if (await db.Enclaves.FirstOrDefaultAsync(e => e.ScenarioId == scenarioId, ct) is { } enclave)
            return enclave;
        return await db.Scenarios.FindAsync([scenarioId], ct) is { } scenario
            ? new Enclave { ScenarioId = scenarioId, Spec = NewSpec(scenario).ToJsonString() }
            : null;
    }

    /// <summary>Records who changed the enclave and when, adding it if it's new. The caller saves.</summary>
    public static void Touch(BuilderDb db, Enclave enclave, HttpContext http)
    {
        if (enclave.Id == 0)
            db.Enclaves.Add(enclave);
        enclave.UpdatedBy = Caller.From(http).User;
        enclave.Updated = DateTime.UtcNow;
    }

    /// <summary>The enclave's spec. A draft saved as <c>kind: Slice</c>, the name GraySpace dropped after 1.7.0, reads as <c>Enclave</c>.</summary>
    public static JsonObject Spec(Enclave enclave)
    {
        var spec = JsonNode.Parse(enclave.Spec)!.AsObject();
        if ((string?)spec["kind"] == "Slice")
            spec["kind"] = "Enclave";
        return spec;
    }

    /// <summary>The enclave's slug; null when the enclave has no name.</summary>
    public static string? Slug(Enclave enclave) =>
        Spec(enclave)["slug"] is JsonValue v && v.TryGetValue(out string? slug) && slug.Trim().Length > 0 ? slug.Trim() : null;

    /// <summary>
    /// Gives the spec what GraySpace needs to tell it from others, where it lacks it or has what GraySpace won't take:
    /// its API version and kind, its name (the scenario's slug) and its hostname prefix (from the slug). Returns what
    /// it set, in words.
    /// </summary>
    public static List<string> Identify(JsonObject spec, Scenario scenario)
    {
        var set = new List<string>();
        var fresh = NewSpec(scenario);
        spec["apiVersion"] = "grayspace/v1";
        if ((string?)(spec["kind"] as JsonValue) is not ("Enclave" or "Slice"))
            spec["kind"] = "Enclave";
        var slug = spec["slug"] is JsonValue s && s.TryGetValue(out string? given) ? given.Trim() : "";
        if (!SlugPattern().IsMatch(slug) || slug == "base")
        {
            var made = WorldParser.SlugOf(slug.Length > 0 ? slug : (string)fresh["slug"]!, 63);
            spec["slug"] = made is "x" or "base" ? $"scenario-{scenario.Id}" : made;
            set.Add($"The enclave is named {(string?)spec["slug"]} on GraySpace.");
        }
        else if (slug != (string?)(spec["slug"] as JsonValue))
            spec["slug"] = slug;
        var prefix = spec["prefix"] is JsonValue p && p.TryGetValue(out string? had) ? had.Trim() : "";
        if (!PrefixPattern().IsMatch(prefix))
        {
            var letters = NotPrefix().Replace(prefix.ToLowerInvariant(), "").TrimStart("0123456789".ToCharArray());
            spec["prefix"] = letters.Length > 0 ? letters[..Math.Min(8, letters.Length)] : (string)fresh["prefix"]!;
            set.Add($"Its hostnames start with {(string?)spec["prefix"]}.");
        }
        else if (prefix != (string?)(spec["prefix"] as JsonValue))
            spec["prefix"] = prefix;
        if (spec["description"] is not JsonValue d || !d.TryGetValue(out string? _))
            spec["description"] = EnclaveDrafter.OneLine(scenario.Name, 120);
        if (spec["owner"] is not (null or JsonValue))
            spec["owner"] = "mission-control";
        return set;
    }

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$")]
    private static partial Regex SlugPattern();

    [GeneratedRegex(@"^[a-z][a-z0-9]{0,7}$")]
    private static partial Regex PrefixPattern();

    public static IResult Unnamed() => ErrorResults.BadRequest("ENCLAVE_NAME_REQUIRED", "Give the enclave a name under Enclave first.");

    /// <summary>Stores the draft on GraySpace as a version (the same one again when nothing changed) and records it.</summary>
    public static async Task<JsonNode?> Save(GraySpaceClient grayspace, Enclave enclave, string slug, CancellationToken ct)
    {
        // Names written for people ("IT Network") go to GraySpace as names it takes, and stay that way in the draft.
        var spec = Spec(enclave);
        if (EnclaveDrafter.Names(spec).Count > 0)
            enclave.Spec = spec.ToJsonString();
        var result = await grayspace.Json(HttpMethod.Put, $"enclaves/{Uri.EscapeDataString(slug)}", spec, ct);
        // Saved means GraySpace said which version it is: an answer without one is not taken as saved.
        if (result?["version"] is not JsonValue version || !version.TryGetValue(out string? named) || named.Length == 0)
            throw new GraySpaceException(StatusCodes.Status502BadGateway, "GRAYSPACE_UNEXPECTED",
                "GraySpace answered the enclave's save without saying which version it is, so Mission Control can't say it was saved. Try again.");
        enclave.Version = named;
        return result;
    }

    /// <summary>
    /// Why this enclave can't be built, as a refusal; null when it can. Asked before anything is sent to be deployed:
    /// first GraySpace's rules as Mission Control knows them (<see cref="EnclaveChecker"/>), which need no GraySpace,
    /// then GraySpace's own check, which knows what is taken and what room there is. An enclave GraySpace couldn't be
    /// asked about isn't deployed either: nobody finds out it can't be built from a failed deployment. The spec may be
    /// changed on the way, by what GraySpace found; <paramref name="changes"/> takes what was changed, in words.
    /// </summary>
    private const string Next = "Fix these in the sections below, or give the scenario's network answers more detail and use Draft from scenario.";

    /// <summary>The first half of <see cref="Unbuildable"/>, which needs no GraySpace: asked before the enclave is so much as saved there.</summary>
    public static IResult? Refused(JsonObject spec, JsonObject? capabilities) =>
        capabilities is not null && EnclaveChecker.Problems(spec, capabilities) is { Count: > 0 } problems
            ? Results.Json(new GraySpaceError("ENCLAVE_INVALID",
                $"GraySpace can't build this enclave, so nothing was sent to it: {string.Join("; ", problems.Select(p => $"{p.Path}: {p.Message}"))}. {Next}",
                new JsonArray(problems.Select(p => (JsonNode)new JsonObject { ["code"] = p.Code, ["severity"] = "error", ["path"] = p.Path, ["message"] = p.Message }).ToArray())),
                statusCode: StatusCodes.Status422UnprocessableEntity)
            : null;

    public static async Task<IResult?> Unbuildable(GraySpaceClient grayspace, JsonObject spec, JsonObject? capabilities, string slug, string prefix, CancellationToken ct,
        List<string>? changes = null, EnclaveDraftOptions? options = null)
    {
        // GraySpace's findings are acted on where they leave one thing to do (EnclaveDrafter.Heed), and it is asked again.
        for (var round = 0; ; round++)
        {
            if (Refused(spec, capabilities) is { } refused)
                return refused;
            JsonNode? check;
            try
            {
                var query = await grayspace.Undeployed("core", ct);
                check = await grayspace.Json(HttpMethod.Post,
                    $"enclaves/{Uri.EscapeDataString(slug)}/validate{query}{(query.Length == 0 ? "?" : "&")}instance={Uri.EscapeDataString(prefix)}", spec, ct);
            }
            catch (GraySpaceException e)
            {
                return Results.Json(new GraySpaceError("ENCLAVE_UNCHECKED",
                    $"GraySpace wouldn't check this enclave, so nothing was deployed: {e.Message}", e.Detail), statusCode: StatusCodes.Status502BadGateway);
            }
            // Checked means GraySpace said what it found: an answer that doesn't is no check.
            if (check is not JsonObject || check["findings"] is not JsonArray findings)
                return Results.Json(new GraySpaceError("ENCLAVE_UNCHECKED",
                    "GraySpace's check of this enclave came back without its findings, so nothing was deployed. Try again.", check?.DeepClone()),
                    statusCode: StatusCodes.Status502BadGateway);
            var errors = findings.OfType<JsonObject>().Where(f => (string?)f["severity"] == "error").ToList();
            if (errors.Count == 0)
                return null;
            var heeded = round < 3 ? EnclaveDrafter.Heed(spec, findings) : [];
            if (heeded.Count == 0)
                return Results.Json(new GraySpaceError("ENCLAVE_INVALID",
                    $"GraySpace can't build this enclave, so nothing was deployed: {string.Join("; ", errors.Select(f => $"{(string?)f["path"]}: {(string?)f["message"]}"))}. {Next}",
                    findings.DeepClone()), statusCode: StatusCodes.Status422UnprocessableEntity);
            changes?.AddRange(heeded);
            if (capabilities is not null)
                changes?.AddRange(EnclaveDrafter.Repair(spec, capabilities, options));
        }
    }

    public static string? JobOf(JsonNode? accepted) => (string?)accepted?["job"]?["id"];

    /// <summary>A new enclave: the scenario's slug and name, and a hostname prefix from the slug.</summary>
    private static JsonObject NewSpec(Scenario scenario)
    {
        var slug = scenario.Slug.Length > 63 ? scenario.Slug[..63].TrimEnd('-') : scenario.Slug;
        if (slug == "base")
            slug = "base-enclave";   // GraySpace keeps "base" for its own enclave
        var letters = NotPrefix().Replace(slug, "").TrimStart("0123456789".ToCharArray());
        return new JsonObject
        {
            ["apiVersion"] = "grayspace/v1",
            ["kind"] = "Enclave",
            ["slug"] = slug,
            ["prefix"] = letters.Length == 0 ? "enclave" : letters[..Math.Min(8, letters.Length)],
            ["description"] = scenario.Name,
            ["owner"] = "mission-control",
            ["sites"] = new JsonArray(),
            ["hosts"] = new JsonArray(),
            ["role_vars"] = new JsonObject()
        };
    }

    [GeneratedRegex("[^a-z0-9]")]
    private static partial Regex NotPrefix();
}
