// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace MissionControl.Api.Tests;

public class ModelProxyTests
{
    /// <summary>Stands in for the model server: records what it was sent and answers as told.</summary>
    private sealed class Upstream(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return answer(request);
        }
    }

    private static WebApplicationFactory<Program> With(ApiFactory factory, Upstream upstream, params (string Key, string Value)[] settings) =>
        factory.WithWebHostBuilder(b =>
        {
            foreach (var (key, value) in settings)
                b.UseSetting(key, value);
            b.ConfigureTestServices(s => s.AddHttpClient("models").ConfigurePrimaryHttpMessageHandler(() => upstream));
        });

    private static Upstream Answering(string body = """{"choices":[]}""", string type = "application/json", HttpStatusCode status = HttpStatusCode.OK) =>
        new(_ => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, type) });

    private static Task<HttpResponseMessage> Chat(HttpClient client, string model) =>
        client.PostAsJsonAsync("/api/model/chat/completions", new { model, stream = true, messages = new[] { new { role = "user", content = "hi" } } });

    [Fact]
    public async Task Lists_the_configured_model()
    {
        using var factory = new ApiFactory();

        var list = await factory.Client().GetFromJsonAsync<JsonObject>("/api/model/models");

        Assert.Equal("list", (string)list!["object"]!);
        var model = Assert.Single(list["data"]!.AsArray())!;
        Assert.Equal("fake", (string)model["id"]!);
        Assert.Equal(32768, (int)model["context_window"]!);
    }

    [Fact]
    public async Task Posts_to_the_local_server_as_it_is()
    {
        using var factory = new ApiFactory();
        var upstream = Answering();
        using var app = With(factory, upstream, ("Model:Local:Url", "http://ollama:11434"), ("Model:Local:Model", "gemma4:26b-32k"));

        var response = await Chat(app.CreateClient(), "gemma4:26b-32k");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("http://ollama:11434/v1/chat/completions", upstream.Request!.RequestUri!.ToString());
        var sent = JsonNode.Parse(upstream.Body!)!;
        Assert.Equal("gemma4:26b-32k", (string)sent["model"]!);
        Assert.True((bool)sent["stream"]!);
        Assert.Null(upstream.Request.Headers.Authorization);
    }

    [Fact]
    public async Task A_url_that_already_ends_in_v1_is_not_doubled()
    {
        using var factory = new ApiFactory();
        var upstream = Answering();
        using var app = With(factory, upstream, ("Model:Local:Url", "http://ollama:11434/v1/"));

        await Chat(app.CreateClient(), "fake");

        Assert.Equal("http://ollama:11434/v1/chat/completions", upstream.Request!.RequestUri!.ToString());
    }

    [Fact]
    public async Task Adds_the_local_servers_key()
    {
        using var factory = new ApiFactory();
        var upstream = Answering();
        using var app = With(factory, upstream, ("Model:Local:ApiKey", "k"));

        await Chat(app.CreateClient(), "fake");

        Assert.Equal("Bearer k", upstream.Request!.Headers.Authorization!.ToString());
    }

    [Fact]
    public void An_unknown_method_stops_the_api_from_starting()
    {
        using var factory = new ApiFactory();
        using var app = With(factory, Answering(), ("Model:Method", "litellm"));

        var e = Assert.ThrowsAny<Exception>(() => app.CreateClient());
        Assert.Contains("Model:Method must be 'local' or 'bedrock'", e.ToString());
    }

    [Fact]
    public async Task Streams_the_upstream_body()
    {
        using var factory = new ApiFactory();
        const string events = "data: {\"a\":1}\n\ndata: [DONE]\n\n";
        using var app = With(factory, Answering(events, "text/event-stream"));

        var response = await Chat(app.CreateClient(), "fake");

        Assert.StartsWith("text/event-stream", response.Content.Headers.ContentType!.ToString());
        Assert.Equal(events, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Upstream_error_status_passes_through()
    {
        using var factory = new ApiFactory();
        const string error = """{"error":{"message":"context too long"}}""";
        using var app = With(factory, Answering(error, status: HttpStatusCode.BadRequest));

        var response = await Chat(app.CreateClient(), "fake");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(error, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Unknown_model_is_404_in_openai_shape()
    {
        using var factory = new ApiFactory();

        var response = await Chat(factory.Client(), "gpt-9");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var message = (string)(await response.Content.ReadFromJsonAsync<JsonObject>())!["error"]!["message"]!;
        Assert.Contains("Configured: fake.", message);
    }

    [Fact]
    public async Task Unreachable_upstream_is_502()
    {
        using var factory = new ApiFactory();
        using var app = With(factory, new Upstream(_ => throw new HttpRequestException("Connection refused")));

        var response = await Chat(app.CreateClient(), "fake");

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var message = (string)(await response.Content.ReadFromJsonAsync<JsonObject>())!["error"]!["message"]!;
        Assert.Contains("localhost:5299", message);
        Assert.Contains("Connection refused", message);
    }

    [Fact]
    public void Timeout_is_thirty_minutes()
    {
        using var factory = new ApiFactory();

        var client = factory.Services.GetRequiredService<IHttpClientFactory>().CreateClient("models");

        Assert.Equal(TimeSpan.FromMinutes(30), client.Timeout);
    }
}
