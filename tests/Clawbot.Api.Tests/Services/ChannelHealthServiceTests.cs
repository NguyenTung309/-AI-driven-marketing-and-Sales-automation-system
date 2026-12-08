using Clawbot.Api.Services;
using Clawbot.Domain.Channels;
using Clawbot.Infrastructure.Persistence;
using Clawbot.SharedKernel.Multitenancy;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Clawbot.Api.Tests.Services;

public sealed class ChannelHealthServiceTests
{
    [Fact]
    public async Task GetPancakeAsync_NoConfigs_ReturnsDegraded()
    {
        await using var fixture = await ChannelFixture.CreateAsync();

        var service = new ChannelHealthService(fixture.Db, WebhookOptions());
        var report = await service.GetPancakeAsync();

        report.Adapter.Should().Be("PancakeChannelAdapter");
        report.Status.Should().Be("degraded");
        report.TotalConfigs.Should().Be(0);
        report.ConfiguredTenants.Should().Be(0);
        report.Checks.Should().HaveCount(4);
        report.Checks.Single(c => c.Name == "config").Status.Should().Be("degraded");
        report.Checks.Single(c => c.Name == "outbound").Status.Should().Be("degraded");
        report.Checks.Single(c => c.Name == "webhook").Status.Should().Be("ok");
        report.Checks.Single(c => c.Name == "connection").Status.Should().Be("ok");
    }

    [Fact]
    public async Task GetPancakeAsync_FullyConfiguredActive_ReturnsOk()
    {
        await using var fixture = await ChannelFixture.CreateAsync();
        await fixture.SeedActiveAsync(withToken: true, algo: "hmac-sha256", encoding: "hex", withSecret: true);

        var service = new ChannelHealthService(fixture.Db, WebhookOptions());
        var report = await service.GetPancakeAsync();

        report.Status.Should().Be("ok");
        report.TotalConfigs.Should().Be(1);
        report.ConfiguredTenants.Should().Be(1);
        report.Checks.Should().OnlyContain(c => c.Status == "ok");
    }

    [Fact]
    public async Task GetPancakeAsync_ActiveButMissingToken_OutboundDegraded()
    {
        await using var fixture = await ChannelFixture.CreateAsync();
        await fixture.SeedActiveAsync(withToken: false, algo: "hmac-sha256", encoding: "hex", withSecret: true);

        var service = new ChannelHealthService(fixture.Db, WebhookOptions());
        var report = await service.GetPancakeAsync();

        report.Status.Should().Be("degraded");
        report.Checks.First(c => c.Name == "outbound").Status.Should().Be("degraded");
        report.Checks.First(c => c.Name == "config").Status.Should().Be("ok");
    }

    [Fact]
    public async Task GetPancakeAsync_ShortWebhookToken_WebhookDegraded()
    {
        await using var fixture = await ChannelFixture.CreateAsync();
        await fixture.SeedActiveAsync(withToken: true, algo: "hmac-sha256", encoding: "hex", withSecret: true);

        var report = await new ChannelHealthService(fixture.Db, WebhookOptions(token: "short")).GetPancakeAsync();

        report.Checks.Single(c => c.Name == "webhook").Status.Should().Be("degraded");
        report.Status.Should().Be("degraded");
    }

    [Fact]
    public async Task GetPancakeAsync_EmptyWebhookToken_WebhookDegraded()
    {
        await using var fixture = await ChannelFixture.CreateAsync();
        await fixture.SeedActiveAsync(withToken: true, algo: "hmac-sha256", encoding: "hex", withSecret: true);

        var report = await new ChannelHealthService(fixture.Db, WebhookOptions(token: "")).GetPancakeAsync();

        report.Checks.Single(c => c.Name == "webhook").Status.Should().Be("degraded");
        report.Status.Should().Be("degraded");
    }

    [Fact]
    public async Task GetPancakeAsync_DisconnectedInbox_ConnectionDegraded()
    {
        await using var fixture = await ChannelFixture.CreateAsync();
        await fixture.SeedActiveAsync(withToken: true, algo: "hmac-sha256", encoding: "hex", withSecret: true);
        var inbox = Inbox.Create(Guid.NewGuid(), "Page", "zalo", "pzl_1");
        inbox.ApplyConnectionStatus("disconnected", DateTimeOffset.UtcNow);
        fixture.Db.Inboxes.Add(inbox);
        await fixture.Db.SaveChangesAsync();

        var report = await new ChannelHealthService(fixture.Db, WebhookOptions()).GetPancakeAsync();

        report.Checks.Single(c => c.Name == "connection").Status.Should().Be("degraded");
        report.Status.Should().Be("degraded");
    }

