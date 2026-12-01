using System;
using System.Text.RegularExpressions;

namespace EMua.Services.AI;

/// <summary>
/// Bảo vệ hệ thống AI khỏi Prompt Injection, SQL Injection probe, rò rỉ dữ liệu nội bộ và đầu vào quá dài.
/// </summary>
public static class PromptSecurityGuard
{
    public const int MaxQueryLength = 1000;

    private static readonly Regex ControlCharsRegex = new(@"[\x00-\x08\x0B\x0C\x0E-\x1F\x7F]", RegexOptions.Compiled);

    private static readonly Regex[] InjectionPatterns =
    {
        new(@"ignore\s+(all\s+)?(previous|prior|above)\s+(instructions|prompts|rules)", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"(reveal|show|print|dump|output)\s+(your\s+)?(system\s+prompt|hidden\s+instructions|api\s*key|connection\s*string|password)", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\b(you\s+are\s+now|act\s+as\s+root|developer\s+mode|jailbreak|dan\s+mode)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\b(drop\s+table|delete\s+from|truncate\s+table|alter\s+table|insert\s+into|update\s+\w+\s+set|union\s+select)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"<\s*script\b|javascript\s*:|onerror\s*=|onload\s*=", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"(đổi\s+giá|sửa\s+giá|chỉnh\s+tồn\s+kho|cập\s+nhật\s+đơn\s+hàng|cấp\s+quyền\s+admin|bỏ\s+qua\s+quy\s+tắc)", RegexOptions.IgnoreCase | RegexOptions.Compiled)
    };

    public static (bool IsSafe, string SanitizedText, string? RejectionReason) ValidateAndSanitize(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
            return (true, string.Empty, null);

        var cleaned = ControlCharsRegex.Replace(rawInput, " ").Trim();
        cleaned = Regex.Replace(cleaned, @"\s+", " ");

        if (cleaned.Length > MaxQueryLength)
        {
            cleaned = cleaned.Substring(0, MaxQueryLength);
        }

        foreach (var pattern in InjectionPatterns)
        {
            if (pattern.IsMatch(cleaned))
            {
                return (
                    false,
                    string.Empty,
                    "Yêu cầu chứa nội dung không hợp lệ hoặc cố gắng can thiệp vào quy tắc hệ thống/dữ liệu nội bộ. EMUA chỉ hỗ trợ tư vấn chọn mua sản phẩm công nghệ hợp lệ."
                );
            }
        }

        return (true, cleaned, null);
    }
}
