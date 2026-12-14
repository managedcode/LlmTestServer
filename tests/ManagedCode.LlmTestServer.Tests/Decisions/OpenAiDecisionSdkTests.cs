using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ManagedCode.LlmTestServer.Tests.TestSupport;
using Microsoft.Extensions.AI;
using OpenAI;

namespace ManagedCode.LlmTestServer.Tests.Decisions;

public sealed class OpenAiDecisionSdkTests
{
    private const string _model = "gpt-6-luna";

    [Test]
    public async Task Decisions_AcceptOfficialClientWithObjectStateAndInstructionPartsAsync()
    {
        using var host = await LlmTestServerTestHost.StartAsync(builder => builder.RequireBearerToken("test-key")
            .AddOpenAiDecisionModel(_model).AddDecisionScenario(DecisionEndpointTests.Scenario(_model)));
        using var http = host.GetTestClient();
        var sdk = new OpenAIClient(new ApiKeyCredential("test-key"), new OpenAIClientOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/openai/v1"),
            Transport = new HttpClientPipelineTransport(http),
        });
#pragma warning disable OPENAI001 // The official Decisions SDK is experimental.
        using var client = sdk.GetDecisionsClient().AsIDecisionClient(_model);
#pragma warning restore OPENAI001
        var request = new DecisionRequest([
            new BinaryDecisionQuestion("binary", "First?", "Yes", "No"),
            new ChoiceDecisionQuestion("choice", [new("opaque-id", "First"), new("other-id", "Last")], "Choose"),
            new ScoreDecisionQuestion("score", [new("a", "Low"), new("b", "Medium"), new("c", "High")], "Rank")
        ])
        {
            State = JsonSerializer.SerializeToElement(new { records = new[] { 1, 2 } }),
            Contents = [new UriContent(new Uri("https://example.com/image.png"), "image/png")],
        };
        var result = await client.GetDecisionAsync(request);
        await Assert.That(((BinaryDecisionAnswer)result.GetAnswer("binary")).TrueProbability).IsEqualTo(0.95);
        await Assert.That(((ChoiceDecisionAnswer)result.GetAnswer("choice")).SelectedCandidateId).IsEqualTo("opaque-id");
        await Assert.That(((ScoreDecisionAnswer)result.GetAnswer("score")).Score).IsEqualTo(1.75);
        await Assert.That(result.Usage!.CachedInputTokenCount).IsEqualTo(4L);
    }

    [Test]
    public async Task Decisions_EnforceJsonSizeDepthAndValueCountAsync()
    {
        using var host = await LlmTestServerTestHost.StartAsync(builder => builder
            .AddOpenAiDecisionModel(_model).AddDecisionScenario(DecisionEndpointTests.Scenario(_model)));
        using var client = host.GetTestClient();
        var body = DecisionEndpointTests.Body(_model);
        var json = new JsonObject { ["type"] = "input_json" };
        body["questions"]![0]!["instructions"] = new JsonArray(json);
        var nested = new JsonObject();
        for (var index = 0; index < 32; index++) { nested = new JsonObject { ["inner"] = nested }; }
        foreach (var invalid in new[] { nested, new JsonObject { ["text"] = new string('x', 256 * 1024) },
            new JsonObject { ["values"] = JsonSerializer.SerializeToNode(new int[10_000]) } })
        {
            json["data"] = invalid;
            using var rejected = await client.PostAsJsonAsync(DecisionEndpointTests.PathFor(_model), body);
            await Assert.That(rejected.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        }
        json["data"] = new JsonObject { ["value"] = true };
        using var accepted = await client.PostAsJsonAsync(DecisionEndpointTests.PathFor(_model), body);
        accepted.EnsureSuccessStatusCode();
    }

    [Test]
    [Arguments("[]")]
    [Arguments("[false]")]
    [Arguments("[{\"type\":\"input_json\",\"data\":[1]}]")]
    [Arguments("[{\"type\":\"input_text\",\"text\":null}]")]
    public async Task Decisions_RejectInvalidContentAndInstructionPartsAsync(string parts)
    {
        using var host = await LlmTestServerTestHost.StartAsync();
        using var client = host.GetTestClient();
        var body = DecisionEndpointTests.Body(_model);
        body["questions"]![0]!["instructions"] = JsonNode.Parse(parts);
        using var instructions = await client.PostAsJsonAsync(DecisionEndpointTests.PathFor(_model), body);
        await Assert.That(instructions.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        body = DecisionEndpointTests.Body(_model);
        body["input"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = JsonNode.Parse(parts) });
        using var input = await client.PostAsJsonAsync(DecisionEndpointTests.PathFor(_model), body);
        await Assert.That(input.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }
}
