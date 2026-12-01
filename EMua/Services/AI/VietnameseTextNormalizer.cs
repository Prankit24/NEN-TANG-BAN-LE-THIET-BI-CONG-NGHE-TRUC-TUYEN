using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace EMua.Services.AI;

/// <summary>
/// Chuẩn hóa tiếng Việt có dấu / không dấu (bao gồm đ/Đ), khoảng trắng, ký tự phân cách,
/// từ viết tắt, từ đồng nghĩa và khoảng cách Levenshtein có giới hạn cho tìm kiếm tất định.
/// </summary>
public static class VietnameseTextNormalizer
{
    private static readonly Dictionary<string, string[]> CategorySynonyms = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DienThoai"] = new[] { "dien thoai", "smartphone", "di dong", "dtdd", "dt", "phone", "mobile" },
        ["Laptop"] = new[] { "laptop", "may tinh xach tay", "notebook", "ultrabook", "macbook" },
        ["Tablet"] = new[] { "may tinh bang", "tablet", "ipad", "tab" },
        ["AmThanh"] = new[] { "am thanh", "tai nghe", "headphone", "earphone", "earbuds", "airpods", "loa", "loa bluetooth" },
        ["Gaming"] = new[] { "gaming gear", "gaming", "phu kien game" },
        ["PhuKien"] = new[] { "phu kien", "cap sac", "cu sac", "sac du phong", "op lung", "cuong luc", "chuot", "ban phim", "tui chong soc", "gia do" },
        ["ManHinh"] = new[] { "man hinh", "man hinh roi", "monitor" }
    };

    public static string RemoveDiacritics(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var replaced = text.Replace('đ', 'd').Replace('Đ', 'D');
        var normalized = replaced.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);

        foreach (var ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(ch);
        }

        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    public static string NormalizeForSearch(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var noAccents = RemoveDiacritics(text).ToLowerInvariant();
        // Tách chữ và số dính nhau phổ biến: "iphone16" -> "iphone 16", "16gb" -> "16 gb", "rtx4060" -> "rtx 4060"
        noAccents = Regex.Replace(noAccents, @"(?<=[a-z])(?=\d)", " ");
        noAccents = Regex.Replace(noAccents, @"(?<=\d)(?=[a-z])", " ");
        // Thay ký tự phân cách bằng khoảng trắng
        noAccents = Regex.Replace(noAccents, @"[^\p{L}\p{N}]+", " ");
        return Regex.Replace(noAccents, @"\s+", " ").Trim();
    }

    public static List<string> Tokenize(string? text)
    {
        var norm = NormalizeForSearch(text);
        if (string.IsNullOrEmpty(norm)) return new List<string>();
        return norm.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    public static string? DetectCanonicalCategoryKey(string normalizedQuery)
    {
        if (string.IsNullOrWhiteSpace(normalizedQuery)) return null;

        // Ưu tiên cụm từ dài trước để tránh "may tinh" khớp nhầm "may tinh bang"
        var ordered = CategorySynonyms
            .SelectMany(kv => kv.Value.Select(syn => (Key: kv.Key, Syn: syn)))
            .OrderByDescending(x => x.Syn.Length);

        foreach (var (key, syn) in ordered)
        {
            if (TextMatch.HasWord(normalizedQuery, syn) || normalizedQuery.Contains(syn, StringComparison.Ordinal))
                return key;
        }
        return null;
    }

    public static int ComputeLevenshtein(string a, string b)
    {
        if (string.IsNullOrEmpty(a)) return b?.Length ?? 0;
        if (string.IsNullOrEmpty(b)) return a.Length;

        var n = a.Length;
        var m = b.Length;
        var prev = new int[m + 1];
        var curr = new int[m + 1];

        for (int j = 0; j <= m; j++) prev[j] = j;

        for (int i = 1; i <= n; i++)
        {
            curr[0] = i;
            for (int j = 1; j <= m; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, curr) = (curr, prev);
        }

        return prev[m];
    }

    public static bool IsFuzzyTokenMatch(string token, string candidateToken)
    {
        if (token.Length < 4 || candidateToken.Length < 4) return false;
        if (Math.Abs(token.Length - candidateToken.Length) > 2) return false;
        int maxDist = token.Length >= 7 ? 2 : 1;
        return ComputeLevenshtein(token, candidateToken) <= maxDist;
    }
}
