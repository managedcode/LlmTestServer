#pragma warning disable OPENAI001 // The official SDK marks Responses as experimental.
using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Net.Http.Json;
using ManagedCode.LlmTestServer.Client;
using ManagedCode.LlmTestServer.Models;
using ManagedCode.LlmTestServer.Tests.TestSupport;
using Microsoft.Extensions.AI;
using OpenAI.Responses;

namespace ManagedCode.LlmTestServer.Tests.OpenAI;

public sealed class HostedToolSearchIntegrationTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task HostedSearchInvokesTheDeclaredDeferredFunctionOnceAsync(bool streaming)
    {
        const string model = LlmTestServerKnownModelIds.Gpt54;
        using var host = await LlmTestServerTestHost.StartAsync();
        using var http = host.GetTestClient();
        var control = new LlmTestServerClient(http);
        await control.ConfigureAsync(config => config.UseChatModel(model).UseChatScenario("invoice", scenario =>
            scenario.ForModel(model).CallsTool("invoice_status", "{}", "call_1").Responds("receipt verified")));
        using var client = new ResponsesClient(new ApiKeyCredential("test-key"), new ResponsesClientOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/openai/v1/"),
            Transport = new HttpClientPipelineTransport(http),
        }).AsIChatClient(model).AsBuilder().UseFunctionInvocation().Build();
        var calls = 0;
        var options = new ChatOptions
        {
            Tools = [
                AIFunctionFactory.Create(() => { calls++; return "paid"; }, "invoice_status"),
                new HostedToolSearchTool { DeferredTools = ["invoice_status"] },
            ],
        };
        ChatMessage[] messages = [new(ChatRole.User, "verify")];
        var answer = streaming
            ? await client.GetStreamingResponseAsync(messages, options).ToChatResponseAsync()
            : await client.GetResponseAsync(messages, options);
        await Assert.That(answer.Text).Contains("receipt verified");
        await Assert.That(calls).IsEqualTo(1);
    }

    [Test]
    [Arguments("duplicate")]
    [Arguments("missing")]
    [Arguments("type")]
    [Arguments("unsupported")]
    [Arguments("client")]
    public async Task InvalidSearchDeclarationLeavesFixtureAvailableAsync(string defect)
    {
        const string model = LlmTestServerKnownModelIds.Gpt54;
        using var host = await LlmTestServerTestHost.StartAsync();
        using var http = host.GetTestClient();
        await new LlmTestServerClient(http).ConfigureAsync(config => config.UseChatModel(model)
            .UseChatScenario("first", scenario => scenario.ForModel(model).Responds("first answer")));
        var tools = new List<object>
        {
            new { type = "function", name = "lookup", defer_loading = defect == "type" ? (object)"yes" : true },
        };
        if (defect != "missing") { tools.Add(new { type = "tool_search" }); }
        if (defect == "duplicate") { tools.Add(new { type = "tool_search" }); }
        if (defect == "client") { tools[1] = new { type = "tool_search", execution = "client" }; }
        using var invalid = await http.PostAsJsonAsync("/openai/v1/responses", new
        {
            model = defect == "unsupported" ? LlmTestServerKnownModelIds.Gpt41Mini : model,
            input = "check",
            tools,
        });
        await Assert.That(invalid.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        using var next = await http.PostAsJsonAsync("/openai/v1/responses", new { model, input = "check" });
        next.EnsureSuccessStatusCode();
        await Assert.That(await next.Content.ReadAsStringAsync()).Contains("first answer");
    }
}
