// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using MissionControl.Api.Domain;
using MissionControl.Api.Infrastructure;

namespace MissionControl.Api.Endpoints;

/// <summary>What an endpoint needs of its caller. Every endpoint that isn't anonymous says one, and it's enforced.</summary>
public enum Need
{
    /// <summary>Anyone signed in (anyone at all in None mode).</summary>
    SignedIn,

    /// <summary>An Administrator, as a person: libraries, scenario types, plugins, GraySpace, users.</summary>
    Administrator,

    /// <summary>A Content Developer or Administrator.</summary>
    CreateScenarios,

    /// <summary>Any member of the scenario, or a Range Operator or Administrator. Anyone else gets the 404 a missing scenario gets, on every scenario need.</summary>
    ReadScenario,

    /// <summary>An Owner or Editor of the scenario, or an Administrator.</summary>
    EditScenario,

    /// <summary>An Owner of the scenario, or an Administrator.</summary>
    OwnScenario,

    /// <summary>An Owner or Deployer of the scenario, or a Range Operator or Administrator.</summary>
    DeployScenario,

    /// <summary>The model proxy: someone who writes scenarios (a Content Developer or Administrator, or an Owner or Editor of one).</summary>
    UseModel
}

/// <summary>The endpoint's <see cref="Need"/>, as metadata, so a test can check that none is left out.</summary>
public sealed record Requirement(Need Need);

/// <summary>The permissions /api/me lists, for the UI to show and hide controls. The API decides with <see cref="Need"/>.</summary>
public static class Permissions
{
    public const string Administer = "Administer";
    public const string CreateScenarios = "CreateScenarios";
    public const string SeeAllScenarios = "SeeAllScenarios";
    public const string DeployAny = "DeployAny";
    public const string ManageUsers = "ManageUsers";

    public static IReadOnlyList<string> Of(Caller caller, AuthMode mode) =>
    [
        .. caller.IsAdmin ? [Administer] : Array.Empty<string>(),
        .. caller.CanCreateScenarios ? [CreateScenarios] : Array.Empty<string>(),
        .. caller.SeesAll ? [SeeAllScenarios, DeployAny] : Array.Empty<string>(),
        .. caller.IsAdmin && mode == AuthMode.Local ? [ManageUsers] : Array.Empty<string>()
    ];
}

public static class Access
{
    /// <summary>The caller's role on the scenario in the route, once a scenario need has looked it up.</summary>
    private const string RoleKey = "mission-control.membership";

    /// <summary>Says what the endpoint needs, and refuses callers without it.</summary>
    public static RouteHandlerBuilder Requires(this RouteHandlerBuilder builder, Need need) =>
        builder.WithMetadata(new Requirement(need)).AddEndpointFilter(new NeedFilter(need));

    /// <summary>The caller's role on the route's scenario, as the need's filter found it; null if none.</summary>
    public static MembershipRole? RoleOn(HttpContext http) => http.Items[RoleKey] as MembershipRole?;

    /// <summary>The caller's role on <paramref name="scenarioId"/>.</summary>
    public static Task<MembershipRole?> RoleOf(HttpContext http, BuilderDb db, int scenarioId, CancellationToken ct) =>
        Memberships.RoleOf(db, scenarioId, Caller.From(http).User, ct);

    /// <summary>
    /// Whether the caller may execute the scenario and move an execution's clock (<see cref="Need.DeployScenario"/>): an
    /// Owner or Deployer of it, or a Range Operator or Administrator.
    /// </summary>
    public static bool Deploys(Caller caller, MembershipRole? role) =>
        role is MembershipRole.Owner or MembershipRole.Deployer || caller.SeesAll;

    /// <summary>As <see cref="Deploys(Caller, MembershipRole?)"/>, for the caller of a route whose need has looked the role up.</summary>
    public static bool Deploys(HttpContext http) => Deploys(Caller.From(http), RoleOn(http));

    /// <summary>
    /// Whether the caller is given what the checks found in the scenario's answers: its designers, and those who may
    /// execute it. A finding quotes the answer it is about, ground truth included, so a Participant gets none.
    /// </summary>
    public static bool SeesFindings(HttpContext http) => Sources.CitationRules.MaySee(http) || Deploys(http);

