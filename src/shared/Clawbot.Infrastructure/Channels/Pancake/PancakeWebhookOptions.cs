namespace Clawbot.Infrastructure.Channels.Pancake;

// Một URL webhook cho mọi tài khoản Pancake: /webhooks/pancake/{Token}. Pancake không ký HMAC,
// nên bảo vệ bằng token trên path + allowlist IP nguồn (developer.pancake.biz/webhook).
public sealed class PancakeWebhookOptions
{
    public const string SectionName = "Pancake:Webhook";
    public const int MinTokenLength = 32;

    public string Token { get; set; } = string.Empty;

    // Phân cách dấu phẩy. Chuỗi rỗng = tắt kiểm tra IP (dùng khi Pancake đổi IP).
    public string AllowedIps { get; set; } = "203.171.22.6";

    // Số proxy giữa Pancake và API (nginx + Gateway = 2). 0 = đọc thẳng RemoteIpAddress.
    public int TrustedProxyCount { get; set; } = 2;
}
