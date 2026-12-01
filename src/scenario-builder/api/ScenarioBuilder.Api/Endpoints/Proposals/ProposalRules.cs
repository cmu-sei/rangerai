// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;
using ScenarioBuilder.Api.Domain;
using ScenarioBuilder.Api.Infrastructure;

namespace ScenarioBuilder.Api.Endpoints.Proposals;

/// <summary>Only a person (an owner or editor, which the endpoint checks) decides a pending proposal.</summary>
internal static class ProposalRules
{
    public static async Task<(Proposal? Proposal, IResult? Error)> PendingForOwner(
        BuilderDb db, ScenarioState state, Caller caller, int proposalId, CancellationToken ct)
    {
        if (caller.IsAgent)
            return (null, ErrorResults.Forbidden("AGENT_CANNOT_DECIDE",
                "Only a person (an owner or editor) applies or discards a proposal, on its card. Ask them to."));
        var proposal = await db.Proposals.FirstOrDefaultAsync(p => p.Id == proposalId && p.ScenarioId == state.Scenario.Id, ct);
        if (proposal is null)
            return (null, ErrorResults.NotFound("PROPOSAL_UNKNOWN", $"There is no proposal {proposalId} on this scenario."));
        if (proposal.Status != ProposalStatus.Pending)
            return (null, ErrorResults.Conflict("NOT_PENDING",
                $"Proposal P-{proposalId} was already {proposal.Status.ToString().ToLowerInvariant()}."));
        return (proposal, null);
    }
}
