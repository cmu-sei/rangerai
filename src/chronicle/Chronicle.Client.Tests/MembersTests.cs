// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Net;
using System.Text.Json.Nodes;
using Chronicle.Client;

namespace Chronicle.Client.Tests;

/// <summary>Setting a record's members: one PUT with each person's rung, the API's contract exactly.</summary>
public class MembersTests
{
    [Fact]
    public async Task Members_are_put_as_usernames_and_rungs()
    {
        var seen = new List<(HttpMethod Method, string Path, string Body)>();
        var handler = new Answer(async request =>
        {
            seen.Add((request.Method, request.RequestUri!.AbsolutePath, await request.Content!.ReadAsStringAsync()));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        var client = new ChronicleClient(new HttpClient(handler), new ChronicleClientOptions { Url = "http://chronicle.invalid", App = "test" });

        await client.SetMembersAsync("harbor ttx",
            [new ChronicleMember("lee", ChronicleMember.Designer), new ChronicleMember("pat", ChronicleMember.Excon)]);

        var (method, path, body) = Assert.Single(seen);
        Assert.Equal(HttpMethod.Put, method);
        Assert.Equal("/api/chronicles/harbor%20ttx/members", path);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""[{"username":"lee","rung":"designer"},{"username":"pat","rung":"excon"}]"""), JsonNode.Parse(body)));
    }

    private sealed class Answer(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => answer(request);
    }
}
