using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Clawbot.Domain.Channels;
using Clawbot.Domain.Tenants;
using Clawbot.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Clawbot.Api.Tests.Integration;

/// <summary>
/// POST|GET /webhooks/pancake/{token}: một URL cho mọi tài khoản Pancake. Pancake không ký HMAC;
/// xác thực = token trên path + IP nguồn (test: TrustedProxyCount=1 nên IP client = phần tử cuối X-Forwarded-For).
/// Qua xác thực luôn 200; sai → 404.
/// </summary>
public sealed class WebhookEndpointsTests : IClassFixture<ApiTestFactory>
{
    private const string PancakeIp = "203.171.22.6";
    private const int OneMiB = 1_048_576;
    private readonly ApiTestFactory _factory;

    public WebhookEndpointsTests(ApiTestFactory factory) => _factory = factory;

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string token, string? body = null, string ip = PancakeIp)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(method, $"/webhooks/pancake/{token}");
        request.Headers.Add("X-Forwarded-For", ip);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task WrongToken_Returns404() =>
        (await SendAsync(HttpMethod.Post, "wrong-token-wrong-token-wrong-token-xx", "{}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

    [Fact]
    public async Task WrongIp_Returns404() =>
        (await SendAsync(HttpMethod.Post, ApiTestFactory.PancakeWebhookToken, "{}", ip: "1.2.3.4")).StatusCode.Should().Be(HttpStatusCode.NotFound);

    [Fact]
    public async Task VerifyGet_Returns200() =>
        (await SendAsync(HttpMethod.Get, ApiTestFactory.PancakeWebhookToken)).StatusCode.Should().Be(HttpStatusCode.OK);

    [Fact]
    public async Task MalformedBody_Returns200() =>
        (await SendAsync(HttpMethod.Post, ApiTestFactory.PancakeWebhookToken, "not json")).StatusCode.Should().Be(HttpStatusCode.OK);

    [Fact]
    // ApiTestFactory chạy passive: consumer không ingest, nên chỉ kiểm 200 (định tuyến/publish đã test ở PancakeWebhookHandlerTests).
    public async Task Messaging_KnownPage_Returns200()
    {
        var pageId = $"pzl_{Guid.NewGuid():N}";
        var msgId = $"m_{Guid.NewGuid():N}";
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenant = Tenant.Create($"wh-{Guid.NewGuid():N}"[..20], "WH", "free", DateTimeOffset.UtcNow);
            db.Tenants.Add(tenant);
            db.Inboxes.Add(Inbox.Create(tenant.Id, "Page", "zalo", pageId));
            await db.SaveChangesAsync();
        }
        var body = $$"""
        { "page_id": "{{pageId}}", "event_type": "messaging",
          "data": { "conversation": { "id": "{{pageId}}_c", "type": "INBOX", "from": { "id": "u", "name": "K" } },
                    "message": { "id": "{{msgId}}", "message": "hi", "type": "INBOX", "inserted_at": "2026-12-04T01:00:00",
                                 "from": { "id": "u", "name": "K" }, "attachments": [] }, "post": null } }
        """;

        var response = await SendAsync(HttpMethod.Post, ApiTestFactory.PancakeWebhookToken, body);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task OldTenantSlugRouteWithSignature_IsGone()
    {
        using var client = _factory.CreateClient();
        using var content = new StringContent("{}", Encoding.UTF8, "application/json");

        var response = await client.PostAsync("/webhooks/pancake/some-tenant", content);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ContentLengthAbove1MiB_Returns413()
    {
        using var client = _factory.CreateClient();
        var payload = new byte[OneMiB + 1];
        Array.Fill(payload, (byte)'a');
        using var content = new ByteArrayContent(payload);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/webhooks/pancake/{ApiTestFactory.PancakeWebhookToken}")
        {
            Content = content,
        };
        request.Headers.Add("X-Forwarded-For", PancakeIp);

        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public async Task ChunkedBodyAbove1MiB_WithoutContentLength_Returns413()
    {
        using var client = _factory.CreateClient();
        using var content = new UnboundedLengthStreamingContent(totalBytes: 2 * 1024 * 1024, chunkSize: 32 * 1024);
        content.Headers.ContentLength.Should().BeNull();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/webhooks/pancake/{ApiTestFactory.PancakeWebhookToken}")
        {
            Content = content,
        };
        request.Headers.Add("X-Forwarded-For", PancakeIp);

        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);

        // Also verify deterministically that the server stops reading right after 1 MiB + 1 byte.
        using var stream = new CountingReadStream(totalBytes: 4 * 1024 * 1024);
        var context = await _factory.Server.SendAsync(ctx =>
        {
            ctx.Request.Method = HttpMethods.Post;
            ctx.Request.Path = $"/webhooks/pancake/{ApiTestFactory.PancakeWebhookToken}";
            ctx.Request.Headers["X-Forwarded-For"] = PancakeIp;
            ctx.Request.ContentType = "application/json";
            ctx.Request.Body = stream;
        });

        context.Response.StatusCode.Should().Be(StatusCodes.Status413PayloadTooLarge);
        stream.BytesRead.Should().Be(OneMiB + 1);
    }

    [Fact]
    public async Task AbortedBodyRead_DoesNotHangOrReturn500()
    {
        var server = _factory.Server;
        using var abortedCts = new CancellationTokenSource();
        var context = await server.SendAsync(ctx =>
        {
            ctx.Request.Method = HttpMethods.Post;
            ctx.Request.Path = $"/webhooks/pancake/{ApiTestFactory.PancakeWebhookToken}";
            ctx.Request.Headers["X-Forwarded-For"] = PancakeIp;
            ctx.Request.ContentType = "application/json";
            ctx.RequestAborted = abortedCts.Token;
            ctx.Request.Body = new AbortingReadStream(abortedCts);
        });

        context.Response.StatusCode.Should().BeLessThan(500);
        context.Response.StatusCode.Should().NotBe(StatusCodes.Status200OK);
    }

    private sealed class UnboundedLengthStreamingContent(int totalBytes, int chunkSize) : HttpContent
    {
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            Headers.ContentType ??= new MediaTypeHeaderValue("application/json");
            var buffer = new byte[chunkSize];
            Array.Fill(buffer, (byte)'x');
            var bytesWritten = 0;

            while (bytesWritten < totalBytes)
            {
                var remaining = totalBytes - bytesWritten;
                var toWrite = Math.Min(chunkSize, remaining);
                try
                {
                    await stream.WriteAsync(buffer.AsMemory(0, toWrite)).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                    bytesWritten += toWrite;
                }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or InvalidOperationException or IOException)
                {
                    // Server closed request pipe early after returning 413.
                    break;
                }
            }
        }
    }

    private sealed class AbortingReadStream(CancellationTokenSource cts) : Stream
    {
        private bool _firstRead = true;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_firstRead)
            {
                _firstRead = false;
                var initial = "{\"page_id\":"u8;
                initial.CopyTo(buffer.Span);
                return initial.Length;
            }

            await cts.CancelAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            throw new OperationCanceledException(cancellationToken);
        }
    }

    private sealed class CountingReadStream(int totalBytes) : Stream
    {
        public int BytesRead { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remaining = totalBytes - BytesRead;
            if (remaining <= 0)
            {
                return ValueTask.FromResult(0);
            }

            var toCopy = Math.Min(buffer.Length, remaining);
            buffer.Span[..toCopy].Fill((byte)'x');
            BytesRead += toCopy;
            return ValueTask.FromResult(toCopy);
        }
    }
}
