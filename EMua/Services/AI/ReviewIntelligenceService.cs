using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EMua.Data;
using EMua.Models.AI;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace EMua.Services.AI;

/// <summary>
/// Phân tích đánh giá thực tế đang công khai (TrangThai == true).
/// - Cache theo ProductId (20 phút) để không gọi AI hay query nặng lặp lại mỗi lượt mở trang.
/// - Không tạo đánh giá giả; báo rõ nếu chưa đủ dữ liệu đáng tin cậy (< 2 đánh giá).
/// </summary>
public class ReviewIntelligenceService
{
    private readonly EMuaDbContext _db;
    private readonly IMemoryCache _cache;

    private static readonly (string Aspect, string[] Keywords)[] AspectDefs =
    {
        ("Pin & Sạc", new[] { "pin", "sạc", "mah", "wh", "trâu", "tuột pin", "hết pin" }),
        ("Hiệu năng & Độ mượt", new[] { "mượt", "nhanh", "hiệu năng", "chip", "lag", "giật", "cân tất", "full setting", "code", "game" }),
        ("Camera & Hình ảnh", new[] { "camera", "chụp", "ảnh", "quay", "zoom", "mp" }),
        ("Màn hình", new[] { "màn hình", "oled", "amoled", "120hz", "165hz", "sáng", "nét" }),
        ("Thiết kế & Trọng lượng", new[] { "đẹp", "mỏng", "nhẹ", "titan", "gọn", "cầm", "nặng" }),
        ("Tản nhiệt & Độ ồn", new[] { "tản nhiệt", "nóng", "mát", "ồn", "quạt", "yên lặng" }),
        ("Âm thanh & Chống ồn", new[] { "âm thanh", "bass", "anc", "chống ồn", "nghe", "loa" }),
        ("Giá trị & Đáng tiền", new[] { "giá", "đáng mua", "xứng đáng", "tiền", "hợp lý", "sinh viên" })
    };

    private static readonly string[] PositiveWords = { "tốt", "đẹp", "mượt", "nhanh", "trâu", "hài lòng", "xịn", "tuyệt", "ổn", "thích", "đáng mua", "yên lặng", "mát", "mạnh" };
    private static readonly string[] NegativeWords = { "tệ", "yếu", "lag", "giật", "nóng", "nhanh hết", "kém", "hơi cao", "đắt", "chưa tốt", "thất vọng", "lỗi" };

    public ReviewIntelligenceService(EMuaDbContext db, IMemoryCache cache)
    {
        _db = db;
        _cache = cache;
    }

    public async Task<ReviewIntelligenceSummary> GetProductInsightsAsync(int productId, CancellationToken ct = default)
    {
        var cacheKey = $"EMUA_REVIEW_INTEL_{productId}";
        if (_cache.TryGetValue(cacheKey, out ReviewIntelligenceSummary? cached) && cached != null)
            return cached;

        var reviews = await _db.DanhGiaSanPhams
            .AsNoTracking()
            .Where(r => r.MaSanPham == productId && r.TrangThai == true)
            .Select(r => new { r.SoLuongSao, r.BinhLuan })
            .Take(200)
            .ToListAsync(ct);

        var rated = reviews.Where(r => r.SoLuongSao.HasValue).ToList();
        var summary = new ReviewIntelligenceSummary
        {
            ProductId = productId,
            TotalVerifiedReviews = reviews.Count,
            AverageRating = rated.Count > 0 ? Math.Round(rated.Average(r => (double)r.SoLuongSao!.Value), 1) : 0,
            CachedAtUtc = DateTime.UtcNow
        };

        if (reviews.Count < 2)
        {
            summary.HasSufficientData = false;
            summary.StatusMessage = reviews.Count == 0
                ? "Chưa có đánh giá công khai nào cho sản phẩm này."
                : "Chưa đủ dữ liệu đánh giá đáng tin cậy (hiện mới có 1 đánh giá).";
        }
        else
        {
            summary.HasSufficientData = true;
            summary.StatusMessage = $"Tổng hợp tự động từ {reviews.Count} đánh giá thực tế tại EMUA (trung bình {summary.AverageRating:0.0}/5 sao).";

            foreach (var (aspect, keywords) in AspectDefs)
            {
                int pos = 0, neg = 0, mentions = 0;
                foreach (var rev in reviews)
                {
                    var text = (rev.BinhLuan ?? "").ToLowerInvariant();
                    if (string.IsNullOrWhiteSpace(text) || !keywords.Any(k => text.Contains(k)))
                        continue;

                    mentions++;
                    bool hasNeg = NegativeWords.Any(n => text.Contains(n));
                    bool hasPos = PositiveWords.Any(p => text.Contains(p));

                    if (hasNeg && (!hasPos || rev.SoLuongSao <= 3)) neg++;
                    else if (hasPos || rev.SoLuongSao >= 4) pos++;
                }

                if (mentions > 0)
                {
                    summary.Aspects.Add(new ReviewAspectStat
                    {
                        Aspect = aspect,
                        MentionCount = mentions,
                        PositiveCount = pos,
                        NegativeCount = neg
                    });
                }
            }

            summary.Aspects = summary.Aspects.OrderByDescending(a => a.MentionCount).ToList();

            foreach (var asp in summary.Aspects.Where(a => a.PositiveCount > 0).Take(3))
            {
                summary.TopStrengths.Add($"{asp.Aspect}: {asp.PositiveCount}/{asp.MentionCount} lượt nhắc tích cực.");
            }

            foreach (var asp in summary.Aspects.Where(a => a.NegativeCount > 0).Take(2))
            {
                summary.TopWeaknesses.Add($"{asp.Aspect}: có {asp.NegativeCount} ý kiến góp ý cần lưu ý.");
            }

            if (summary.TopStrengths.Count == 0 && summary.AverageRating >= 4.0)
            {
                summary.TopStrengths.Add($"Tỷ lệ hài lòng cao với điểm trung bình {summary.AverageRating:0.0}/5 sao.");
            }
        }

        _cache.Set(cacheKey, summary, TimeSpan.FromMinutes(20));
        return summary;
    }
}
