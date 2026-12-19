// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using MissionControl.Api.Domain;
using MissionControl.Api.Endpoints.Enclaves;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints.Executions;

/// <summary>
/// A name for the execution, and the core its network deploys; each left out is the scenario's next execution number, and
/// the connected deployment's core. <see cref="BasedOn"/> is the preview's, sent back as it came: which scenario the
/// person was shown. It is required.
/// </summary>
public record CreateExecution(string? Name, string? CoreVersion, string? CoreScope, string? BasedOn = null);

/// <summary>Why an execution was refused, with the findings that stop it.</summary>
public record ChecksStopped(string Code, string Message, IReadOnlyList<Finding> Findings);

/// <summary>
/// POST /scenarios/{id}/executions — makes an execution of the scenario as it stands. It is the one gate: 409
/// CHECKS_STOPPED, with the findings, while a check stops it (<see cref="ExecuteGate"/>; open questions and missing drafts
/// don't), or while the scenario's record holds another app's item that names an event taken off the timeline
/// (<c>RECORD_NAMES_REMOVED</c>, read from the record again first). Nobody executes a scenario they weren't shown: 400 BASED_ON_REQUIRED without the preview's <c>basedOn</c>, and
/// 409 VERSION_CHANGED when anything an execution is made from (an answer, a draft, the enclave, the name) changed after
/// it. That is checked when the request's turn comes, again against the very reading the scenario's record was written
/// from, and once more when Chronicle has taken it (the scenario's revision, which moves on with every such change),
/// which is the last thing before the execution's own record is made. A network takes GraySpace
/// seconds to check and save, and an answer recorded in those seconds would otherwise go into the execution unseen;
/// checks, rather than one reading held throughout, because the record has to be written from the scenario as it
/// is then, and nothing before it can't be undone or done again. With a
/// network (a scenario type with a topology), the enclave as it stands is saved to the connected deployment (so GraySpace
/// checks it, and the execution has a version). The scenario's Chronicle record is then brought up to date, here, in the
/// scenario's turn, and Chronicle starts the execution's own record, <c>{slug}-x{n}</c>, seeded from it; a Chronicle that
/// fails refuses the execution, CHRONICLE_FAILED. The execution carries the scenario's version: the last one's, or the
/// next when the scenario changed since. With a network the execution steps carry on: a deployment of its own, the
/// enclave stored in it, and a rollout of a core and one instance, at the connected deployment's version and scope (or
/// its first shipped version at tier1 when it has none deployed); 202. Without a network it is ready to start at once; 201.
/// </summary>
public class CreateEndpoint : IEndpoint
{
    private const int NameLength = 100;

    /// <summary>How many record ids Chronicle may find taken before the execution gives up.</summary>
    private const int RecordAttempts = 20;

