using System.Collections.Concurrent;
using Clawbot.Agents.Core.Skills.Nlp;
using Clawbot.Domain.Channels;
using Clawbot.Domain.Conversations;
using Clawbot.Infrastructure.Channels;
using Clawbot.Infrastructure.Channels.Pancake;
using Clawbot.Infrastructure.Jobs;
using Clawbot.Infrastructure.Messaging;
using Clawbot.Infrastructure.Persistence;
using Clawbot.Infrastructure.Vectors;
using Clawbot.SharedKernel.Channels;
using Clawbot.SharedKernel.Inbox;
using Clawbot.SharedKernel.Multitenancy;
using Clawbot.SharedKernel.Time;
using FluentAssertions;
using MassTransit;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Clawbot.Infrastructure.Tests;

public sealed class PancakeWebhookRecoveryTests
{
    [Fact]
    public async Task SchedulingFailureAfterCommit_ReplayRecoversWithOneEventualReplyAndNoDuplicateMessage()
    {
        await using var fx = await RecoveryFixture.CreateAsync();
        fx.DebouncerFailuresRemaining = 1;

        var msg = CustomerTextMessage("m_recover_replay_1", "Em muon hoi gia khoa hoc");
        var envelope = new ChannelInboundMessageReceived(fx.TenantId, msg);

        // 1st delivery: ingestor commits message, debouncer throws -> caught by consumer.
        await fx.ConsumeAsync(envelope);

        var messagesAfterFirst = await fx.Db.Messages.IgnoreQueryFilters().ToListAsync();
        messagesAfterFirst.Should().ContainSingle(m => m.ExternalMessageId == "m_recover_replay_1");
        fx.ChatAgent.ReplyCalls.Should().Be(0);

        // 2nd delivery (replay): ingestor dedups, consumer must still recover scheduling for hanging customer message.
        await fx.ConsumeAsync(envelope);

        var messagesAfterReplay = await fx.Db.Messages.IgnoreQueryFilters()
            .Where(m => m.Direction == "in")
            .ToListAsync();
        messagesAfterReplay.Should().ContainSingle(m => m.ExternalMessageId == "m_recover_replay_1");
        fx.ChatAgent.ReplyCalls.Should().Be(1);

        // 3rd delivery (late replay after AI already replied): no duplicate message and no second AI reply.
        await fx.ConsumeAsync(envelope);

        var allInbound = await fx.Db.Messages.IgnoreQueryFilters()
            .Where(m => m.Direction == "in")
            .ToListAsync();
        allInbound.Should().ContainSingle();
        fx.ChatAgent.ReplyCalls.Should().Be(1);
    }

    [Fact]
    public async Task SchedulingFailureAfterCommit_SweeperRecoversWithoutReplayWithOneEventualReply()
    {
        await using var fx = await RecoveryFixture.CreateAsync();
        fx.DebouncerFailuresRemaining = 1;

        var oldSentAt = DateTimeOffset.UtcNow.AddMinutes(-2);
        var msg = CustomerTextMessage("m_recover_sweep_1", "Tu van giup em goi VIP", sentAt: oldSentAt);
        await fx.ConsumeAsync(new ChannelInboundMessageReceived(fx.TenantId, msg));

        fx.ChatAgent.ReplyCalls.Should().Be(0);

        // Sweeper runs (no replay arrived).
        await fx.ResumeJob.RunAsync(CancellationToken.None);

        fx.ChatAgent.ReplyCalls.Should().Be(1);
        var inbound = await fx.Db.Messages.IgnoreQueryFilters()
            .Where(m => m.Direction == "in")
            .ToListAsync();
        inbound.Should().ContainSingle();

        // Sweeper runs again -> already answered, must not reply twice.
        await fx.ResumeJob.RunAsync(CancellationToken.None);
        fx.ChatAgent.ReplyCalls.Should().Be(1);
    }

