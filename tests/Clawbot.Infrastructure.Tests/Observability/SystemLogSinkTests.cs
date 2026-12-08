using Clawbot.Infrastructure.Observability;
using FluentAssertions;
using Serilog.Events;
using Serilog.Parsing;

namespace Clawbot.Infrastructure.Tests.Observability;

public sealed class SystemLogSinkTests
{
    [Theory]
    [InlineData("RequestPath")]
    [InlineData("Path")]
    public void Map_RedactsPancakeWebhookTokenFromRequestScopePath(string propertyName)
    {
        using var sink = new SystemLogSink("Server=unused", "api", flushInterval: TimeSpan.FromHours(1));
        var logEvent = new LogEvent(
            DateTimeOffset.UtcNow,
            LogEventLevel.Warning,
            exception: null,
            new MessageTemplateParser().Parse("Pancake webhook for unknown page {PageId}"),
            [
                new LogEventProperty("PageId", new ScalarValue("p1")),
                new LogEventProperty(propertyName, new ScalarValue("/webhooks/pancake/super-secret-token-value-0123456789")),
            ]);

        var row = sink.MapForTests(logEvent);

        row.Path.Should().Be("/webhooks/pancake/***");
        row.Message.Should().NotContain("super-secret-token");
        (row.Properties ?? string.Empty).Should().NotContain("super-secret-token");
    }

    [Fact]
    public void Map_KeepsOtherPathsAndMissingPath()
    {
        using var sink = new SystemLogSink("Server=unused", "api", flushInterval: TimeSpan.FromHours(1));
        var template = new MessageTemplateParser().Parse("x");

        sink.MapForTests(new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Warning, null, template,
            [new LogEventProperty("RequestPath", new ScalarValue("/api/leads"))])).Path.Should().Be("/api/leads");
        sink.MapForTests(new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Warning, null, template, [])).Path.Should().BeNull();
    }
}
