using Clawbot.Domain.Channels;
using FluentAssertions;

namespace Clawbot.Domain.Tests.Channels;

public sealed class InboxTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    // ── Create ────────────────────────────────────────────────────────

    [Fact]
    public void Create_SetsInitialDefaults()
    {
        var inbox = Inbox.Create(TenantId, "My Page", "facebook", "page-123");

        inbox.TenantId.Should().Be(TenantId);
        inbox.Name.Should().Be("My Page");
        inbox.Platform.Should().Be("facebook");
        inbox.ExternalPageId.Should().Be("page-123");
        inbox.IsActive.Should().BeTrue();
        inbox.AvatarUrl.Should().BeNull();
        inbox.EncryptedAccessToken.Should().BeNull();
        inbox.EncryptedRefreshToken.Should().BeNull();
        inbox.EncryptedWebhookSecret.Should().BeNull();
        inbox.TokenExpiresAt.Should().BeNull();
        inbox.PageTokenMintedAt.Should().BeNull();
        inbox.ConnectionStatus.Should().BeNull();
        inbox.ConnectionStatusAt.Should().BeNull();
        inbox.SenderId.Should().BeNull();
        inbox.DeletedAt.Should().BeNull();
    }

    // ── UpdateName ────────────────────────────────────────────────────

    [Fact]
    public void UpdateName_SetsNameAndUpdatedAt()
    {
        var inbox = Inbox.Create(TenantId, "Old Name", "facebook", "p1");
        var at = DateTimeOffset.UtcNow.AddMinutes(5);

        inbox.UpdateName("New Name", at);

        inbox.Name.Should().Be("New Name");
        inbox.UpdatedAt.Should().Be(at);
    }

    [Fact]
    public void UpdateName_ThrowsOnNull()
    {
        var inbox = Inbox.Create(TenantId, "Name", "facebook", "p1");

        var act = () => inbox.UpdateName(null!, DateTimeOffset.UtcNow);

        act.Should().Throw<ArgumentNullException>();
    }

    // ── SetSenderId ───────────────────────────────────────────────────

    [Fact]
    public void SetSenderId_SetsValue()
    {
        var inbox = Inbox.Create(TenantId, "Page", "facebook", "p1");

        inbox.SetSenderId("sender-abc");

        inbox.SenderId.Should().Be("sender-abc");
    }

    // ── SetAccessToken ────────────────────────────────────────────────

    [Fact]
    public void SetAccessToken_SetsTokenAndMintedAt()
    {
        var inbox = Inbox.Create(TenantId, "Page", "facebook", "p1");
        var at = DateTimeOffset.UtcNow.AddMinutes(5);

        inbox.SetAccessToken("enc-token", at);

        inbox.EncryptedAccessToken.Should().Be("enc-token");
        inbox.PageTokenMintedAt.Should().Be(at);
        inbox.UpdatedAt.Should().Be(at);
    }

    // ── Reconnect ─────────────────────────────────────────────────────

    [Fact]
    public void Reconnect_RestoresActiveStateAndToken()
    {
        var inbox = Inbox.Create(TenantId, "Old", "facebook", "p1");
        var at = DateTimeOffset.UtcNow.AddMinutes(10);

        inbox.Reconnect("Reconnected Page", "new-enc-token", at);

        inbox.Name.Should().Be("Reconnected Page");
        inbox.EncryptedAccessToken.Should().Be("new-enc-token");
        inbox.PageTokenMintedAt.Should().Be(at);
        inbox.IsActive.Should().BeTrue();
        inbox.DeletedAt.Should().BeNull();
        inbox.UpdatedAt.Should().Be(at);
    }

    [Fact]
    public void Reconnect_ThrowsOnNullName()
    {
        var inbox = Inbox.Create(TenantId, "Page", "facebook", "p1");

        var act = () => inbox.Reconnect(null!, "token", DateTimeOffset.UtcNow);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Reconnect_ThrowsOnNullToken()
    {
        var inbox = Inbox.Create(TenantId, "Page", "facebook", "p1");

        var act = () => inbox.Reconnect("Name", null!, DateTimeOffset.UtcNow);

        act.Should().Throw<ArgumentNullException>();
    }

    // ── ApplyConnectionStatus ─────────────────────────────────────────

    [Fact]
    public void ApplyConnectionStatus_FirstEvent_IsStored()
    {
        var inbox = Inbox.Create(Guid.NewGuid(), "Page", "zalo", "pzl_1");
        var at = new DateTimeOffset(2026, 12, 4, 1, 0, 0, TimeSpan.Zero);

        inbox.ApplyConnectionStatus("disconnected", at).Should().BeTrue();

        inbox.ConnectionStatus.Should().Be("disconnected");
        inbox.ConnectionStatusAt.Should().Be(at);
    }

    [Fact]
    public void ApplyConnectionStatus_OlderEvent_IsIgnored()
    {
        var inbox = Inbox.Create(Guid.NewGuid(), "Page", "zalo", "pzl_1");
        var newer = new DateTimeOffset(2026, 12, 4, 2, 0, 0, TimeSpan.Zero);
        inbox.ApplyConnectionStatus("connected", newer);

        inbox.ApplyConnectionStatus("disconnected", newer.AddMinutes(-5)).Should().BeFalse();

        inbox.ConnectionStatus.Should().Be("connected");
        inbox.ConnectionStatusAt.Should().Be(newer);
    }

    [Fact]
    public void ApplyConnectionStatus_SameTimestamp_IsIgnored()
    {
        var inbox = Inbox.Create(Guid.NewGuid(), "Page", "zalo", "pzl_1");
        var at = new DateTimeOffset(2026, 12, 4, 2, 0, 0, TimeSpan.Zero);
        inbox.ApplyConnectionStatus("connected", at);

        inbox.ApplyConnectionStatus("disconnected", at).Should().BeFalse();

        inbox.ConnectionStatus.Should().Be("connected");
        inbox.ConnectionStatusAt.Should().Be(at);
    }

    [Fact]
    public void ApplyConnectionStatus_NewerEvent_Overwrites()
    {
        var inbox = Inbox.Create(Guid.NewGuid(), "Page", "zalo", "pzl_1");
        var first = new DateTimeOffset(2026, 12, 4, 1, 0, 0, TimeSpan.Zero);
        var second = first.AddMinutes(5);
        inbox.ApplyConnectionStatus("disconnected", first);

        inbox.ApplyConnectionStatus("connected", second).Should().BeTrue();

        inbox.ConnectionStatus.Should().Be("connected");
        inbox.ConnectionStatusAt.Should().Be(second);
    }

    [Theory]
    [InlineData("")]
    [InlineData("unknown")]
    public void ApplyConnectionStatus_InvalidStatus_Throws(string status)
    {
        var inbox = Inbox.Create(Guid.NewGuid(), "Page", "zalo", "pzl_1");

        var act = () => inbox.ApplyConnectionStatus(status, DateTimeOffset.UtcNow);

        act.Should().Throw<ArgumentException>();
    }
}
