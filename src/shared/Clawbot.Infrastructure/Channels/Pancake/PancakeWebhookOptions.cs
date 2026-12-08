using System.Net;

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

    // Null khi cấu hình hợp lệ. Guard trả 404 cho mọi request khi có lỗi (fail closed), health hiển thị lỗi này.
    public string? GetConfigurationError()
    {
        if ((Token?.Length ?? 0) < MinTokenLength)
            return $"Pancake:Webhook:Token missing or shorter than {MinTokenLength} characters";
        if (TrustedProxyCount < 0)
            return "Pancake:Webhook:TrustedProxyCount must not be negative";
        if (!TryGetAllowedIps(out _))
            return "Pancake:Webhook:AllowedIps contains an invalid IP address";
        return null;
    }

    // allowed = null nghĩa là tắt kiểm tra IP (AllowedIps rỗng/whitespace). Chuỗi không rỗng mà không
    // có phần tử hợp lệ nào, hoặc có phần tử sai, trả false: không bao giờ âm thầm tắt kiểm tra.
    public bool TryGetAllowedIps(out HashSet<IPAddress>? allowed)
    {
        allowed = null;
        if (string.IsNullOrWhiteSpace(AllowedIps))
            return true;

        var configured = AllowedIps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (configured.Length == 0)
            return false;

        var set = new HashSet<IPAddress>(configured.Length);
        foreach (var entry in configured)
        {
            if (!IPAddress.TryParse(entry, out var parsed))
                return false;
            set.Add(NormalizeIp(parsed));
        }

        allowed = set;
        return true;
    }

    public static IPAddress NormalizeIp(IPAddress ip) => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
}