    [Fact]
    public async Task Sweeper_DoesNotBypassDebounceWindowForFreshInboundMessage()
    {
        await using var fx = await RecoveryFixture.CreateAsync();
        fx.DebouncerFailuresRemaining = 1;

        var freshSentAt = DateTimeOffset.UtcNow;
        var msg = CustomerTextMessage("m_fresh_1", "Tin nhan vua moi gui", sentAt: freshSentAt);
        await fx.ConsumeAsync(new ChannelInboundMessageReceived(fx.TenantId, msg));

        await fx.ResumeJob.RunAsync(CancellationToken.None);

        fx.ChatAgent.ReplyCalls.Should().Be(0);
    }

    [Theory]
    [InlineData(-10)]      // between recovery windows
    [InlineData(-60)]      // after the last recovery window
    [InlineData(-2880)]    // pre-deploy history (2 days old)
    public async Task Sweeper_DoesNotAnswerMessagesOutsideRecoveryWindows(int ageMinutes)
    {
        await using var fx = await RecoveryFixture.CreateAsync();
        fx.DebouncerFailuresRemaining = 1;

        var msg = CustomerTextMessage("m_stale_1", "Tin cu chua tra loi", sentAt: DateTimeOffset.UtcNow.AddMinutes(ageMinutes));
        await fx.ConsumeAsync(new ChannelInboundMessageReceived(fx.TenantId, msg));

        await fx.ResumeJob.RunAsync(CancellationToken.None);

        fx.ChatAgent.ReplyCalls.Should().Be(0);
    }

    [Fact]
    public async Task Sweeper_DoesNotRetryGuardrailBlockedReply()
    {
        await using var fx = await RecoveryFixture.CreateAsync();
        fx.DebouncerFailuresRemaining = 1;
        fx.ChatAgent.BlockReplies = true;

        var msg = CustomerTextMessage("m_blocked_1", "Cau hoi bi guardrail chan", sentAt: DateTimeOffset.UtcNow.AddMinutes(-2));
        await fx.ConsumeAsync(new ChannelInboundMessageReceived(fx.TenantId, msg));

        await fx.ResumeJob.RunAsync(CancellationToken.None);
        await fx.ResumeJob.RunAsync(CancellationToken.None);

        fx.ChatAgent.ReplyCalls.Should().Be(1);
    }

    [Fact]
    public async Task Sweeper_CommentThreadsDoNotStarveChatRecovery()
    {
        await using var fx = await RecoveryFixture.CreateAsync();
        var commentAt = DateTimeOffset.UtcNow.AddMinutes(-2);
        for (var i = 0; i < 60; i++)
        {
            var comment = new ChannelMessage(
                Channel: "facebook",
                ExternalThreadId: $"fb_page_1:post_1_comment_{i}",
                ExternalUserId: $"cust_{i}",
                Text: "Ib gia giup shop",
                SentAt: commentAt,
                Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["external_message_id"] = $"m_starve_comment_{i}",
                    ["page_id"] = "fb_page_1",
                    ["sender_id"] = $"cust_{i}",
                },
                MessageType: "comment",
                ParentPostId: "post_1");
            await fx.ConsumeAsync(new ChannelInboundMessageReceived(fx.TenantId, comment));
        }

        fx.DebouncerFailuresRemaining = 1;
        // Older than every comment, so it sorts after all of them by LastMessageAt.
        var chat = CustomerTextMessage("m_starve_chat_1", "Tu van giup em", sentAt: DateTimeOffset.UtcNow.AddMinutes(-2.5));
        await fx.ConsumeAsync(new ChannelInboundMessageReceived(fx.TenantId, chat));

        await fx.ResumeJob.RunAsync(CancellationToken.None);

