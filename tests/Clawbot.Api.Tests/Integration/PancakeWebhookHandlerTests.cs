using Clawbot.Domain.Channels;
using Clawbot.Domain.Tenants;
using Clawbot.Infrastructure.Channels.Pancake;
using Clawbot.Infrastructure.Persistence;
using Clawbot.SharedKernel.Channels;
using Clawbot.SharedKernel.Time;
using FluentAssertions;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Clawbot.Api.Tests.Integration;

public sealed class PancakeWebhookHandlerTests : IClassFixture<ApiTestFactory>
{
    private readonly ApiTestFactory _factory;

    public PancakeWebhookHandlerTests(ApiTestFactory factory) => _factory = factory;

    private async Task<Guid> SeedTenantWithInboxAsync(string pageId, string platform = "zalo")
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tenant = Tenant.Create($"pwh-{Guid.NewGuid():N}"[..20], "Pancake WH", "free", DateTimeOffset.UtcNow);
        db.Tenants.Add(tenant);
        db.Inboxes.Add(Inbox.Create(tenant.Id, "Page", platform, pageId));
        await db.SaveChangesAsync();
        return tenant.Id;
    }

    private static string Messaging(string pageId, string messageId) => $$"""
    { "page_id": "{{pageId}}", "event_type": "messaging",
      "data": {
        "conversation": { "id": "{{pageId}}_c1", "type": "INBOX", "from": { "id": "cust1", "name": "Khach" } },
        "message": { "id": "{{messageId}}", "conversation_id": "{{pageId}}_c1", "page_id": "{{pageId}}",
                     "message": "xin chao", "type": "INBOX", "inserted_at": "2026-12-04T01:00:00",
                     "from": { "id": "cust1", "name": "Khach" }, "attachments": [] },
        "post": null } }
    """;

    private async Task<IBus> HandleAsync(string body, IBus? publisher = null, IClock? clock = null)
    {
        publisher ??= Substitute.For<IBus>();
        using var scope = _factory.Services.CreateScope();
        var handler = new PancakeWebhookHandler(
            scope.ServiceProvider.GetRequiredService<AppDbContext>(),
            publisher,
            clock ?? scope.ServiceProvider.GetRequiredService<IClock>(),
            NullLogger<PancakeWebhookHandler>.Instance);
        await handler.HandleAsync(body, CancellationToken.None);
        return publisher;
    }

    [Fact]
    public async Task Messaging_SharedPage_PublishesOncePerTenant()
    {
        var pageId = $"pzl_{Guid.NewGuid():N}";
        var tenantA = await SeedTenantWithInboxAsync(pageId);
        var tenantB = await SeedTenantWithInboxAsync(pageId);

        var publisher = await HandleAsync(Messaging(pageId, "m_1"));

        await publisher.Received(1).Publish(
            Arg.Is<ChannelInboundMessageReceived>(m => m.TenantId == tenantA && m.Message.Metadata["external_message_id"] == "m_1"),
            Arg.Any<CancellationToken>());
        await publisher.Received(1).Publish(
            Arg.Is<ChannelInboundMessageReceived>(m => m.TenantId == tenantB),
            Arg.Any<CancellationToken>());
        await publisher.Received(2).Publish(Arg.Any<ChannelInboundMessageReceived>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Messaging_ChannelTakenFromInboxPlatform()
    {
        var pageId = $"ttm_-{Guid.NewGuid():N}";
        var tenant = await SeedTenantWithInboxAsync(pageId, platform: "tiktok");

        var publisher = await HandleAsync(Messaging(pageId, "m_2"));

        await publisher.Received(1).Publish(
            Arg.Is<ChannelInboundMessageReceived>(m => m.TenantId == tenant
                && m.Message.Channel == "tiktok"
                && m.Message.ExternalThreadId == $"{pageId}:{pageId}_c1"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Messaging_UnknownPage_PublishesNothing()
    {
        var publisher = await HandleAsync(Messaging($"pzl_unknown_{Guid.NewGuid():N}", "m_3"));

        await publisher.DidNotReceive().Publish(Arg.Any<ChannelInboundMessageReceived>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConnectStatus_UpdatesEveryMatchingInbox_WithoutPublishing()
    {
        var pageId = $"{Random.Shared.NextInt64(100000000000, 999999999999)}";
        var tenantA = await SeedTenantWithInboxAsync(pageId, platform: "facebook");
        var tenantB = await SeedTenantWithInboxAsync(pageId, platform: "facebook");

        var publisher = await HandleAsync($$"""
        { "event_type": "connect_status", "page_id": "{{pageId}}", "timestamp": 1784255157,
          "data": { "connect_status": "disconnected", "page_id": "{{pageId}}" } }
        """);

        await publisher.DidNotReceive().Publish(Arg.Any<ChannelInboundMessageReceived>(), Arg.Any<CancellationToken>());
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var inboxes = await db.Inboxes.IgnoreQueryFilters().Where(i => i.ExternalPageId == pageId).ToListAsync();
        inboxes.Should().HaveCount(2).And.OnlyContain(i => i.ConnectionStatus == "disconnected");
        inboxes.Select(i => i.TenantId).Should().BeEquivalentTo(new[] { tenantA, tenantB });
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{ "event_type": "post", "page_id": "1", "data": { "post": { "id": "p" } } }""")]
    [InlineData("""{ "event_type": "subscription", "data": { "subscription": { "id": "X" } } }""")]
    public async Task OtherPayloads_PublishNothing(string body)
    {
        var publisher = await HandleAsync(body);

        await publisher.DidNotReceive().Publish(Arg.Any<ChannelInboundMessageReceived>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Messaging_OneTenantPublishThrows_OtherTenantStillPublished()
    {
        var pageId = $"pzl_{Guid.NewGuid():N}";
        var tenantA = await SeedTenantWithInboxAsync(pageId);
        var tenantB = await SeedTenantWithInboxAsync(pageId);

        var publisher = Substitute.For<IBus>();
        publisher
            .Publish(Arg.Is<ChannelInboundMessageReceived>(m => m.TenantId == tenantA), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("RabbitMQ unavailable"));

        var act = async () => await HandleAsync(Messaging(pageId, "m_err"), publisher);

        await act.Should().NotThrowAsync();
        await publisher.Received(1).Publish(
            Arg.Is<ChannelInboundMessageReceived>(m => m.TenantId == tenantB),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Messaging_PublishTimesOut_DoesNotThrow()
    {
        var pageId = $"pzl_{Guid.NewGuid():N}";
        await SeedTenantWithInboxAsync(pageId);

        var publisher = Substitute.For<IBus>();
        publisher
            .Publish(Arg.Any<ChannelInboundMessageReceived>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException());

        var act = async () => await HandleAsync(Messaging(pageId, "m_timeout"), publisher);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ConnectStatus_WithoutTimestamp_UsesClockInitially_AndDoesNotOverwriteRecorded()
    {
        var pageId = $"{Random.Shared.NextInt64(100000000000, 999999999999)}";
        await SeedTenantWithInboxAsync(pageId, platform: "facebook");

        var initialClock = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero);
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(initialClock);

        await HandleAsync($$"""
        { "event_type": "connect_status", "page_id": "{{pageId}}",
          "data": { "connect_status": "connected", "page_id": "{{pageId}}" } }
        """, clock: clock);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var inbox = await db.Inboxes.IgnoreQueryFilters().SingleAsync(i => i.ExternalPageId == pageId);
            inbox.ConnectionStatus.Should().Be("connected");
            inbox.ConnectionStatusAt.Should().Be(initialClock);
        }

        const long recordedEpoch = 1784255157;
        var recordedAt = DateTimeOffset.FromUnixTimeSeconds(recordedEpoch);
        await HandleAsync($$"""
        { "event_type": "connect_status", "page_id": "{{pageId}}", "timestamp": {{recordedEpoch}},
          "data": { "connect_status": "disconnected", "page_id": "{{pageId}}" } }
        """, clock: clock);

        clock.UtcNow.Returns(recordedAt.AddHours(1));
        await HandleAsync($$"""
        { "event_type": "connect_status", "page_id": "{{pageId}}",
          "data": { "connect_status": "connected", "page_id": "{{pageId}}" } }
        """, clock: clock);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var inbox = await db.Inboxes.IgnoreQueryFilters().SingleAsync(i => i.ExternalPageId == pageId);
            inbox.ConnectionStatus.Should().Be("disconnected");
            inbox.ConnectionStatusAt.Should().Be(recordedAt);
        }
    }
}
