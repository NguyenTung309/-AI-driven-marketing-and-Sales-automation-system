using Clawbot.Agents.Core.Skills.Nlp;
using Clawbot.Domain.Channels;
using Clawbot.Infrastructure.Channels;
using Clawbot.Infrastructure.Channels.Pancake;
using Clawbot.Infrastructure.Persistence;
using Clawbot.Infrastructure.Vectors;
using Clawbot.SharedKernel.Inbox;
using Clawbot.SharedKernel.Multitenancy;
using Clawbot.SharedKernel.Time;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Clawbot.Infrastructure.Tests;

public sealed class PancakeWebhookMediaTests
{
    private static string MediaWebhook(
        string messageId = "m_media_1",
        string conversationId = "pzl_111_222",
        string text = "",
        string attachments = "[]") => $$"""
    {
      "page_id": "pzl_111",
      "event_type": "messaging",
      "timestamp": 1735124767,
      "data": {
        "conversation": {
          "id": "{{conversationId}}",
          "type": "INBOX",
          "from": { "id": "222", "name": "Khach Media" }
        },
        "message": {
          "id": "{{messageId}}",
          "conversation_id": "{{conversationId}}",
          "page_id": "pzl_111",
          "message": "{{text}}",
          "original_message": "{{text}}",
          "type": "INBOX",
          "inserted_at": "2024-12-25T11:06:07.000000",
          "from": { "id": "222", "name": "Khach Media" },
          "attachments": {{attachments}}
        }
      }
    }
    """;

    [Theory]
    [InlineData("photo", "photo", "https://cdn.example.com/secret-photo.jpg")]
    [InlineData("sticker", "sticker", "https://cdn.example.com/sticker.webp")]
    [InlineData("video", "video", "https://cdn.example.com/clip.mp4")]
    [InlineData("audio", "audio", "https://cdn.example.com/voice.ogg")]
    [InlineData("file", "document", "https://cdn.example.com/quote.pdf")]
    [InlineData("document", "document", "https://cdn.example.com/contract.pdf")]
    public void ParseEnvelope_MediaWithoutText_PreservesEmptyTextAndMapsTypeAndUrl(
        string rawType,
        string expectedContentType,
        string url)
    {
        var body = MediaWebhook(
            attachments: $$"""[ { "type": "{{rawType}}", "url": "{{url}}", "name": "tai-lieu.pdf" } ]""");

        var env = PancakeWebhookParser.ParseEnvelope(body);

        env.Should().NotBeNull();
        var msg = env!.Message!;
        msg.Should().NotBeNull();
        msg.Text.Should().BeEmpty();
        msg.Metadata["content_type"].Should().Be(expectedContentType);
        msg.Metadata["attachment_url"].Should().Be(url);
        msg.Metadata["attachment_name"].Should().Be("tai-lieu.pdf");
    }

    [Fact]
    public void ParseEnvelope_CaptionPlusPhoto_PreservesCaptionAndDoesNotReplaceWithUrl()
    {
        const string caption = "Em gui anh san pham a";
        const string photoUrl = "https://cdn.example.com/product.jpg";
        var body = MediaWebhook(
            text: caption,
            attachments: $$"""[ { "type": "photo", "url": "{{photoUrl}}" } ]""");

        var msg = PancakeWebhookParser.ParseEnvelope(body)!.Message!;

        msg.Text.Should().Be(caption);
        msg.Metadata["content_type"].Should().Be("photo");
        msg.Metadata["attachment_url"].Should().Be(photoUrl);
    }

