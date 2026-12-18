// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

namespace MissionControl.Api.Domain;

/// <summary>Stated: a person gave it, and only a proposal can change it. Proposed: the agent chose it.</summary>
public enum Who { Stated, Proposed }

public enum ProposalStatus { Pending, Applied, Discarded }

public enum SourceKind { Text, Url, File }

public class Scenario
{
    public int Id { get; set; }
    public string Slug { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ScenarioTypeId { get; set; } = string.Empty;
    public string ScenarioTypeVersion { get; set; } = string.Empty;
    public string Owner { get; set; } = string.Empty;

    /// <summary>The open stage. Questions of later stages can't be answered yet.</summary>
    public int Stage { get; set; }

    /// <summary>Drafted fields, such as executiveSummary, as a JSON object of strings.</summary>
    public string Drafts { get; set; } = "{}";

    /// <summary>
    /// The owner handed the agent every remaining decision.
    /// Only the owner, as a person, turns it on or off.
    /// </summary>
    public bool Delegated { get; set; }

    /// <summary>Hidden from the scenario list. Nothing else changes; the pull API still serves it.</summary>
    public bool Archived { get; set; }

    public DateTime Created { get; set; }
    public DateTime Updated { get; set; }

    /// <summary>
    /// The version (1, 2…) the scenario's last execution was made from; none before the first. Making an execution from
    /// content that changed since the one before moves it on. Nobody sets it.
    /// </summary>
    public int? Version { get; set; }

    /// <summary>
    /// The scenario's review deployment on the connected GraySpace server: made only when someone ticks "Deploy this
    /// scenario's network for review" on the Deploy to GraySpace page, to look at the network before any execution.
    /// None otherwise, or when the connection names one deployment for every scenario. An execution has its own.
    /// </summary>
    public string? GraySpaceDeployment { get; set; }

    /// <summary>The review deployment is being taken off GraySpace (the box was unticked, or the scenario archived): nothing more goes to it.</summary>
    public bool GraySpaceRemoving { get; set; }

    /// <summary>
    /// Whether the scenario's network gets a Crucible Player view: on unless someone turns it off on the Topology page.
    /// GraySpace makes the view when it deploys, for the scenario's deployment and for each execution's.
    /// </summary>
    public bool PlayerView { get; set; } = true;

    /// <summary>
    /// The scenario changed, or a write to its Chronicle record didn't finish, so the record may not hold it as it stands.
    /// <c>ChronicleSync</c> writes it again and clears this, once the write has succeeded and nothing changed meanwhile. (Its column is ReleasePending, from when a person released a scenario.)
    /// </summary>
    public bool ChroniclePending { get; set; } = true;

    /// <summary>When the scenario was last written whole to its Chronicle record; none until the first time.</summary>
    public DateTime? ChronicleSynced { get; set; }

    /// <summary>Why the last write to Chronicle failed; none once one succeeds.</summary>
    public string? ChronicleError { get; set; }

    /// <summary>
    /// What the last write to Chronicle found in the record that the person making an execution should know, as JSON
    /// (<c>RecordNote</c>): what the scenario no longer has and the record still does, because another app names it.
    /// None when there is nothing to say.
    /// </summary>
    public string? ChronicleNotes { get; set; }

    /// <summary>
    /// The last write failed because Chronicle answered and refused the record (a 4xx), not because it couldn't be
    /// reached: trying again soon won't help, so it is said plainly and tried again slowly.
    /// </summary>
    public bool ChronicleRefused { get; set; }

    /// <summary>
    /// Goes up by one every time a route changes anything the scenario's record, or an execution, is made from: an
    /// answer, a draft, the enclave, the name, the members, the open stage. Nobody sets it; it only says "something
    /// changed", so a write to Chronicle knows whether a change landed while it wrote, and Execute whether the scenario is
    /// still the one the person was shown.
    /// </summary>
    public int Revision { get; set; }
}

/// <summary>One answered question. Open questions have no row.</summary>
public class Decision
{
    public int Id { get; set; }
    public int ScenarioId { get; set; }
    public string QuestionId { get; set; } = string.Empty;
    public int Stage { get; set; }

