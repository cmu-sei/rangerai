// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

namespace MissionControl.Api.Infrastructure;

/// <summary>A model on a server you run: Ollama, or anything else with an OpenAI-compatible API.</summary>
public sealed class LocalModelOptions
{
    /// <summary>The server's address, e.g. http://ollama:11434. A trailing /v1 is accepted.</summary>
    public string Url { get; set; } = "http://localhost:11434";
    public string Model { get; set; } = "gemma4:26b";

    /// <summary>The server's key, if it wants one. Keys never reach the browser.</summary>
    public string? ApiKey { get; set; }

    public int ContextWindow { get; set; } = 32768;

    /// <summary>This model's idle limit, over <see cref="ModelOptions.IdleSeconds"/>: a large local model may think for minutes between tokens.</summary>
    public int? IdleSeconds { get; set; }

    /// <summary>This model's limit on the wait for a reply to begin, over <see cref="ModelOptions.FirstChunkSeconds"/>: a large local model may read a long prompt for many minutes.</summary>
    public int? FirstChunkSeconds { get; set; }

    /// <summary>The address chat completions are posted to.</summary>
    public string ChatCompletionsUrl
    {
        get
        {
            var url = Url.TrimEnd('/');
            return $"{(url.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? url : url + "/v1")}/chat/completions";
        }
    }
}

/// <summary>A model on AWS Bedrock, called directly.</summary>
public sealed class BedrockModelOptions
{
    /// <summary>The two keys. Leave both empty to use AWS's own lookup: AWS_ACCESS_KEY_ID and AWS_SECRET_ACCESS_KEY, a profile, or a role.</summary>
    public string? AccessKey { get; set; }
    public string? SecretKey { get; set; }

    public string Region { get; set; } = "us-east-1";
    public string Model { get; set; } = "us.anthropic.claude-sonnet-5-5";
    public int ContextWindow { get; set; } = 200000;

    /// <summary>The least a reply may run to; a caller that asks for more gets more.</summary>
    public int MaxTokens { get; set; } = 16000;

    /// <summary>
    /// Whether a Converse request marks its system prompt and tools as a prefix to cache, so every turn after the first
    /// reads them at the cached price. A model that refuses cache points is called without them, and asked again later.
    /// </summary>
    public bool PromptCaching { get; set; } = true;

    /// <summary>This model's idle limit, over <see cref="ModelOptions.IdleSeconds"/>.</summary>
    public int? IdleSeconds { get; set; }

    /// <summary>This model's limit on the wait for a reply to begin, over <see cref="ModelOptions.FirstChunkSeconds"/>.</summary>
    public int? FirstChunkSeconds { get; set; }

    /// <summary>An endpoint other than the region's own, such as a VPC endpoint. Empty for the region's.</summary>
    public string? ServiceUrl { get; set; }
}

/// <summary>
/// The <c>Model</c> section: the one model Mission Control uses, and how it reaches it. <c>Method</c> is
/// <c>local</c> or <c>bedrock</c>; only that method's settings are read. A local model can take minutes to read a
/// long prompt, hence the long timeout, and a wait for a reply to begin that is longer than the wait between its parts.
/// </summary>
public sealed class ModelOptions
{
    public const string Section = "Model";
    public const string MethodLocal = "local";
    public const string MethodBedrock = "bedrock";

    public string Method { get; set; } = MethodLocal;
    public LocalModelOptions Local { get; set; } = new();
    public BedrockModelOptions Bedrock { get; set; } = new();
    public int TimeoutMinutes { get; set; } = 30;

    /// <summary>
    /// How long a reply may take to begin: the wait for the first of its content, which is when a model reads a long
    /// prompt or thinks. A method's own FirstChunkSeconds wins, and it is never longer than <see cref="TimeoutMinutes"/>.
    /// </summary>
    public int FirstChunkSeconds { get; set; } = 600;

    /// <summary>How long a reply that has begun may send nothing before it is ended; a method's own IdleSeconds wins.</summary>
    public int IdleSeconds { get; set; } = 120;

    /// <summary>How many more times a call is made when the provider is busy or unreachable, before anything has reached the caller.</summary>
    public int Retries { get; set; } = 2;

    /// <summary>The wait before the first retry; each later one waits twice as long.</summary>
    public int RetryDelayMilliseconds { get; set; } = 1000;

    public bool IsBedrock => Method.Equals(MethodBedrock, StringComparison.OrdinalIgnoreCase);
    public bool IsLocal => Method.Equals(MethodLocal, StringComparison.OrdinalIgnoreCase);

    /// <summary>The model's name, as the agent and the pages know it.</summary>
    public string Name => IsBedrock ? Bedrock.Model : Local.Model;

    public int ContextWindow => IsBedrock ? Bedrock.ContextWindow : Local.ContextWindow;

    /// <summary>The limit, for the model in use, on the wait for a reply's first content.</summary>
    public TimeSpan FirstChunk => TimeSpan.FromSeconds(Math.Clamp(
        (IsBedrock ? Bedrock.FirstChunkSeconds : Local.FirstChunkSeconds) ?? FirstChunkSeconds, 1, Math.Max(1, (long)TimeoutMinutes * 60)));

    /// <summary>The idle limit of the model in use, between the parts of a reply that has begun.</summary>
    public TimeSpan Idle => TimeSpan.FromSeconds(Math.Max(1, (IsBedrock ? Bedrock.IdleSeconds : Local.IdleSeconds) ?? IdleSeconds));

    /// <summary>The wait before retry number <paramref name="retry"/>, counting from 0.</summary>
    public TimeSpan RetryDelay(int retry) => TimeSpan.FromMilliseconds(Math.Max(0, RetryDelayMilliseconds) * Math.Pow(2, retry));

    /// <summary>Where the model is, in words for an error.</summary>
    public string Where => IsBedrock ? $"AWS Bedrock ({Bedrock.Region})" : $"the model server at {Local.Url}";
}
