using System.Net;
using FluentAssertions;

namespace Clawbot.Api.Tests.Integration;

public sealed class SaleAssistRemovedEndpointsTests(ApiTestFactory factory) : IClassFixture<ApiTestFactory>
{
    [Theory]
    [InlineData("/api/sale-assist/upsell?conversationId=11111111-1111-1111-1111-111111111111")]
    [InlineData("/api/sale-assist/upsell-suggestions")]
    public async Task RetiredUpsellEndpoint_ReturnsNotFound(string path)
    {
        using var client = await factory.CreateAuthenticatedClientAsync();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
