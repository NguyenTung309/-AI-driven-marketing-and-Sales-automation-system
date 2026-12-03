using Clawbot.Agents.Core;
using Clawbot.Agents.Core.Chat;
using Clawbot.Agents.Core.Orchestrator;
using FluentAssertions;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using NSubstitute;

namespace Clawbot.Agents.Tests.Orchestrator;

public sealed class SemanticKernelPlanGeneratorTests
{
    private static readonly AgentCatalogEntry[] Catalog =
    [
        new("content-agent", "content", "Content Agent", "content", "Draft content", "{}", Orchestratable: true),
        new("research-agent", "research", "Research Agent", "research", "Market research", "{}", Orchestratable: true)
    ];

    [Fact]
    public async Task GenerateAsync_PassesJsonObjectResponseFormatToChatCompletionService()
    {
        var chat = Substitute.For<IChatCompletionService>();
        PromptExecutionSettings? capturedSettings = null;

        chat.GetChatMessageContentsAsync(
            Arg.Any<ChatHistory>(),
            Arg.Do<PromptExecutionSettings?>(s => capturedSettings = s),
            Arg.Any<Kernel?>(),
            Arg.Any<CancellationToken>())
            .Returns(new List<ChatMessageContent>
            {
                new(AuthorRole.Assistant, """
                {
                    "version": 1,
                    "tasks": [
                        {
                            "id": "t1",
                            "agent": "content-agent",
                            "description": "Viết bài Facebook",
                            "input": {"topic": "tiếng Trung"},
                            "dependsOn": [],
                            "status": "pending"
                        }
                    ]
                }
                """)
            });

        var generator = new SemanticKernelPlanGenerator(chat);
        var plan = await generator.GenerateAsync("Viết 1 bài Facebook", Catalog);

        plan.Should().NotBeNull();
        plan.Tasks.Should().HaveCount(1);
        plan.Tasks[0].Agent.Should().Be("content-agent");

        capturedSettings.Should().NotBeNull();
        capturedSettings!.ExtensionData.Should().ContainKey("response_format");
        capturedSettings.ExtensionData!["response_format"].Should().Be("json_object");
    }

    [Fact]
    public async Task ClawbotChatCompletionService_ExtractsJsonObjectFormatAndForwardsToClaudeClient()
    {
        var client = Substitute.For<IClaudeChatClient>();
        ClaudeChatOptions? capturedOptions = null;

        client.CompleteAsync(
            Arg.Any<string>(),
            Arg.Any<IReadOnlyList<ChatTurn>>(),
            Arg.Any<string>(),
            Arg.Do<ClaudeChatOptions?>(o => capturedOptions = o),
            Arg.Any<CancellationToken>())
            .Returns(new ClaudeReply("{}", 10, 5, 0.001m, "gpt-5.5"));

        var service = new ClawbotChatCompletionService(client);
        var history = new ChatHistory("You are a planner.");
        history.AddUserMessage("Goal");

        var settings = new PromptExecutionSettings
        {
            ExtensionData = new Dictionary<string, object>
            {
                ["response_format"] = "json_object"
            }
        };

        var contents = await service.GetChatMessageContentsAsync(history, settings);

        contents.Should().NotBeEmpty();
        capturedOptions.Should().NotBeNull();
        capturedOptions!.ResponseFormat.Should().Be("json_object");
    }

    [Fact]
    public void OpenAiResponsesChatClient_BuildRequestBody_SerializesTextJsonObjectFormat()
    {
        var config = new ResolvedLlmConfig(
            Provider: "openai-responses",
            Model: "gpt-5.5",
            ApiKey: "test-key",
            BaseUrl: "https://example.com/v1",
            InputUsdPer1M: 3m,
            OutputUsdPer1M: 15m);

        var client = new OpenAiResponsesChatClient(new HttpClient(new StubHandler()), config);
        var body = client.BuildRequestBody("system", [], "user", new ClaudeChatOptions("json_object"));

        body.Should().Contain("\"text\":{\"format\":{\"type\":\"json_object\"}}");
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
    }
}
