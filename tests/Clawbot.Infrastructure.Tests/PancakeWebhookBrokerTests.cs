using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Clawbot.Agents.Core.Skills.Nlp;
using Clawbot.Domain.Channels;
using Clawbot.Domain.Tenants;
using Clawbot.Infrastructure.Channels;
using Clawbot.Infrastructure.Channels.Pancake;
using Clawbot.Infrastructure.Messaging;
using Clawbot.Infrastructure.Persistence;
using Clawbot.Infrastructure.Vectors;
using Clawbot.SharedKernel.Channels;
using Clawbot.SharedKernel.Inbox;
using Clawbot.SharedKernel.Multitenancy;
using Clawbot.SharedKernel.Time;
using FluentAssertions;
using MassTransit;
using MassTransit.EntityFrameworkCoreIntegration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Clawbot.Infrastructure.Tests;

// Opt-in destructive-to-broker availability test. Use only a dedicated, migrated local SQL database
// and isolated RabbitMQ container. It restarts/stops ONLY the explicitly supplied container.
public sealed class PancakeWebhookBrokerTests
{
    private const string SqlVariable = "CLAWBOT_WEBHOOK_GATE_SQL";
    private const string RabbitVariable = "CLAWBOT_WEBHOOK_GATE_RABBIT";
    private const string ManagementVariable = "CLAWBOT_WEBHOOK_GATE_MANAGEMENT";
    private const string ContainerVariable = "CLAWBOT_WEBHOOK_GATE_CONTAINER";

    [BrokerFact]
    public async Task DirectWebhookPublish_SurvivesConsumerAndBrokerRestarts_WithoutSqlOutbox()
    {
        var sql = Environment.GetEnvironmentVariable(SqlVariable)!;
        var rabbit = new Uri(Environment.GetEnvironmentVariable(RabbitVariable)!);
        var container = Environment.GetEnvironmentVariable(ContainerVariable)!;
        // Prevent accidentally targeting an arbitrary existing application broker.
        container.Should().StartWith("clawbot-webhook-gate-");
        var tenant = Tenant.Create($"gate-{Guid.NewGuid():N}", "Local broker gate", "free", DateTimeOffset.UtcNow);
        var page = $"pzl_gate_{Guid.NewGuid():N}";
        var customerId = $"customer_{Guid.NewGuid():N}";
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(sql).Options;
        await using var db = new AppDbContext(options, new NullTenantAccessor());
        db.Tenants.Add(tenant);
        await db.SaveChangesAsync();
        db.Inboxes.Add(Inbox.Create(tenant.Id, "Local test", "zalo", page));
        await db.SaveChangesAsync();
        var initialOutbox = await db.Set<OutboxMessage>().CountAsync();
        var notifier = Substitute.For<IInboxNotifier>();
        var debouncer = Substitute.For<IAiReplyDebouncer>();
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);

