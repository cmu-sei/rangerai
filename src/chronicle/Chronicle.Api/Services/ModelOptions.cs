// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

namespace Chronicle.Api.Services;

/// <summary>A model on an Ollama server you run.</summary>
public sealed class LocalModelOptions
{
    /// <summary>Ollama's address, e.g. http://ollama:11434.</summary>
    public string Url { get; set; } = "http://localhost:11434";
    public string Model { get; set; } = "gemma4:26b-32k";
}

/// <summary>A model on AWS Bedrock, called directly.</summary>
public sealed class BedrockModelOptions
{
    /// <summary>The two keys. Leave both empty to use AWS's own lookup: AWS_ACCESS_KEY_ID and AWS_SECRET_ACCESS_KEY, a profile, or a role.</summary>
    public string? AccessKey { get; set; }
    public string? SecretKey { get; set; }

    public string Region { get; set; } = "us-east-1";
    public string Model { get; set; } = "us.anthropic.claude-sonnet-5-5";

    /// <summary>
    /// The least a reply may run to, whatever an agent's own limit: on Bedrock a model's thinking counts against the
    /// limit, and an agent's limit is sized for its words alone.
    /// </summary>
    public int MaxTokens { get; set; } = 4000;
}

/// <summary>
/// The <c>Model</c> section: the one model every subscriber's agent writes with, and how Chronicle reaches it.
/// <c>Method</c> is <c>local</c> (Ollama) or <c>bedrock</c>; only that method's settings are read.
/// </summary>
public sealed class ModelOptions
{
    public const string Section = "Model";
    public const string MethodLocal = "local";
    public const string MethodBedrock = "bedrock";

    public string Method { get; set; } = MethodLocal;
    public LocalModelOptions Local { get; set; } = new();
    public BedrockModelOptions Bedrock { get; set; } = new();

    /// <summary>How much an agent may write when it sets no limit of its own.</summary>
    public int MaxTokens { get; set; } = 400;

    public bool IsBedrock => Method.Equals(MethodBedrock, StringComparison.OrdinalIgnoreCase);
    public bool IsLocal => Method.Equals(MethodLocal, StringComparison.OrdinalIgnoreCase);

    /// <summary>The model's name, as the pages show it.</summary>
    public string Name => IsBedrock ? Bedrock.Model : Local.Model;
}