    /// <summary>
    /// The answer as JSON: a string, an array of strings, or an array of events. JSON null records that the question
    /// doesn't apply to this scenario (<see cref="NotApplicable"/>), and <see cref="Reason"/> says why.
    /// </summary>
    public string Value { get; set; } = NoValue;

    /// <summary>What <see cref="Value"/> holds when the question doesn't apply.</summary>
    public const string NoValue = "null";

    /// <summary>Someone recorded that the question doesn't apply to this scenario: it counts as answered, and the scenario carries nothing for it.</summary>
    public bool NotApplicable => Value == NoValue;

    public Who Who { get; set; }
    public string DecidedBy { get; set; } = string.Empty;
    public Via Via { get; set; }
    public string? Reason { get; set; }

    /// <summary>The person's own words, when the agent recorded a stated answer from them.</summary>
    public string? Quote { get; set; }

    /// <summary>
    /// The passages of the scenario's sources the answer came from, as a JSON list of <see cref="Citation"/>; none for
    /// an answer that cites nothing. Only the agent's proposed answers cite, and a proposal that was applied.
    /// </summary>
    public string? Citations { get; set; }

    public DateTime Time { get; set; }
}

/// <summary>A suggested change to a stated answer, waiting for the owner.</summary>
public class Proposal
{
    public int Id { get; set; }
    public int ScenarioId { get; set; }
    public string QuestionId { get; set; } = string.Empty;
    public string? Before { get; set; }
    public string After { get; set; } = "null";
    public string Reason { get; set; } = string.Empty;

    /// <summary>The passages the proposed value came from, as <see cref="Decision.Citations"/>; they go with it when it is applied.</summary>
    public string? Citations { get; set; }

    public string ProposedBy { get; set; } = string.Empty;
    public Via Via { get; set; }
    public ProposalStatus Status { get; set; }
    public DateTime Created { get; set; }
    public DateTime? Decided { get; set; }
}

/// <summary>Every change to an answer or a drafted field, so history survives an overwrite.</summary>
public class Edit
{
    public int Id { get; set; }
    public int ScenarioId { get; set; }

    /// <summary>A question id, or a drafted field's name.</summary>
    public string Target { get; set; } = string.Empty;

    public string? Before { get; set; }
    public string After { get; set; } = "null";
    public string By { get; set; } = string.Empty;
    public Via Via { get; set; }
    public DateTime Time { get; set; }
}

/// <summary>A named set of document templates for some scenario types. Edits go to the draft; publishing makes a version.</summary>
public class TemplateLibrary
{
    public int Id { get; set; }
    public string Slug { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }

    /// <summary>The scenario type ids it serves, as a JSON array.</summary>
    public string ScenarioTypes { get; set; } = "[]";

    /// <summary>The draft's templates, as a JSON array of <see cref="TemplateSpec"/>.</summary>
    public string Draft { get; set; } = "[]";

    public DateTime Created { get; set; }
    public DateTime Updated { get; set; }
}

/// <summary>One published version of a library, kept whole as its <c>.library.json</c> file.</summary>
public class LibraryVersion
{
    public int Id { get; set; }
    public int LibraryId { get; set; }
    public int Number { get; set; }
    public string Content { get; set; } = "{}";
    public string PublishedBy { get; set; } = string.Empty;
    public DateTime Published { get; set; }
}

/// <summary>
/// A scenario type as admins manage it: the draft they edit, the scenario type it was copied from, and whether new scenarios may still
/// use it. Its published versions are <see cref="PublishedScenarioType"/> rows; scenarios only ever run on those.
/// </summary>
public class ScenarioTypeRecord
{
    public int Id { get; set; }

    /// <summary>The scenario type's id, such as crucible-tabletop. It never changes.</summary>
    public string ScenarioTypeId { get; set; } = string.Empty;

    /// <summary>The draft, as the scenario type's JSON. Its version is the latest published one, or 0.0.0 before the first publish.</summary>
    public string Draft { get; set; } = "{}";

    public string? BasedOn { get; set; }

    /// <summary>Hidden from New scenario. Scenarios already on it carry on.</summary>
    public bool Retired { get; set; }

