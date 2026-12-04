using System.Text;
using Clawbot.Infrastructure.Channels.Pancake;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Clawbot.Api.Endpoints;

public static partial class WebhookEndpoints
{
    private const int MaxBodyBytes = 1_048_576;
    private const int ClientClosedRequestStatusCode = 499;
    private static readonly TimeSpan BodyReadTimeout = TimeSpan.FromSeconds(10);

    [LoggerMessage(EventId = 3001, Level = LogLevel.Warning,
        Message = "Pancake webhook rejected (token or source IP) from {Ip}")]
    private static partial void LogRejected(ILogger logger, string ip);

    [LoggerMessage(EventId = 3002, Level = LogLevel.Error,
        Message = "Pancake webhook processing failed")]
    private static partial void LogProcessingFailed(ILogger logger, Exception ex);

    public static IEndpointRouteBuilder MapWebhooks(this IEndpointRouteBuilder app)
    {
        // Một URL cho mọi tài khoản Pancake. Pancake chỉ chấp nhận 200 và tự tắt webhook khi lỗi nhiều,
        // nên qua xác thực là luôn 200; nhận cả GET cho nút "Verify and Save".
        app.MapMethods("/webhooks/pancake/{token}", [HttpMethods.Get, HttpMethods.Post], async (
            string token,
            HttpRequest req,
            IOptionsSnapshot<PancakeWebhookOptions> options,
            IPancakeWebhookHandler handler,
            ILoggerFactory loggerFactory) =>
        {
            var logger = loggerFactory.CreateLogger("WebhookEndpoints");
            if (!PancakeWebhookGuard.IsAuthorized(token, req.HttpContext, options.Value))
            {
                var ip = PancakeWebhookGuard.ResolveClientIp(req.HttpContext, options.Value.TrustedProxyCount)?.ToString() ?? "unknown";
                LogRejected(logger, ip);
                return Results.NotFound();
            }

            if (HttpMethods.IsPost(req.Method))
            {
                if (req.ContentLength is > MaxBodyBytes)
                {
                    return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                }

                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(req.HttpContext.RequestAborted);
                readCts.CancelAfter(BodyReadTimeout);

                string? body;
                try
                {
                    body = await ReadBodyAsync(req.Body, MaxBodyBytes, readCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return Results.StatusCode(
                        req.HttpContext.RequestAborted.IsCancellationRequested
                            ? ClientClosedRequestStatusCode
                            : StatusCodes.Status408RequestTimeout);
                }
                catch (BadHttpRequestException ex)
                {
                    return Results.StatusCode(
                        ex.StatusCode is >= 400 and < 500
                            ? ex.StatusCode
                            : StatusCodes.Status400BadRequest);
                }
                catch (IOException)
                {
                    return Results.StatusCode(
                        req.HttpContext.RequestAborted.IsCancellationRequested
                            ? ClientClosedRequestStatusCode
                            : StatusCodes.Status400BadRequest);
                }

                if (body is null)
                {
                    return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                }

                try
                {
                    // Không dùng RequestAborted: Pancake timeout giữa chừng không được bỏ dở các tenant còn lại.
                    await handler.HandleAsync(body, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogProcessingFailed(logger, ex);
                }
            }

            return Results.Ok();
        })
        .AllowAnonymous()
        // Mọi webhook đi qua Gateway nên RemoteIpAddress dùng chung → rate limit theo IP sẽ chặn nhầm. Bảo vệ bằng token + IP.
        .DisableRateLimiting();

        return app;
    }

    private static async Task<string?> ReadBodyAsync(Stream body, int maxBytes, CancellationToken ct)
    {
        await using var buffer = new MemoryStream(Math.Min(maxBytes, 64 * 1024));
        var chunk = new byte[64 * 1024];
        var total = 0;

        while (true)
        {
            var maxToRead = Math.Min(chunk.Length, (maxBytes + 1) - total);
            var read = await body.ReadAsync(chunk.AsMemory(0, maxToRead), ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                return null;
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), ct).ConfigureAwait(false);
        }

        buffer.Position = 0;
        using var reader = new StreamReader(buffer, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(CancellationToken.None).ConfigureAwait(false);
    }
}