        ServiceProvider ConsumerProvider()
        {
            var services = new ServiceCollection();
            services.AddSingleton<Microsoft.Extensions.Logging.ILoggerFactory>(NullLoggerFactory.Instance);
            services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>));
            services.AddScoped<ITenantAccessor, NullTenantAccessor>();
            services.AddDbContext<AppDbContext>(o => o.UseSqlServer(sql));
            services.AddSingleton(notifier);
            services.AddSingleton(debouncer);
            services.AddSingleton(clock);
            services.AddSingleton(Substitute.For<IContactEmbeddingSync>());
            services.AddSingleton<IPiiRedactor, RegexPiiRedactor>();
            services.AddScoped<IChannelMessageIngestor, ChannelMessageIngestor>();
            services.AddMassTransit(x =>
            {
                x.AddConsumer<ChannelInboundMessageConsumer, ChannelInboundMessageConsumerDefinition>();
                x.UsingRabbitMq((context, cfg) =>
                {
                    cfg.Host(rabbit, host => host.PublisherConfirmation = true);
                    cfg.ConfigureEndpoints(context);
                });
            });
            return services.BuildServiceProvider();
        }

        async Task<int> RowCount() => await db.Messages.IgnoreQueryFilters().CountAsync(m => m.TenantId == tenant.Id);
        async Task WaitRows(int count) => await PollAsync(async () => await RowCount() == count);
        async Task Publish(IBus bus, string id, string type = "photo", string caption = "")
        {
            var payload = JsonSerializer.Serialize(new
            {
                page_id = page, event_type = "messaging", data = new
                {
                    conversation = new { id = $"{page}_{customerId}", type = "INBOX", from = new { id = customerId, name = "Test" } },
                    message = new
                    {
                        id, message = caption, type = "INBOX", inserted_at = DateTimeOffset.UtcNow.ToString("O"),
                        from = new { id = customerId, name = "Test" },
                        attachments = new[] { new { type, url = $"https://cdn.example.test/{id}" } }
                    }
                }
            });
            await new PancakeWebhookHandler(db, bus, clock, NullLogger<PancakeWebhookHandler>.Instance)
                .HandleAsync(payload, CancellationToken.None);
        }

        using var management = new HttpClient { BaseAddress = new Uri(Environment.GetEnvironmentVariable(ManagementVariable)!) };
        management.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(Uri.UnescapeDataString(rabbit.UserInfo))));
        async Task<JsonElement> GetJsonAsync(string path)
        {
            var json = await management.GetStringAsync(path);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }

        Task<JsonElement> Queue() => GetJsonAsync("api/queues/%2F/channel-inbound-message");

        await using (var consumer = ConsumerProvider())
        {
            var bus = consumer.GetRequiredService<IBusControl>();
            await bus.StartAsync();
            await PollAsync(async () => TryGetBoolean(await Queue(), "durable") == true
                && TryGetInt32(await Queue(), "consumers") == 1);

            var messageExchange = await GetJsonAsync("api/exchanges/%2F/Clawbot.SharedKernel.Channels%3AChannelInboundMessageReceived");
            TryGetBoolean(messageExchange, "durable").Should().BeTrue();
            messageExchange.GetProperty("type").GetString().Should().Be("fanout");

            var queueExchange = await GetJsonAsync("api/exchanges/%2F/channel-inbound-message");
            TryGetBoolean(queueExchange, "durable").Should().BeTrue();
            queueExchange.GetProperty("type").GetString().Should().Be("fanout");

            var bindings = await GetJsonAsync("api/bindings/%2F");
            bindings.EnumerateArray().Should().Contain(b =>
                TryGetString(b, "source") == "Clawbot.SharedKernel.Channels:ChannelInboundMessageReceived"
                && TryGetString(b, "destination") == "channel-inbound-message"
                && TryGetString(b, "destination_type") == "exchange");
            bindings.EnumerateArray().Should().Contain(b =>
                TryGetString(b, "source") == "channel-inbound-message"
                && TryGetString(b, "destination") == "channel-inbound-message"
                && TryGetString(b, "destination_type") == "queue");

            await Publish(bus, "active");
            await WaitRows(1);
            await bus.StopAsync();
        }

        await using var publisherProvider = new ServiceCollection()
            .AddSingleton<Microsoft.Extensions.Logging.ILoggerFactory>(NullLoggerFactory.Instance)
            .AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>))
            .AddMassTransit(x => x.UsingRabbitMq((_, cfg) => cfg.Host(rabbit, host => host.PublisherConfirmation = true)))
            .BuildServiceProvider();
        var publisher = publisherProvider.GetRequiredService<IBusControl>();
        await publisher.StartAsync();
        try
        {
            await Publish(publisher, "worker-stopped", "video");
            await PollAsync(async () => TryGetInt32(await Queue(), "messages_ready") == 1);
            (await RowCount()).Should().Be(1);
            await DockerAsync("restart", container);
            await PollAsync(async () =>
            {
                try { return TryGetInt32(await Queue(), "messages_ready") == 1; }
                catch (HttpRequestException) { return false; }
            });

            await using var restartedConsumer = ConsumerProvider();
            var bus = restartedConsumer.GetRequiredService<IBusControl>();
            await bus.StartAsync();
            try
            {
                await WaitRows(2);
                await Publish(publisher, "worker-stopped", "video"); // replay after retained-volume broker restart
                await Publish(publisher, "barrier", "audio");
                await WaitRows(3);
                foreach (var type in new[] { "sticker", "file", "photo" })
                    await Publish(publisher, $"matrix-{type}", type, type == "photo" ? "Caption preserved" : "");
                await WaitRows(6);
                var rows = await db.Messages.IgnoreQueryFilters().Where(m => m.TenantId == tenant.Id).ToListAsync();
                rows.Select(m => m.ExternalMessageId).Should().OnlyHaveUniqueItems();
                rows.Should().OnlyContain(m => m.AttachmentUrl != null);
                rows.Single(m => m.ExternalMessageId == "matrix-photo").Content.Should().Be("Caption preserved");
                rows.Count(m => m.Content == "").Should().Be(5);
                (await db.Set<OutboxMessage>().CountAsync()).Should().Be(initialOutbox);
                await notifier.Received(6).NotifyMessageAsync(tenant.Id, Arg.Any<InboxMessageEvent>(), Arg.Any<CancellationToken>());
                debouncer.Received(1).Schedule(tenant.Id, Arg.Any<Guid>());
            }
            finally { await bus.StopAsync(); }
        }
        finally { await publisher.StopAsync(); }
    }

    private static int? TryGetInt32(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var prop) && prop.TryGetInt32(out var value) ? value : null;

    private static bool? TryGetBoolean(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var prop) && (prop.ValueKind == JsonValueKind.True || prop.ValueKind == JsonValueKind.False)
            ? prop.GetBoolean()
            : null;

    private static string? TryGetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static async Task PollAsync(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        while (!await condition()) await Task.Delay(200, timeout.Token);
    }

    private static async Task DockerAsync(string verb, string container)
    {
        var start = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(verb);
        start.ArgumentList.Add(container);
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync();
        process.ExitCode.Should().Be(0, await process.StandardError.ReadToEndAsync());
    }

    private sealed class BrokerFactAttribute : FactAttribute
    {
        public BrokerFactAttribute()
        {
            if (new[] { SqlVariable, RabbitVariable, ManagementVariable, ContainerVariable }
                .Any(name => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name))))
                Skip = "Set CLAWBOT_WEBHOOK_GATE_SQL/RABBIT/MANAGEMENT/CONTAINER for dedicated Docker integration verification.";
        }
    }

    private sealed class NullTenantAccessor : ITenantAccessor
    {
        public TenantContext? Current => null;
        public TenantContext Require() => throw new InvalidOperationException("No request tenant in broker fixture.");
    }
}
