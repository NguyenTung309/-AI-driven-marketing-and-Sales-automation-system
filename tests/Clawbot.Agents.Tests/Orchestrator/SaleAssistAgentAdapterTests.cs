using System.Text.Json;
using Clawbot.Agents.Core;
using Clawbot.Agents.Core.Chat;
using Clawbot.Agents.Core.Orchestrator;
using Clawbot.Agents.Core.Rag;
using Clawbot.Agents.Core.SaleAssist;
using Clawbot.Agents.Core.Skills.Nlp;
using FluentAssertions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Clawbot.Agents.Tests.Orchestrator;

public sealed class SaleAssistAgentAdapterTests
{
    [Theory]
    [InlineData("upsell")]
    [InlineData("UPSELL")]
    [InlineData("unknown")]
    public async Task ExecuteAsync_UnsupportedOperation_DoesNotCallLlmOrRag(string operation)
    {
        var chat = Substitute.For<IClaudeChatClient>();
        var rag = Substitute.For<IRagRetriever>();
        var scope = Substitute.For<ILlmCallScope>();
        var agent = new SaleAssistAgent(
            rag, chat,
            Substitute.For<IConversationSummarizer>(),
            Substitute.For<IPiiRedactor>(),
            Substitute.For<IToxicityFilter>(),
            Options.Create(new ToxicityOptions()), scope);
        var adapter = new SaleAssistAgentAdapter(agent);
        var task = new AgentTask("removed-operation", "sale-assist", "", new Dictionary<string, string>
        {
            ["operation"] = operation,
            ["tenant_id"] = Guid.NewGuid().ToString(),
            ["conversation_id"] = Guid.NewGuid().ToString(),
            ["turns_json"] = "[]",
        });

        var result = await adapter.ExecuteAsync(task, CancellationToken.None);

        result.Success.Should().BeFalse();
        result.Error.Should().Be($"Unsupported sale-assist operation '{operation}'.");
        chat.ReceivedCalls().Should().BeEmpty();
        rag.ReceivedCalls().Should().BeEmpty();
        scope.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public void ToolSchema_ExposesOnlySummaryAndDraft()
    {
        using var schema = JsonDocument.Parse(ToolRegistryFactory.InputSchemaFor("sale-assist"));
        var operations = schema.RootElement.GetProperty("properties").GetProperty("operation")
            .GetProperty("enum").EnumerateArray().Select(value => value.GetString());

        operations.Should().BeEquivalentTo(["summarize", "draft"]);
    }
}