    public DateTime Created { get; set; }

    public DateTime Updated { get; set; }
}

/// <summary>One published version of a scenario type, kept whole as its <c>.scenario-type.json</c> file.</summary>
public class PublishedScenarioType
{
    public int Id { get; set; }

    public string ScenarioTypeId { get; set; } = string.Empty;

    public string Version { get; set; } = string.Empty;

    public string Content { get; set; } = "{}";

    public string PublishedBy { get; set; } = string.Empty;

    public DateTime Published { get; set; }
}

/// <summary>Context the person gave for a scenario: pasted text, a fetched page, or a file's text. The file itself isn't kept.</summary>
public class Source
{
    public int Id { get; set; }
    public int ScenarioId { get; set; }
    public SourceKind Kind { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>The URL or the file's name; none for pasted text.</summary>
    public string? Origin { get; set; }

    public string Text { get; set; } = string.Empty;

    /// <summary>For a PDF: the offset in <see cref="Text"/> each page starts at, as a JSON list. None for a source without pages.</summary>
    public string? PageStarts { get; set; }

    /// <summary>For a DOCX: each heading's offset in <see cref="Text"/> and its text, as a JSON list. None for a source without headings.</summary>
    public string? HeadingStarts { get; set; }

    public string AddedBy { get; set; } = string.Empty;
    public DateTime Added { get; set; }

    public IReadOnlyList<int>? Pages() => PageStarts is null ? null : System.Text.Json.JsonSerializer.Deserialize<List<int>>(PageStarts);

    public IReadOnlyList<SourceHeading>? HeadingList() =>
        HeadingStarts is null ? null : System.Text.Json.JsonSerializer.Deserialize<List<SourceHeading>>(HeadingStarts, Citations.Json);
}

/// <summary>Where a plugin's app is: its API's address, set by an admin. No row means it isn't connected.</summary>
public class PluginConnection
{
    public int Id { get; set; }
    public string Plugin { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string ConnectedBy { get; set; } = string.Empty;
    public DateTime Connected { get; set; }
}

/// <summary>The one GraySpace scenarios deploy to, set by an admin. No row means it isn't connected.</summary>
public class GraySpaceConnection
{
    public int Id { get; set; }

    /// <summary>GraySpace's address, without /api/v1.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>GraySpace's GRAYSPACE_API_TOKEN, sent as Authorization: Bearer. It never leaves the API.</summary>
    public string Token { get; set; } = string.Empty;

    /// <summary>
    /// The root password of the core's containers (routers, core DNS and CAs), given to GraySpace as
    /// <c>router_password</c> with every deployment Mission Control makes; a core's preflight fails without one unless
    /// the GraySpace site sets its own. Null sends none. It never leaves the API.
    /// </summary>
    public string? RouterPassword { get; set; }

    public string ConnectedBy { get; set; } = string.Empty;
    public DateTime Connected { get; set; }
}

/// <summary>A scenario's enclave on GraySpace: the enclave spec being built, and what the page last did with it there.</summary>
public class Enclave
{
    public int Id { get; set; }
    public int ScenarioId { get; set; }

    /// <summary>The enclave spec (GraySpace's grayspace-enclave-v1) as JSON, as last written.</summary>
    public string Spec { get; set; } = "{}";

    /// <summary>The version GraySpace stored on the last save or reuse; none before.</summary>
    public string? Version { get; set; }

    /// <summary>The last instance created from it.</summary>
    public string? InstanceId { get; set; }

    /// <summary>The last job started from the page: a plan, a create, a destroy or a retry.</summary>
    public string? JobId { get; set; }

    public string UpdatedBy { get; set; } = string.Empty;
    public DateTime Updated { get; set; }
}

/// <summary>Where a run is. Each state's work is done by <c>RunSteps</c>, which moves the run on when it is done.</summary>
public enum RunState
{
    /// <summary>Making the run's own deployment on GraySpace.</summary>
    Creating,

    /// <summary>Waiting for the deployment's worker, then storing the enclave in it and starting the rollout.</summary>
    Preparing,

