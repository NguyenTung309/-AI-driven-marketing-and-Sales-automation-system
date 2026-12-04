using System.Diagnostics;
using Clawbot.Infrastructure.Observability;
using FluentAssertions;

namespace Clawbot.Infrastructure.Tests.Observability;

public sealed class TelemetryModuleTests
{
    [Theory]
    [InlineData("/webhooks/pancake/secret123", "/webhooks/pancake/***")]
    [InlineData("/webhooks/pancake/secret123/extra", "/webhooks/pancake/***")]
    [InlineData("/Webhooks/Pancake/secret123", "/webhooks/pancake/***")]
    [InlineData("/webhooks/pancake/secret123?verify=1", "/webhooks/pancake/***?verify=1")]
    [InlineData("/webhooks/pancake/", "/webhooks/pancake/")]
    [InlineData("/webhooks/pancake", "/webhooks/pancake")]
    [InlineData("/webhooks/meta/business-integration", "/webhooks/meta/business-integration")]
    [InlineData("/webhooks/pancake-other/secret123", "/webhooks/pancake-other/secret123")]
    [InlineData("/api/leads", "/api/leads")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void RedactPath_MasksOnlyPancakeWebhookTokenSegment(string? input, string expected)
    {
        TelemetryModule.RedactPath(input).Should().Be(expected);
    }

    [Fact]
    public void RedactActivityPathTags_MasksUrlPathAndHttpTargetForPancakeWebhook()
    {
        using var activity = new Activity("http.request");
        activity.SetTag("url.path", "/webhooks/pancake/secret123");
        activity.SetTag("http.target", "/webhooks/pancake/secret123");

        TelemetryModule.RedactActivityPathTags(activity, "/webhooks/pancake/secret123");

        activity.GetTagItem("url.path").Should().Be("/webhooks/pancake/***");
        activity.GetTagItem("http.target").Should().Be("/webhooks/pancake/***");
    }

    [Fact]
    public void RedactActivityPathTags_LeavesNonWebhookPathsUntouched()
    {
        using var activity = new Activity("http.request");
        activity.SetTag("url.path", "/api/leads");

        TelemetryModule.RedactActivityPathTags(activity, "/api/leads");

        activity.GetTagItem("url.path").Should().Be("/api/leads");
        activity.GetTagItem("http.target").Should().BeNull();
    }
}