    /// <summary>
    /// Whose answers the caller is given, wherever the scenario's answers are read: all of them for those who are given
    /// the findings (<see cref="SeesFindings"/>), which quote them; for anyone else, a Participant, only what
    /// participants may read (<see cref="AudienceFilter"/>).
    /// </summary>
    public static Audience ReadsAs(HttpContext http) => SeesFindings(http) ? Audience.Designers : Audience.Participants;

    /// <summary>What a Participant is told on a route that has nothing a participant may read.</summary>
    public static IResult NotForParticipants(string what) =>
        ErrorResults.Forbidden("NOT_FOR_PARTICIPANTS", $"{what} is for the scenario's designers and those who execute it: it holds what participants don't read.");

    private sealed class NeedFilter(Need need) : IEndpointFilter
    {
        public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
        {
            var http = context.HttpContext;
            var caller = Caller.From(http);
            var refusal = need switch
            {
                Need.SignedIn => null,
                Need.Administrator => caller.IsAdmin ? null : NotAdmin(caller),
                Need.CreateScenarios => caller.CanCreateScenarios ? null
                    : ErrorResults.Forbidden("CANNOT_CREATE", $"{caller.User} can't create scenarios: that takes the Content Developer role."),
                Need.UseModel => caller.CanCreateScenarios || caller.Has(AppRoles.RangeOperator) || await WritesOrDeploys(http, caller) ? null
                    : ErrorResults.Forbidden("CANNOT_USE_MODEL", $"{caller.User} doesn't write or deploy any scenario, so has no use for the model."),
                _ => await Scenario(http, caller)
            };
            return refusal ?? await next(context);
        }

        /// <summary>Whether the caller builds a scenario or controls its executions: both have an assistant.</summary>
        private static async Task<bool> WritesOrDeploys(HttpContext http, Caller caller)
        {
            var roles = await Memberships.RolesOf(http.RequestServices.GetRequiredService<BuilderDb>(), caller.User, http.RequestAborted);
            return roles.Values.Any(r => r is MembershipRole.Owner or MembershipRole.Editor or MembershipRole.Deployer);
        }

        private async Task<IResult?> Scenario(HttpContext http, Caller caller)
        {
            if (!int.TryParse(http.Request.RouteValues["id"]?.ToString(), out var id))
                throw new InvalidOperationException($"{need} needs a scenario {{id}} in the route.");
            var db = http.RequestServices.GetRequiredService<BuilderDb>();
            // A scenario that isn't there is the endpoint's to say so.
            if (await db.Scenarios.FindAsync([id], http.RequestAborted) is null)
                return null;
            var role = await Memberships.RoleOf(db, id, caller.User, http.RequestAborted);
            http.Items[RoleKey] = role;
            // Someone who may not see the scenario at all is told what they'd be told if it weren't there, whatever the
            // endpoint needs: 403 is for those who see it but lack the right.
            if (role is null && !caller.SeesAll)
                return ScenarioState.Missing(id);
            var admin = caller.Has(AppRoles.Administrator);
            return need switch
            {
                Need.ReadScenario => null,
                Need.EditScenario when role is MembershipRole.Owner or MembershipRole.Editor || admin => null,
                Need.EditScenario => ErrorResults.Forbidden("NOT_AN_EDITOR",
                    $"Only the scenario's owners and editors change it, and {caller.User} is {Describe(role)}."),
                Need.OwnScenario when role is MembershipRole.Owner || admin => null,
                Need.OwnScenario => ErrorResults.Forbidden("NOT_OWNER",
                    $"Only the scenario's owners (or an Administrator) do that, and {caller.User} is {Describe(role)}."),
                Need.DeployScenario when Deploys(caller, role) => null,
                Need.DeployScenario => ErrorResults.Forbidden("NOT_A_DEPLOYER",
                    $"Only the scenario's owners and deployers, or a Range Operator, deploy it, and {caller.User} is {Describe(role)}."),
                _ => throw new InvalidOperationException($"{need} isn't a scenario need.")
            };
        }

        private static string Describe(MembershipRole? role) => role is { } r ? $"its {r.ToString().ToLowerInvariant()}" : "not a member";

        private static IResult NotAdmin(Caller caller) =>
            caller.IsAgent
                ? ErrorResults.Forbidden("NOT_ADMIN", "The agent can't manage the app: template libraries, scenario types, plugins, GraySpace or users. An Administrator does that in Admin.")
                : ErrorResults.Forbidden("NOT_ADMIN", $"Only Administrators do that, and {caller.User} isn't one. Administrator is a role, from Keycloak or the users page.");
    }
}
