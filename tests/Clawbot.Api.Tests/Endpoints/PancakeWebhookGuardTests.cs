using System.Net;
using Clawbot.Api.Endpoints;
using Clawbot.Infrastructure.Channels.Pancake;
using FluentAssertions;
using Microsoft.AspNetCore.Http;

namespace Clawbot.Api.Tests.Endpoints;

public sealed class PancakeWebhookGuardTests
{
    private const string Token = "0123456789abcdef0123456789abcdef";

    private static PancakeWebhookOptions Options(string allowedIps = "203.171.22.6", int proxies = 2, string token = Token) =>
        new() { Token = token, AllowedIps = allowedIps, TrustedProxyCount = proxies };

    private static DefaultHttpContext Ctx(string? xff = null, string? remote = null)
    {
        var ctx = new DefaultHttpContext();
        if (xff is not null) ctx.Request.Headers["X-Forwarded-For"] = xff;
        if (remote is not null) ctx.Connection.RemoteIpAddress = IPAddress.Parse(remote);
        return ctx;
    }

    [Fact]
    public void ValidTokenAndIp_Authorized() =>
        PancakeWebhookGuard.IsAuthorized(Token, Ctx("203.171.22.6, 172.18.0.5"), Options()).Should().BeTrue();

    [Fact]
    public void SpoofedLeftmostEntry_UsesTrustedPosition() =>
        PancakeWebhookGuard.IsAuthorized(Token, Ctx("203.171.22.6, 1.2.3.4, 172.18.0.5"), Options()).Should().BeFalse();

    [Fact]
    public void WrongToken_Rejected() =>
        PancakeWebhookGuard.IsAuthorized(Token + "x", Ctx("203.171.22.6, 172.18.0.5"), Options()).Should().BeFalse();

    [Fact]
    public void ShortConfiguredToken_RejectsEverything() =>
        PancakeWebhookGuard.IsAuthorized("short", Ctx("203.171.22.6, 172.18.0.5"), Options(token: "short")).Should().BeFalse();

    [Fact]
    public void MissingForwardedEntries_Rejected() =>
        PancakeWebhookGuard.IsAuthorized(Token, Ctx("203.171.22.6"), Options()).Should().BeFalse();

    [Fact]
    public void EmptyAllowList_DisablesIpCheck() =>
        PancakeWebhookGuard.IsAuthorized(Token, Ctx(), Options(allowedIps: "")).Should().BeTrue();

    [Fact]
    public void WhitespaceAllowList_DisablesIpCheck() =>
        PancakeWebhookGuard.IsAuthorized(Token, Ctx(), Options(allowedIps: "   ")).Should().BeTrue();

    [Theory]
    [InlineData("not-an-ip")]
    [InlineData("203.171.22.6, bad")]
    [InlineData(",")]
    public void NonEmptyInvalidAllowList_Rejected(string allowedIps) =>
        PancakeWebhookGuard.IsAuthorized(Token, Ctx("203.171.22.6, 172.18.0.5"), Options(allowedIps: allowedIps))
            .Should().BeFalse();

    [Fact]
    public void NegativeTrustedProxyCount_Rejected() =>
        PancakeWebhookGuard.IsAuthorized(Token, Ctx("203.171.22.6, 172.18.0.5"), Options(proxies: -1))
            .Should().BeFalse();

    [Fact]
    public void ZeroProxies_UsesRemoteAddress() =>
        PancakeWebhookGuard.IsAuthorized(Token, Ctx(remote: "::ffff:203.171.22.6"), Options(proxies: 0)).Should().BeTrue();
}