    [Fact]
    public async Task GetPancakeAsync_InboxWithoutConnectStatus_ConnectionUnknown()
    {
        await using var fixture = await ChannelFixture.CreateAsync();
        await fixture.SeedActiveAsync(withToken: true, algo: "hmac-sha256", encoding: "hex", withSecret: true);
        fixture.Db.Inboxes.Add(Inbox.Create(Guid.NewGuid(), "Page", "zalo", "pzl_1"));
        await fixture.Db.SaveChangesAsync();

        var report = await new ChannelHealthService(fixture.Db, WebhookOptions()).GetPancakeAsync();

        var connection = report.Checks.Single(c => c.Name == "connection");
        connection.Status.Should().Be("unknown");
        connection.Detail.Should().Contain("never");
        report.Status.Should().Be("unknown");
    }

    [Fact]
    public async Task GetPancakeAsync_ConnectedInbox_ConnectionOkWithLastStatusTime()
    {
        await using var fixture = await ChannelFixture.CreateAsync();
        await fixture.SeedActiveAsync(withToken: true, algo: "hmac-sha256", encoding: "hex", withSecret: true);
        var at = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        var inbox = Inbox.Create(Guid.NewGuid(), "Page", "zalo", "pzl_1");
        inbox.ApplyConnectionStatus("connected", at);
        fixture.Db.Inboxes.Add(inbox);
        await fixture.Db.SaveChangesAsync();

        var report = await new ChannelHealthService(fixture.Db, WebhookOptions()).GetPancakeAsync();

        var connection = report.Checks.Single(c => c.Name == "connection");
        connection.Status.Should().Be("ok");
        connection.Detail.Should().Contain("2026-12-01T08:00:00");
        report.Status.Should().Be("ok");
    }

    [Theory]
    [InlineData("203.171.22.6,not-an-ip", 2)]
    [InlineData(",", 2)]
    [InlineData("203.171.22.6", -1)]
    public async Task GetPancakeAsync_InvalidWebhookIpConfig_WebhookDegraded(string allowedIps, int trustedProxyCount)
    {
        await using var fixture = await ChannelFixture.CreateAsync();
        await fixture.SeedActiveAsync(withToken: true, algo: "hmac-sha256", encoding: "hex", withSecret: true);
        var options = Microsoft.Extensions.Options.Options.Create(new Clawbot.Infrastructure.Channels.Pancake.PancakeWebhookOptions
        {
            Token = "0123456789abcdef0123456789abcdef",
            AllowedIps = allowedIps,
            TrustedProxyCount = trustedProxyCount,
        });

        var report = await new ChannelHealthService(fixture.Db, options).GetPancakeAsync();

        report.Checks.Single(c => c.Name == "webhook").Status.Should().Be("degraded");
        report.Status.Should().Be("degraded");
    }

    [Fact]
    public async Task GetPancakeAsync_MixedActiveAndInactive_OnlyActiveCountsForConfiguredTenants()
    {
        await using var fixture = await ChannelFixture.CreateAsync();
        await fixture.SeedActiveAsync(withToken: true, algo: "hmac-sha256", encoding: "hex", withSecret: true);
        await fixture.SeedInactiveAsync();

        var service = new ChannelHealthService(fixture.Db, WebhookOptions());
        var report = await service.GetPancakeAsync();

        report.TotalConfigs.Should().Be(2);
        report.ConfiguredTenants.Should().Be(1);
        report.Status.Should().Be("ok");
    }

    private static Microsoft.Extensions.Options.IOptions<Clawbot.Infrastructure.Channels.Pancake.PancakeWebhookOptions> WebhookOptions(
        string token = "0123456789abcdef0123456789abcdef") =>
        Microsoft.Extensions.Options.Options.Create(new Clawbot.Infrastructure.Channels.Pancake.PancakeWebhookOptions { Token = token });

    private sealed class ChannelFixture(SqliteConnection connection, AppDbContext db) : IAsyncDisposable
    {
        public AppDbContext Db { get; } = db;

        public static async Task<ChannelFixture> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=False");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            var db = new AppDbContext(options, new NullTenantAccessor());
            await db.Database.EnsureCreatedAsync();
            return new ChannelFixture(connection, db);
        }

        public async Task SeedActiveAsync(bool withToken, string algo, string encoding, bool withSecret)
        {
            var tenantId = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            var config = PancakeConfig.Create(tenantId, now);
            if (withToken) config.UpdateAccessToken("enc-token-value", now);
            if (withSecret) config.UpdateWebhookSecret("enc-secret-value", now);
            config.UpdateSignature("x-pancake-signature", algo, encoding, now);
            Db.PancakeConfigs.Add(config);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();
        }

        public async Task SeedInactiveAsync()
        {
            var tenantId = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            var config = PancakeConfig.Create(tenantId, now);
            config.UpdateAccessToken("enc-token-value", now);
            config.UpdateWebhookSecret("enc-secret-value", now);
            config.Deactivate(now);
            Db.PancakeConfigs.Add(config);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    private sealed class NullTenantAccessor : ITenantAccessor
    {
        public TenantContext? Current => null;
        public TenantContext Require() => throw new InvalidOperationException("No tenant in unit test scope.");
    }
}