    /// <summary>Following the rollout: the core, then the enclave's instance.</summary>
    Deploying,

    /// <summary>Built, and running until someone tears it down.</summary>
    Live,

    /// <summary>Destroying the instance and the core.</summary>
    TearingDown,

    /// <summary>Removing the empty deployment.</summary>
    Removing,

    /// <summary>Gone from GraySpace. The row stays as the record of the run.</summary>
    Removed
}

/// <summary>An execution's clock. Time paused doesn't count; an ended clock stays where it stopped.</summary>
public enum ClockState { NotStarted, Running, Paused, Ended }

/// <summary>
/// One run of a scenario: its own GraySpace deployment, with its own core and an instance of the scenario's enclave, so
/// nothing one run does reaches another, and tearing it down removes the deployment and everything in it.
/// </summary>
public class Run
{
    public int Id { get; set; }
    public int ScenarioId { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>The run's GraySpace deployment ID (1-4 lowercase letters and digits); chosen before it is created.</summary>
    public string Deployment { get; set; } = string.Empty;

    /// <summary>The enclave spec as it was when the run started, stored into the run's deployment.</summary>
    public string Spec { get; set; } = "{}";

    public string Enclave { get; set; } = string.Empty;
    public string? EnclaveVersion { get; set; }

    /// <summary>The instance's ID and hostname prefix: the enclave's own, since nothing else shares the deployment.</summary>
    public string Prefix { get; set; } = string.Empty;

    public string CoreVersion { get; set; } = string.Empty;
    public string CoreScope { get; set; } = string.Empty;

    public RunState State { get; set; }

    /// <summary>The GraySpace job the run is waiting on: the rollout, or the core's destroy.</summary>
    public string? JobId { get; set; }

    /// <summary>Why the run hasn't moved on: a GraySpace answer it will try again, or, when halted, a failure it won't.</summary>
    public string? Problem { get; set; }

    /// <summary>Stopped on a failed job until someone retries it or tears the run down.</summary>
    public bool Halted { get; set; }

    public string StartedBy { get; set; } = string.Empty;
    public DateTime Started { get; set; }
    public DateTime Updated { get; set; }

    /// <summary>Who asked for the teardown, and when; the steps start it at the next state they reach.</summary>
    public string? TeardownBy { get; set; }
    public DateTime? TeardownRequested { get; set; }

    public DateTime? Ended { get; set; }

    // ---- The execution: its record, the scenario version, and its clock ----

    /// <summary>The execution's own Chronicle record, seeded from the scenario's; none for a run made before executions had one.</summary>
    public string? ChronicleId { get; set; }

    /// <summary>The scenario's version it was made from.</summary>
    public int? ScenarioVersion { get; set; }

    /// <summary>The scenario's latest <see cref="Edit"/> when it was made (0 for none): later edits are what changed since. None for one made before this was kept.</summary>
    public int? ScenarioEdit { get; set; }

    /// <summary>Whether it has a network on GraySpace. A scenario type without a topology executes without one.</summary>
    public bool Network { get; set; } = true;

    public ClockState Clock { get; set; }

    /// <summary>When the clock first started, by the wall clock.</summary>
    public DateTime? ClockStarted { get; set; }

    /// <summary>When it last started or resumed, while it runs.</summary>
    public DateTime? ClockSince { get; set; }

    /// <summary>The time run before <see cref="ClockSince"/>, in milliseconds: pauses excluded.</summary>
    public long ClockElapsedMs { get; set; }

    public DateTime? ClockEnded { get; set; }

    /// <summary>How many times it has been paused, which numbers the pause and resume milestones.</summary>
    public int Pauses { get; set; }

    /// <summary>The GraySpace deployment state last relayed to the execution's record: building, ready, failed or destroyed.</summary>
    public string? Relayed { get; set; }

    /// <summary>The time on the clock at <paramref name="now"/>.</summary>
    public TimeSpan Elapsed(DateTime now) =>
        TimeSpan.FromMilliseconds(ClockElapsedMs) + (Clock == ClockState.Running && ClockSince is { } since && now > since ? now - since : TimeSpan.Zero);
}