    [Fact]
    public void ParseEnvelope_MultipleAttachments_MapsFirstOnlyAndLogsOmittedCountWithoutLeakingUrlsOrContent()
    {
        const string firstUrl = "https://cdn.example.com/first-secret.jpg";
        const string secondUrl = "https://cdn.example.com/second-secret.jpg";
        const string caption = "Secret customer caption";
        var logger = new RecordingLogger();
        var body = MediaWebhook(
            text: caption,
            attachments: $$"""
            [
              { "type": "photo", "url": "{{firstUrl}}" },
              { "type": "video", "url": "{{secondUrl}}" },
              { "type": "file", "url": "https://cdn.example.com/third.pdf", "name": "third.pdf" }
            ]
            """);

        var msg = PancakeWebhookParser.ParseEnvelope(body, logger)!.Message!;

        msg.Text.Should().Be(caption);
        msg.Metadata["content_type"].Should().Be("photo");
        msg.Metadata["attachment_url"].Should().Be(firstUrl);
        logger.Entries.Should().Contain(e => e.Contains('2') && e.Contains("omitted", StringComparison.OrdinalIgnoreCase));
        logger.Entries.Should().NotContain(e =>
            e.Contains(firstUrl, StringComparison.Ordinal)
            || e.Contains(secondUrl, StringComparison.Ordinal)
            || e.Contains(caption, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("ftp://files.example.com/a.zip")]
    [InlineData("/relative/path.jpg")]
    public void ParseEnvelope_UnsafeAttachmentUrl_IsRejectedAndLoggedWithoutUrl(string unsafeUrl)
    {
        var logger = new RecordingLogger();
        var body = MediaWebhook(
            text: "",
            attachments: $$"""[ { "type": "photo", "url": "{{unsafeUrl}}" } ]""");

        var env = PancakeWebhookParser.ParseEnvelope(body, logger);

        env.Should().NotBeNull();
        env!.Message.Should().BeNull();
        logger.Entries.Should().Contain(e => e.Contains("unsafe", StringComparison.OrdinalIgnoreCase));
        logger.Entries.Should().NotContain(e => e.Contains(unsafeUrl, StringComparison.Ordinal));
    }

    [Fact]
    public void ParseEnvelope_MissingExternalMessageId_IsRejectedAndLogged()
    {
        var logger = new RecordingLogger();
        var body = MediaWebhook(
            messageId: "",
            text: "hello",
            attachments: """[ { "type": "photo", "url": "https://cdn.example.com/p.jpg" } ]""");

        var env = PancakeWebhookParser.ParseEnvelope(body, logger);

        env.Should().NotBeNull();
        env!.Message.Should().BeNull();
        logger.Entries.Should().Contain(e => e.Contains("external_message_id", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ParseEnvelope_MissingConversationId_IsRejectedAndLogged()
    {
        var logger = new RecordingLogger();
        var body = MediaWebhook(
            conversationId: "",
            text: "hello");

        var env = PancakeWebhookParser.ParseEnvelope(body, logger);

        env.Should().NotBeNull();
        env!.Message.Should().BeNull();
        logger.Entries.Should().Contain(e => e.Contains("conversation_id", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task IngestAsync_MediaOnlyMessage_PersistsOneRowAndPublishesAttachmentUrlInEvent()
    {
        await using var fixture = await IngestFixture.CreateAsync();
        const string photoUrl = "https://cdn.example.com/media-only.jpg";
        var body = MediaWebhook(
            messageId: "m_photo_only_1",
            text: "",
            attachments: $$"""[ { "type": "photo", "url": "{{photoUrl}}" } ]""");
        var channelMessage = PancakeWebhookParser.ParseEnvelope(body)!.Message!;

        var result = await fixture.Ingestor.IngestAsync(fixture.TenantId, channelMessage);
        var dupResult = await fixture.Ingestor.IngestAsync(fixture.TenantId, channelMessage);

        result.Deduplicated.Should().BeFalse();
        result.MessageId.Should().NotBeNull();
        dupResult.Deduplicated.Should().BeTrue();

        var dbMessages = await fixture.Db.Messages.IgnoreQueryFilters().ToListAsync();
        dbMessages.Should().HaveCount(1);
        dbMessages[0].Content.Should().BeEmpty();
        dbMessages[0].ContentType.Should().Be("photo");
        dbMessages[0].AttachmentUrl.Should().Be(photoUrl);

        fixture.Notifier.Events.Should().ContainSingle();
        var evt = fixture.Notifier.Events[0];
        evt.MessageId.Should().Be(result.MessageId!.Value);
        evt.Content.Should().BeEmpty();
        evt.ContentType.Should().Be("photo");
        evt.AttachmentUrl.Should().Be(photoUrl);
    }

    [Fact]
    public async Task IngestAsync_CaptionPlusPhoto_PreservesCaptionAndAttachmentUrlInDbAndEvent()
    {
        await using var fixture = await IngestFixture.CreateAsync();
        const string caption = "Gia bao nhieu vay shop?";
        const string photoUrl = "https://cdn.example.com/item.jpg";
        var body = MediaWebhook(
            messageId: "m_caption_photo_1",
            text: caption,
            attachments: $$"""[ { "type": "photo", "url": "{{photoUrl}}" } ]""");
        var channelMessage = PancakeWebhookParser.ParseEnvelope(body)!.Message!;

        var result = await fixture.Ingestor.IngestAsync(fixture.TenantId, channelMessage);

        var dbMessage = await fixture.Db.Messages.IgnoreQueryFilters().SingleAsync(m => m.Id == result.MessageId);
        dbMessage.Content.Should().Be(caption);
        dbMessage.ContentType.Should().Be("photo");
        dbMessage.AttachmentUrl.Should().Be(photoUrl);

        fixture.Notifier.Events.Should().ContainSingle();
        var evt = fixture.Notifier.Events[0];
        evt.Content.Should().Be(caption);
        evt.ContentType.Should().Be("photo");
        evt.AttachmentUrl.Should().Be(photoUrl);
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<string> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add(formatter(state, exception));
    }

    private sealed class RecordingInboxNotifier : IInboxNotifier
    {
        public List<InboxMessageEvent> Events { get; } = [];
        public Task NotifyMessageAsync(Guid tenantId, InboxMessageEvent evt, CancellationToken ct = default)
        {
            Events.Add(evt);
            return Task.CompletedTask;
        }
        public Task NotifyMessageStatusAsync(Guid tenantId, InboxMessageStatusEvent evt, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyConversationUpdatedAsync(Guid tenantId, InboxConversationEvent evt, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyTypingAsync(Guid tenantId, InboxTypingEvent evt, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class IngestFixture(
        SqliteConnection connection,
        AppDbContext db,
        ChannelMessageIngestor ingestor,
        RecordingInboxNotifier notifier,
        Guid tenantId) : IAsyncDisposable
    {
        public AppDbContext Db { get; } = db;
        public ChannelMessageIngestor Ingestor { get; } = ingestor;
        public RecordingInboxNotifier Notifier { get; } = notifier;
        public Guid TenantId { get; } = tenantId;

        public static async Task<IngestFixture> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=False");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            var db = new AppDbContext(options, new NullTenantAccessor());
            await db.Database.EnsureCreatedAsync();

            var tenantId = Guid.NewGuid();
            var inbox = Inbox.Create(tenantId, "Zalo OA", "zalo", "pzl_111");
            db.Inboxes.Add(inbox);
            await db.SaveChangesAsync();

            var notifier = new RecordingInboxNotifier();
            var clock = Substitute.For<IClock>();
            clock.UtcNow.Returns(new DateTimeOffset(2026, 12, 4, 6, 0, 0, TimeSpan.Zero));
            var embeddingSync = Substitute.For<IContactEmbeddingSync>();
            var pii = new RegexPiiRedactor();
            var logger = Substitute.For<ILogger<ChannelMessageIngestor>>();
            var ingestor = new ChannelMessageIngestor(db, notifier, clock, embeddingSync, pii, logger);

            return new IngestFixture(connection, db, ingestor, notifier, tenantId);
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
