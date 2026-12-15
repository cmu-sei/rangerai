// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

namespace MissionControl.Api.Domain;

/// <summary>
/// One call to the model: who made it, for which scenario, what it cost and how it ended. Counts and outcomes only,
/// never the prompt or the reply, so there is nothing here a scenario's visibility rules would have to filter.
/// </summary>
public class ModelCall
{
    /// <summary>How a call ended when the model didn't say: it failed, sent nothing for the idle time, or the caller left.</summary>
    public const string Error = "error";
    public const string Timeout = "timeout";
    public const string Cancelled = "cancelled";

    /// <summary>The reply ended without the model saying why.</summary>
    public const string None = "none";

    public int Id { get; set; }

    /// <summary>The scenario the call was for; null for a scenario type's draft, or a caller that named none.</summary>
    public int? ScenarioId { get; set; }

    public string User { get; set; } = string.Empty;
    public Via Via { get; set; }

    /// <summary>The model's configured name, and the id the provider says it used.</summary>
    public string ModelName { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;

    /// <summary>The provider's own counts; null when it sent none. Never estimated, and never zero for missing.</summary>
    public int? InputTokens { get; set; }
    public int? OutputTokens { get; set; }
    public int? CacheReadTokens { get; set; }
    public int? CacheWriteTokens { get; set; }

    /// <summary>The model's finish_reason (stop, tool_calls, length, content_filter), or error, timeout, cancelled or none.</summary>
    public string StopReason { get; set; } = None;

    /// <summary>How many times the provider was called: 1, and one more for each retry.</summary>
    public int Attempts { get; set; } = 1;

    public DateTime Started { get; set; }
    public long DurationMs { get; set; }
}

/// <summary>The provider's token counts for one call.</summary>
public record ModelUsage(int? Input, int? Output, int? CacheRead, int? CacheWrite);