        fx.ChatAgent.ReplyCalls.Should().Be(1);
    }

    [Fact]
    public async Task MediaOnlyMessage_HasNoSyntheticProseAndTriggersNoAiReply()
    {
        await using var fx = await RecoveryFixture.CreateAsync();

        var webhookJson = """
        {
          "page_id": "pzl_111",
          "event_type": "messaging",
          "timestamp": 1735124767,
          "data": {
            "conversation": {
              "id": "pzl_111_222",
              "type": "INBOX",
              "from": { "id": "222", "name": "Khach Media" }
            },
            "message": {
              "id": "m_media_only_1",
              "conversation_id": "pzl_111_222",
              "page_id": "pzl_111",
              "message": "",
              "original_message": "",
              "type": "INBOX",
              "inserted_at": "2024-12-25T11:06:07.000000",
              "from": { "id": "222", "name": "Khach Media" },
              "attachments": [
                { "type": "photo", "url": "https://cdn.example.com/photo.jpg" }
              ]
            }
          }
        }
        """;

        var env = PancakeWebhookParser.ParseEnvelope(webhookJson);
        env.Should().NotBeNull();
        env!.Message.Should().NotBeNull();

        await fx.ConsumeAsync(new ChannelInboundMessageReceived(fx.TenantId, env.Message!));
        await fx.ResumeJob.RunAsync(CancellationToken.None);

        var dbMsg = await fx.Db.Messages.IgnoreQueryFilters().SingleAsync();
        dbMsg.Content.Should().BeEmpty();
        dbMsg.OriginalContent.Should().BeEmpty();
        dbMsg.ContentType.Should().Be("photo");
        dbMsg.AttachmentUrl.Should().Be("https://cdn.example.com/photo.jpg");
        fx.ScheduleCalls.Should().Be(0);
        fx.ChatAgent.ReplyCalls.Should().Be(0);
    }

    [Fact]
    public async Task OwnerEchoAndComment_KeepExistingEligibilityPolicyWithNoChatAiReply()
    {
        await using var fx = await RecoveryFixture.CreateAsync();

        var ownerEcho = new ChannelMessage(
            Channel: "zalo",
            ExternalThreadId: "pzl_111_222",
            ExternalUserId: "pzl_111",
            Text: "Tin nhan tu admin",
            SentAt: DateTimeOffset.UtcNow.AddMinutes(-2),
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["external_message_id"] = "m_owner_1",
                ["page_id"] = "pzl_111",
                ["sender_id"] = "pzl_111",
                ["is_owner"] = "true",
            });

        var commentMsg = new ChannelMessage(
            Channel: "facebook",
            ExternalThreadId: "fb_page_1:post_1_comment_1",
            ExternalUserId: "cust_999",
            Text: "Ib gia giup shop",
            SentAt: DateTimeOffset.UtcNow.AddMinutes(-2),
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["external_message_id"] = "m_comment_1",
                ["page_id"] = "fb_page_1",
                ["sender_id"] = "cust_999",
            },
            MessageType: "comment",
            ParentPostId: "post_1");

        await fx.ConsumeAsync(new ChannelInboundMessageReceived(fx.TenantId, ownerEcho));
        await fx.ConsumeAsync(new ChannelInboundMessageReceived(fx.TenantId, commentMsg));
        await fx.ResumeJob.RunAsync(CancellationToken.None);

        fx.ScheduleCalls.Should().Be(0);
        fx.ChatAgent.ReplyCalls.Should().Be(0);

        var msgs = await fx.Db.Messages.IgnoreQueryFilters().ToListAsync();
        msgs.Should().ContainSingle(m => m.ExternalMessageId == "m_owner_1" && m.Direction == "out" && m.SenderType == "user");
        msgs.Should().ContainSingle(m => m.ExternalMessageId == "m_comment_1" && m.MessageType == "comment" && m.Direction == "in");
    }

    [Fact]
    public async Task SaleSend_OwnerEchoAfterResponse_DeduplicatesToOneMessageAndRespectsHandoverPause()
    {
        await using var fx = await RecoveryFixture.CreateAsync();
        const string saleText = "Chao anh, em tu van minh a";
        const string extId = "ext_sale_after_1";

        // Customer message first, then AI not yet replied or Sale jumps in.
        await fx.ConsumeAsync(new ChannelInboundMessageReceived(
            fx.TenantId,
            CustomerTextMessage("m_cust_before_sale_1", "Shop oi", sentAt: DateTimeOffset.UtcNow.AddMinutes(-3))));
        fx.ChatAgent.ResetCount();

        var conv = await fx.Db.Conversations.IgnoreQueryFilters().SingleAsync();
        var provider = new FakeChannelAdapter(extId);

        // Sale send completes and persists externalMessageId + handover pause BEFORE owner echo arrives.
        var pending = conv.AppendMessage("out", "user", saleText, "text", DateTimeOffset.UtcNow,
            senderUserId: Guid.NewGuid(), status: "pending_send");
        await fx.Db.SaveChangesAsync();

        var returnedId = await provider.SendAsync(fx.TenantId, conv.Platform, conv.ExternalThreadId, saleText, CancellationToken.None);
        pending.SetExternalMessageId(returnedId!);
        pending.MarkSent();
        conv.PauseAiAutoReplyUntil(DateTimeOffset.UtcNow.AddMinutes(5));
        await fx.Db.SaveChangesAsync();

        // Owner echo arrives AFTER Sale send response completes.
        var echo = OwnerEchoMessage(extId, $"<div>{saleText}</div>", DateTimeOffset.UtcNow);
        await fx.ConsumeAsync(new ChannelInboundMessageReceived(fx.TenantId, echo));

        // Sweeper runs while handover pause is still active.
        await fx.ResumeJob.RunAsync(CancellationToken.None);

        var outbound = await fx.Db.Messages.IgnoreQueryFilters()
            .Where(m => m.ConversationId == conv.Id && m.Direction == "out" && m.SenderType == "user")
            .ToListAsync();
        outbound.Should().ContainSingle();
        outbound[0].ExternalMessageId.Should().Be(extId);
        outbound[0].Status.Should().Be("sent");

        var reloadedConv = await fx.Db.Conversations.IgnoreQueryFilters().SingleAsync(c => c.Id == conv.Id);
        reloadedConv.AiAutoReplyEnabled.Should().BeFalse();
        reloadedConv.AiAutoReplyResumeAt.Should().NotBeNull();
        fx.ChatAgent.ReplyCalls.Should().Be(0);
    }

    [Fact]
    public async Task SaleSend_OwnerEchoBeforeResponseCompletes_DeduplicatesToOneMessageAndRespectsHandoverPause()
    {
        await using var fx = await RecoveryFixture.CreateAsync();
        const string saleText = "Ben em con hang san anh nhe";
        const string extId = "ext_sale_before_1";

        var conv = Conversation.Open(fx.TenantId, "zalo", "pzl_111_222", DateTimeOffset.UtcNow.AddMinutes(-5));
        fx.Db.Conversations.Add(conv);
        await fx.Db.SaveChangesAsync();

        // Simulate Sale outbound persisting pending_send before calling provider.
        var saleMsg = conv.AppendMessage("out", "user", saleText, "text", DateTimeOffset.UtcNow,
            senderUserId: Guid.NewGuid(), status: "pending_send");
        await fx.Db.SaveChangesAsync();

        var echoArrived = false;
        var provider = new FakeChannelAdapter(extId, onSendInFlightAsync: async () =>
        {
            // Pancake owner echo arrives BEFORE provider SendAsync response returns.
            var echo = OwnerEchoMessage(extId, $"<div>{saleText}</div>", DateTimeOffset.UtcNow);
            await fx.ConsumeAsync(new ChannelInboundMessageReceived(fx.TenantId, echo));
            echoArrived = true;
        });

        var returnedId = await provider.SendAsync(fx.TenantId, conv.Platform, conv.ExternalThreadId, saleText, CancellationToken.None);
        echoArrived.Should().BeTrue();

        saleMsg.SetExternalMessageId(returnedId!);
        saleMsg.MarkSent();
        conv.PauseAiAutoReplyUntil(DateTimeOffset.UtcNow.AddMinutes(5));
        await fx.Db.SaveChangesAsync();

        // Sweeper runs while handover pause is still active.
        await fx.ResumeJob.RunAsync(CancellationToken.None);

        var outbound = await fx.Db.Messages.IgnoreQueryFilters()
            .Where(m => m.ConversationId == conv.Id && m.Direction == "out")
            .ToListAsync();
        outbound.Should().ContainSingle();
        outbound[0].ExternalMessageId.Should().Be(extId);
        outbound[0].Status.Should().Be("sent");

        var reloadedConv = await fx.Db.Conversations.IgnoreQueryFilters().SingleAsync(c => c.Id == conv.Id);
        reloadedConv.AiAutoReplyEnabled.Should().BeFalse();
        reloadedConv.AiAutoReplyResumeAt.Should().NotBeNull();
        fx.ChatAgent.ReplyCalls.Should().Be(0);
    }

    private static ChannelMessage CustomerTextMessage(string externalId, string text, DateTimeOffset? sentAt = null) =>
        new(
            Channel: "zalo",
            ExternalThreadId: "pzl_111_222",
            ExternalUserId: "222",
            Text: text,
            SentAt: sentAt ?? DateTimeOffset.UtcNow,
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["external_message_id"] = externalId,
                ["page_id"] = "pzl_111",
                ["sender_id"] = "222",
                ["sender_name"] = "Khach Hang",
            });

    private static ChannelMessage OwnerEchoMessage(string externalId, string text, DateTimeOffset sentAt) =>
        new(
            Channel: "zalo",
            ExternalThreadId: "pzl_111_222",
            ExternalUserId: "pzl_111",
            Text: text,
            SentAt: sentAt,
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["external_message_id"] = externalId,
                ["page_id"] = "pzl_111",
                ["sender_id"] = "pzl_111",
                ["is_owner"] = "true",
            });

    private sealed class FakeChannelAdapter(string messageId, Func<Task>? onSendInFlightAsync = null) : IChannelAdapter
    {
        public string Name => "zalo";
        public int SendCalls { get; private set; }

        public Task<bool> VerifyWebhookSignatureAsync(Guid tenantId, string rawBody, IReadOnlyDictionary<string, string> headers, CancellationToken ct = default) =>
            Task.FromResult(true);

        public Task<IReadOnlyList<ChannelMessage>> ParseAsync(string rawBody, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ChannelMessage>>([]);

        public async Task<string?> SendAsync(Guid tenantId, string platform, string externalThreadId, string text, CancellationToken ct = default)
        {
            SendCalls++;
            if (onSendInFlightAsync is not null)
                await onSendInFlightAsync();
            return messageId;
        }
    }

    private sealed class RecordingChatAutoReplyGateway(AppDbContext db) : IChatAutoReplyGateway
    {
        private int _calls;
        public int ReplyCalls => Volatile.Read(ref _calls);

        public void ResetCount() => Interlocked.Exchange(ref _calls, 0);

        // Simulates a guardrail-blocked reply: the AI draft is stored as out+blocked and never reaches the customer.
        public bool BlockReplies { get; set; }

        public async Task ReplyAsync(Guid tenantId, Guid conversationId, string userText, IReadOnlyList<string> history, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _calls);
            var conv = await db.Conversations.IgnoreQueryFilters()
                .FirstAsync(c => c.Id == conversationId && c.TenantId == tenantId, ct);
            conv.AppendMessage("out", "agent", $"AI reply to: {userText}", "text", DateTimeOffset.UtcNow,
                externalMessageId: $"ai_{Guid.NewGuid():N}", status: BlockReplies ? "blocked" : "sent");
            await db.SaveChangesAsync(ct);
        }
    }

    private sealed class FailingOrImmediateDebouncer(RecoveryFixture owner) : IAiReplyDebouncer
    {
        public void Schedule(Guid tenantId, Guid conversationId)
        {
            owner.OnScheduleCalled(tenantId, conversationId);
        }
    }

    private sealed class RecoveryFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly ServiceProvider _provider;
        private int _scheduleCalls;

        public AppDbContext Db { get; }
        public Guid TenantId { get; }
        public RecordingChatAutoReplyGateway ChatAgent { get; }
        public AiAutoReplyResumer Resumer { get; }
        public AiAutoReplyResumeJob ResumeJob { get; }
        public ChannelInboundMessageConsumer Consumer { get; }
        public int DebouncerFailuresRemaining { get; set; }
        public int ScheduleCalls => Volatile.Read(ref _scheduleCalls);

        private RecoveryFixture(
            SqliteConnection connection,
            ServiceProvider provider,
            AppDbContext db,
            Guid tenantId,
            RecordingChatAutoReplyGateway chatAgent,
            AiAutoReplyResumer resumer,
            AiAutoReplyResumeJob resumeJob,
            ChannelInboundMessageConsumer consumer)
        {
            _connection = connection;
            _provider = provider;
            Db = db;
            TenantId = tenantId;
            ChatAgent = chatAgent;
            Resumer = resumer;
            ResumeJob = resumeJob;
            Consumer = consumer;
        }

        public static async Task<RecoveryFixture> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=False");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            var db = new AppDbContext(options, new NullTenantAccessor());
            await db.Database.EnsureCreatedAsync();

            var tenantId = Guid.NewGuid();
            db.Inboxes.Add(Inbox.Create(tenantId, "Zalo OA", "zalo", "pzl_111"));
            await db.SaveChangesAsync();

            var notifier = Substitute.For<IInboxNotifier>();
            var clock = Substitute.For<IClock>();
            clock.UtcNow.Returns(_ => DateTimeOffset.UtcNow);
            var embeddingSync = Substitute.For<IContactEmbeddingSync>();
            var pii = new RegexPiiRedactor();
            var ingestor = new ChannelMessageIngestor(
                db, notifier, clock, embeddingSync, pii, NullLogger<ChannelMessageIngestor>.Instance);

            var chatAgent = new RecordingChatAutoReplyGateway(db);
            var resumer = new AiAutoReplyResumer(db, chatAgent, notifier, NullLogger<AiAutoReplyResumer>.Instance);
            var resumeJob = new AiAutoReplyResumeJob(db, resumer, NullLogger<AiAutoReplyResumeJob>.Instance);

            var services = new ServiceCollection();
            services.AddScoped<IAiAutoReplyResumer>(_ => resumer);
            var provider = services.BuildServiceProvider();

            RecoveryFixture? holder = null;
            var debouncer = new FailingOrImmediateDebouncerProxy(() => holder!);
            var consumer = new ChannelInboundMessageConsumer(
                ingestor, db, debouncer, NullLogger<ChannelInboundMessageConsumer>.Instance);

            holder = new RecoveryFixture(connection, provider, db, tenantId, chatAgent, resumer, resumeJob, consumer);
            return holder;
        }

        public void OnScheduleCalled(Guid tenantId, Guid conversationId)
        {
            if (DebouncerFailuresRemaining > 0)
            {
                DebouncerFailuresRemaining--;
                throw new InvalidOperationException("Simulated AI scheduling failure after commit");
            }

            Interlocked.Increment(ref _scheduleCalls);
            Resumer.ReplyToHangingCustomerMessageAsync(tenantId, conversationId, CancellationToken.None)
                .GetAwaiter().GetResult();
        }

        public Task ConsumeAsync(ChannelInboundMessageReceived message)
        {
            var ctx = Substitute.For<ConsumeContext<ChannelInboundMessageReceived>>();
            ctx.Message.Returns(message);
            ctx.CancellationToken.Returns(CancellationToken.None);
            return Consumer.Consume(ctx);
        }

        public async ValueTask DisposeAsync()
        {
            await _provider.DisposeAsync();
            await Db.DisposeAsync();
            await _connection.DisposeAsync();
        }

        private sealed class FailingOrImmediateDebouncerProxy(Func<RecoveryFixture> getOwner) : IAiReplyDebouncer
        {
            public void Schedule(Guid tenantId, Guid conversationId) => getOwner().OnScheduleCalled(tenantId, conversationId);
        }
    }

    private sealed class NullTenantAccessor : ITenantAccessor
    {
        public TenantContext? Current => null;
        public TenantContext Require() => throw new InvalidOperationException("No tenant in unit test scope.");
    }
}
