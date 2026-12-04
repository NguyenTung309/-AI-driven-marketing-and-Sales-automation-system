using Clawbot.Infrastructure.Messaging;
using Clawbot.SharedKernel.Channels;
using FluentAssertions;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Clawbot.Infrastructure.Tests;

public sealed class PancakeWebhookDeliveryTests
{
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void InboundConsumer_IsRegisteredOnlyByQueueOwner(bool consumeInboundMessages, int expectedCount)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:SqlServer"] = "Server=localhost;Database=unused;",
            ["ConnectionStrings:Redis"] = "localhost:6379",
            ["ConnectionStrings:RabbitMq"] = "amqp://guest:guest@localhost:5672",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();

        services.AddInfrastructure(configuration, consumeInboundMessages);

        services.Count(d => d.ServiceType == typeof(IConsumer<ChannelInboundMessageReceived>)
            || d.ImplementationType == typeof(ChannelInboundMessageConsumer)).Should().Be(expectedCount);
    }

    [Fact]
    public void InboundConsumer_UsesSingleMessageConcurrency()
    {
        var definition = new ChannelInboundMessageConsumerDefinition();

        definition.ConcurrentMessageLimit.Should().Be(1);
    }
}