    public RouteHandlerBuilder Register(RouteGroupBuilder group, string tag) =>
        group.MapPost("/scenarios/{id:int}/executions", async (int id, CreateExecution? body, HttpContext http, ScenarioTypeCatalog scenarioTypes, BuilderDb db,
                GraySpaceClient grayspace, ChronicleClient chronicle, RunReconciler reconciler, RunSteps steps, KeyedLocks locks,
                ScenarioRecord record,
                Microsoft.Extensions.Options.IOptions<EnclaveDraftOptions> options, CancellationToken ct) =>
            {
                using var turn = await locks.Hold(KeyedLocks.Scenario(id), ct);
                if (await ScenarioState.Load(db, scenarioTypes, id, ct) is not { } state)
                    return ScenarioState.Missing(id);
                var scenario = state.Scenario;
                // The request's filters read it before its turn came: read it again, as whoever went first left it.
                await db.Entry(scenario).ReloadAsync(ct);
                var findings = ExecuteGate.Findings(state.ScenarioType, scenario, state.Decisions, state.Enclave);
                if (ExecuteGate.Stops(findings) is { Count: > 0 } stops)
                    return Results.Json(new ChecksStopped("CHECKS_STOPPED",
                        $"{scenario.Name} can't be executed yet: {string.Join(" ", stops.Select(f => f.Message))}", stops), statusCode: StatusCodes.Status409Conflict);
                if (string.IsNullOrWhiteSpace(body?.BasedOn))
                    return ErrorResults.BadRequest("BASED_ON_REQUIRED",
                        $"Read what an execution of {scenario.Name} would be made from first (GET /api/scenarios/{id}/executions/preview), and send its basedOn back with this.");
                // After the scenario and its answers were read, so they are never newer than what this names.
                var basis = await ExecutionPreview.Basis(db, scenario, await db.Enclaves.AsNoTracking().FirstOrDefaultAsync(e => e.ScenarioId == id, ct), ct);
                if (body.BasedOn != basis.Token)
                    return Changed(scenario);
                // The scenario's record first, so the execution's copies the scenario as it stands now; and before
                // GraySpace is asked for anything, so whatever the record refuses is refused with nothing saved there.
                if (await record.WriteRead(id, ct) is not { } written)
                    return ScenarioState.Missing(id);
                // What was written is what was shown, and nothing changed while Chronicle was written to: the record
                // wouldn't hold it, so the execution wouldn't either, and it would be made of a scenario that is no
                // longer the one shown.
                if (written.Basis != basis || await ScenarioRecord.Revision(db, id, ct) != written.Basis.Revision)
                    return Changed(scenario);
                // Another app's item in the record names an event taken off the timeline: Chronicle would refuse to
                // seed an execution from it.
                if (RecordNote.Read(written.Notes).Where(n => n.Code == RecordNote.NamesRemoved)
                        .Select(n => new Finding(Finding.Stop, n.Code, n.Message, scenario.Stage)).ToList() is { Count: > 0 } named)
                    return Results.Json(new ChecksStopped("CHECKS_STOPPED",
                        $"{scenario.Name} can't be executed yet: {string.Join(" ", named.Select(f => f.Message))}", named), statusCode: StatusCodes.Status409Conflict);
                // What the record keeps that the scenario no longer has isn't what the preview showed: another app
                // started or stopped naming it since the record was last written, or it was never looked at for this.
                // Nobody changed the scenario, and the scenario now has the note for the next preview to show.
                if (written.Notes != basis.Notes)
                    return ErrorResults.Conflict("RECORD_CHANGED",
                        $"{scenario.Name} is as you saw it, but its Chronicle record has something to show that it didn't when you looked: something the scenario no longer has is kept there, or no longer is, because of what another app wrote. Review what an execution would be made from again.");
                // Chronicle checks the copy an execution starts from, and refuses one that names what isn't in the
                // record: something another app wrote, which no note of Mission Control's covers. The same copy is
                // made and checked here, by Chronicle's own rules, so it is refused before GraySpace is asked.
                if (await chronicle.SeedFindings(scenario.Slug, ct) is { Count: > 0 } unseedable)
                    return RecordRefused(scenario, string.Join(" ", unseedable));
                var network = state.ScenarioType.Topology;
                var scope = body?.CoreScope?.Trim() is { Length: > 0 } s ? s : null;
                if (scope is not (null or "full" or "tier1"))
                    return ErrorResults.BadRequest("SCOPE_INVALID", "A core's scope is full or tier1.");

                var now = DateTime.UtcNow;
                var number = await db.Runs.CountAsync(r => r.ScenarioId == id, ct) + 1;
                var given = body?.Name?.Trim() is { Length: > 0 } n ? n : null;
                var run = new Run
                {
                    ScenarioId = id,
                    Name = given is null ? Numbered(scenario.Name, number) : Named(given),
                    ScenarioEdit = basis.Edit,
                    Network = network,
                    State = network ? RunState.Creating : RunState.Removed,
                    StartedBy = Caller.From(http).User,
                    Started = now,
                    Updated = now
                };

                // The execution's own deployment, made before the execution is: its network is checked and stored there, and
                // nothing of the scenario's is on GraySpace for it. Removed again if no execution comes of this.
                var started = false;
                var own = false;
                try
                {
                    if (network)
                    {
                        if (await EnclaveRules.Find(db, id, ct) is not { } enclave)
                            return ScenarioState.Missing(id);
                        if (!await grayspace.Shared(ct))
                        {
                            // Owned from here: Make names the deployment on the run as soon as GraySpace has it, so one
                            // it then fails to wait for is removed too.
                            own = true;
                            await steps.Make(run, RunSteps.DeploymentName(scenario.Name, run.Name), scenario.PlayerView, ct);
                            await grayspace.Use(run.Deployment, ct);
                        }
                        // An execution deploys with nobody to fix it: the enclave gets a name and prefix GraySpace takes,
                        // a network when it has none, hosts on images their roles run on, as Deploy everything does.
                        var repaired = EnclaveRules.Spec(enclave);
                        var made = EnclaveRules.Identify(repaired, scenario);
                        var slug = (string)repaired["slug"]!;
                        var prefix = (string)repaired["prefix"]!;
                        JsonObject? capabilities = null;
                        try
                        {
                            capabilities = await grayspace.ForCore("capabilities", ct) as JsonObject;
                            if (capabilities is not null)
                                made.AddRange(EnclaveDrafter.Complete(ref repaired, ScenarioDocument.Build(state.ScenarioType, state.Scenario, state.Decisions), capabilities,
                                    await grayspace.AttachmentPoints(ct), options.Value));
                        }
                        catch (GraySpaceException)
                        {
                            // GraySpace won't say what it offers: the names are still made right, and its check decides.
                            capabilities = null;
                        }
                        if (capabilities is null)
                            made.AddRange(EnclaveDrafter.Names(repaired));
                        if (made.Count > 0)
                            enclave.Spec = repaired.ToJsonString();
                        // An execution's network is built with nobody watching: one GraySpace can't build is refused now,
                        // before it is saved there. What GraySpace's check finds that leaves one thing to do is done.
                        var heeded = new List<string>();
                        if (await EnclaveRules.Unbuildable(grayspace, repaired, capabilities, slug, prefix, ct, heeded, options.Value) is { } unbuildable)
                            return unbuildable;
                        if (heeded.Count > 0)
                            enclave.Spec = repaired.ToJsonString();
                        await EnclaveRules.Save(grayspace, enclave, slug, ct);
                        EnclaveRules.Touch(db, enclave, http);
                        await db.SaveChangesAsync(ct);

                        var (deployedVersion, deployedScope, _) = await grayspace.CoreTarget(ct);
                        var version = body?.CoreVersion?.Trim() is { Length: > 0 } v ? v : deployedVersion;
                        if (version is null)
                            return ErrorResults.Conflict("NO_CORE_VERSION", "GraySpace ships no core version to deploy, and none was given.");
                        run.Spec = enclave.Spec;
                        run.Enclave = slug;
                        run.EnclaveVersion = enclave.Version;
                        run.Prefix = prefix;
                        run.CoreVersion = version;
                        run.CoreScope = scope ?? deployedScope ?? GraySpaceClient.DefaultScope;
                    }

                    // And nothing changed while GraySpace was asked, which takes seconds: the record holds it, or will, and
                    // no execution is made of it.
                    if (network && await ScenarioRecord.Revision(db, id, ct) != written.Basis.Revision)
                        return Changed(scenario);
                    var previous = await db.Runs.AsNoTracking().Where(r => r.ScenarioId == id).OrderByDescending(r => r.Id).FirstOrDefaultAsync(ct);
                    var changes = ExecutionPreview.Changes(state.ScenarioType, await ExecutionPreview.EditsSince(db, id, previous, basis.Edit, ct));
                    // The enclave as it was stored, which is what the preview compared: what this request repaired in it is
                    // no change of the designer's, and is the stored enclave from here on.
                    run.ScenarioVersion = ExecutionPreview.Version(scenario, previous, changes.Count > 0 || ExecutionPreview.NetworkChanged(previous, network, basis.EnclaveSpec));

                    // The execution's own record, seeded from the scenario's.
                    for (var attempt = 0; run.ChronicleId is null; attempt++)
                    {
                        var recordId = $"{scenario.Slug}-x{number + attempt}";
                        // A name left out carries the record's number, so the two agree and no two executions share one.
                        var name = given is null ? Numbered(scenario.Name, number + attempt) : Named(given);
                        try
                        {
                            // The record is named as the deployment is, "Harbor Blackout - Night shift": Chronicle, and the apps
                            // that name their own from the record (GHOSTS), list executions of every scenario together.
                            await chronicle.CreateExecution(scenario.Slug, recordId, RunSteps.DeploymentName(scenario.Name, name), ct);
                            run.ChronicleId = recordId;
                            run.Name = name;
                        }
                        catch (ChronicleException e) when (e.Status == StatusCodes.Status409Conflict && attempt + 1 < RecordAttempts)
                        {
                            // Taken, by an execution from before this file: the next number.
                        }
                        catch (ChronicleException e) when (e.Status == StatusCodes.Status422UnprocessableEntity)
                        {
                            // Chronicle checked the copy and wouldn't store it all the same: written to since the check
                            // above, or by rules newer than the ones this was built with. Its findings say which.
                            return RecordRefused(scenario, e.Message);
                        }
                        catch (ChronicleException e) when (e.Status == StatusCodes.Status404NotFound)
                        {
                            // Written a moment ago and gone already: someone deleted it in Chronicle. The next try writes it again.
                            await ScenarioRecord.Mark(db, id, ct);
                            return ErrorResults.Conflict("SCENARIO_NOT_IN_CHRONICLE",
                                $"Chronicle has no record {scenario.Slug} to execute. Try again: {scenario.Name} is written to Chronicle again first.");
                        }
                    }

                    db.Runs.Add(run);
                    scenario.Version = run.ScenarioVersion;
                    await db.SaveChangesAsync(ct);
                    started = true;
                    if (own)
                        await steps.Mark(run, ct);
                    if (network)
                        reconciler.Wake();
                    return Results.Json(await ExecutionRules.View(db, chronicle, run, ct),
                        statusCode: network ? StatusCodes.Status202Accepted : StatusCodes.Status201Created);
                }
                finally
                {
                    if (!started && own && run.Deployment is { Length: > 0 } unused)
                        await steps.Discard(unused);
                }
            })
            .Requires(Need.DeployScenario).ChangesExecution().WithTags(tag);

    private static IResult RecordRefused(Scenario scenario, string findings) =>
        ErrorResults.Conflict("SCENARIO_RECORD_REFUSED",
            $"Chronicle can't start an execution from {scenario.Name}'s record as it stands: something in it names something that is no longer there, and the app that wrote it has to update it. {findings}");

    private static IResult Changed(Scenario scenario) =>
        ErrorResults.Conflict("VERSION_CHANGED", $"{scenario.Name} changed since you looked. Review what an execution would be made from again.");

    private static string Named(string name) => name.Length > NameLength ? name[..NameLength] : name;

    /// <summary>The default name: the scenario's, cut short if need be so the number always fits.</summary>
    private static string Numbered(string scenario, int number)
    {
        var suffix = $" execution {number}";
        return (scenario.Length > NameLength - suffix.Length ? scenario[..(NameLength - suffix.Length)].TrimEnd() : scenario) + suffix;
    }
}
