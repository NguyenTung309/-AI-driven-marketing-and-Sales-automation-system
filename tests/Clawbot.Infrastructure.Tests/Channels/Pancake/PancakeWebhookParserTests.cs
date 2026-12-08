using Clawbot.Infrastructure.Channels.Pancake;
using FluentAssertions;

namespace Clawbot.Infrastructure.Tests.Channels.Pancake;

public sealed class PancakeWebhookParserTests
{
    // Dựng payload bằng tham số (không Replace chuỗi nhiều dòng: CRLF trên Windows làm vỡ test).
    private static string Messaging(
        string text = "alo shop",
        string messageType = "INBOX",
        string post = "null",
        string senderId = "222",
        string senderName = "Khach A",
        string attachments = "[]") => $$"""
    {
      "page_id": "pzl_111",
      "event_type": "messaging",
      "data": {
        "conversation": { "id": "pzl_111_222", "type": "INBOX", "from": { "id": "222", "name": "Khach A" }, "read_watermarks": null },
        "message": {
          "id": "m_1", "conversation_id": "pzl_111_222", "page_id": "pzl_111",
          "message": "{{text}}", "original_message": "{{text}}", "type": "{{messageType}}",
          "inserted_at": "2024-12-25T11:06:07.000000",
          "from": { "id": "{{senderId}}", "name": "{{senderName}}" },
          "attachments": {{attachments}}
        },
        "post": {{post}}
      }
    }
    """;

    [Fact]
    public void Messaging_Inbox_MapsChannelMessage()
    {
        var env = PancakeWebhookParser.ParseEnvelope(Messaging());

        env.Should().NotBeNull();
        env!.EventType.Should().Be("messaging");
        env.PageId.Should().Be("pzl_111");
        var msg = env.Message!;
        msg.Channel.Should().Be("zalo");
        msg.ExternalThreadId.Should().Be("pzl_111:pzl_111_222");
        msg.ExternalUserId.Should().Be("222");
        msg.Text.Should().Be("alo shop");
        msg.MessageType.Should().Be("text");
        msg.ParentPostId.Should().BeNull();
        msg.SentAt.Should().Be(new DateTimeOffset(2024, 12, 25, 11, 6, 7, TimeSpan.Zero));
        msg.Metadata["external_message_id"].Should().Be("m_1");
        msg.Metadata["page_id"].Should().Be("pzl_111");
        msg.Metadata["sender_name"].Should().Be("Khach A");
        msg.Metadata["conversation_name"].Should().Be("Khach A");
        msg.Metadata["from_id"].Should().Be("222");
        msg.Metadata["content_type"].Should().Be("text");
        msg.Metadata.Should().NotContainKey("is_owner");
    }

    [Fact]
    public void Messaging_TypeDecidedByMessageType_NotPostPresence()
    {
        // Ví dụ trong docs: conversation.type INBOX nhưng post có dữ liệu — vẫn là tin inbox.
        var body = Messaging(post: """{ "id": "post_9", "type": "COMMENT" }""");

        var msg = PancakeWebhookParser.ParseEnvelope(body)!.Message!;

        msg.MessageType.Should().Be("text");
        msg.ParentPostId.Should().BeNull();
    }

    [Fact]
    public void Messaging_Comment_SetsParentPost()
    {
        var body = Messaging(messageType: "COMMENT", post: """{ "id": "post_9" }""");

        var msg = PancakeWebhookParser.ParseEnvelope(body)!.Message!;

        msg.MessageType.Should().Be("comment");
        msg.ParentPostId.Should().Be("post_9");
    }

    [Fact]
    public void Messaging_PageEcho_MarksOwner()
    {
        var msg = PancakeWebhookParser.ParseEnvelope(Messaging(senderId: "pzl_111", senderName: "Shop"))!.Message!;

        msg.Metadata["is_owner"].Should().Be("true");
        msg.Metadata["conversation_name"].Should().Be("Khach A");
    }

    [Fact]
    public void Messaging_PhotoOnly_UsesAttachment()
    {
        var body = Messaging(text: "", attachments: """[ { "type": "photo", "url": "https://cdn.example/p.jpg" } ]""");

        var msg = PancakeWebhookParser.ParseEnvelope(body)!.Message!;

        msg.Text.Should().BeEmpty();
        msg.Metadata["attachment_url"].Should().Be("https://cdn.example/p.jpg");
        msg.Metadata["content_type"].Should().Be("photo");
    }

