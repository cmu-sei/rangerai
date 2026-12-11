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
}

/// <summary>
/// The <c>Model</c> section: the one model Mission Control uses, and how it reaches it. <c>Method</c> is
/// <c>local</c> or <c>bedrock</c>; only that method's settings are read. A local model can take minutes to read a
/// long prompt, hence the long timeout.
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

    public bool IsBedrock => Method.Equals(MethodBedrock, StringComparison.OrdinalIgnoreCase);
    public bool IsLocal => Method.Equals(MethodLocal, StringComparison.OrdinalIgnoreCase);

    /// <summary>The model's name, as the agent and the pages know it.</summary>
    public string Name => IsBedrock ? Bedrock.Model : Local.Model;

    public int ContextWindow => IsBedrock ? Bedrock.ContextWindow : Local.ContextWindow;

    /// <summary>Where the model is, in words for an error.</summary>
    public string Where => IsBedrock ? $"AWS Bedrock ({Bedrock.Region})" : $"the model server at {Local.Url}";
}