    [Fact]
    public void Messaging_NoTextNoAttachment_HasNoMessage() =>
        PancakeWebhookParser.ParseEnvelope(Messaging(text: ""))!.Message.Should().BeNull();

    [Fact]
    public void ConnectStatus_Parsed()
    {
        const string body = """
        { "event_type": "connect_status", "page_id": "100", "request_id": "r1", "timestamp": 1784255157,
          "data": { "connect_status": "disconnected", "page_id": "100" } }
        """;

        var env = PancakeWebhookParser.ParseEnvelope(body)!;

        env.EventType.Should().Be("connect_status");
        env.PageId.Should().Be("100");
        env.ConnectStatus.Should().Be("disconnected");
        env.Timestamp.Should().Be(DateTimeOffset.FromUnixTimeSeconds(1784255157));
        env.Message.Should().BeNull();
    }

    [Fact]
    public void Subscription_WithoutPageId_Parsed()
    {
        var env = PancakeWebhookParser.ParseEnvelope("""{ "event_type": "subscription", "data": { "subscription": { "id": "X" } } }""")!;

        env.EventType.Should().Be("subscription");
        env.PageId.Should().BeNull();
    }

    [Fact]
    public void Conversation_ReadWatermarksArray_DoesNotBreakParsing()
    {
        const string body = """
        { "event_type": "conversation", "page_id": "100", "timestamp": 1,
          "data": { "conversation": { "id": "100_2", "read_watermarks": [ { "psid": "2" } ], "tags": [2,3] } } }
        """;

        PancakeWebhookParser.ParseEnvelope(body)!.EventType.Should().Be("conversation");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{ "page_id": "1" }""")]
    public void Invalid_ReturnsNull(string body) =>
        PancakeWebhookParser.ParseEnvelope(body).Should().BeNull();

    [Theory]
    [InlineData("pzl_1", "zalo")]
    [InlineData("tt_1", "tiktok")]
    [InlineData("ttm_-000abc", "tiktok")]
    [InlineData("ig_1", "instagram")]
    [InlineData("102816772637000", "facebook")]
    public void PlatformFromPageId_Maps(string pageId, string expected) =>
        PancakeWebhookParser.PlatformFromPageId(pageId).Should().Be(expected);

    [Theory]
    [InlineData("1735124767", 1735124767L)]        // seconds
    [InlineData("1735124767123", 1735124767L)]     // milliseconds
    [InlineData("\"1735124767\"", 1735124767L)]  // numeric string
    public void ConnectStatus_TimestampFormats_AreAccepted(string timestamp, long expectedSeconds)
    {
        var json = $$"""{ "event_type": "connect_status", "page_id": "pzl_111", "timestamp": {{timestamp}}, "data": { "connect_status": "connected" } }""";

        var env = PancakeWebhookParser.ParseEnvelope(json);

        env.Should().NotBeNull();
        env!.Timestamp.Should().Be(DateTimeOffset.FromUnixTimeSeconds(expectedSeconds));
    }

    [Theory]
    [InlineData("\"soon\"")]
    [InlineData("-5")]
    [InlineData("{}")]
    public void ConnectStatus_UnusableTimestamp_KeepsEventWithoutTimestamp(string timestamp)
    {
        var json = $$"""{ "event_type": "connect_status", "page_id": "pzl_111", "timestamp": {{timestamp}}, "data": { "connect_status": "connected" } }""";

        var env = PancakeWebhookParser.ParseEnvelope(json);

        env.Should().NotBeNull();
        env!.Timestamp.Should().BeNull();
        env.ConnectStatus.Should().Be("connected");
    }

    [Fact]
    public void NumericPageId_IsReadAsString()
    {
        var json = """{ "event_type": "connect_status", "page_id": 123456789012345, "data": { "connect_status": "disconnected" } }""";

        var env = PancakeWebhookParser.ParseEnvelope(json);

        env.Should().NotBeNull();
        env!.PageId.Should().Be("123456789012345");
    }
}
