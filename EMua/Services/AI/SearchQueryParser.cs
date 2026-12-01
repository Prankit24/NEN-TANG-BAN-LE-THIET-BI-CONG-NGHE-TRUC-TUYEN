using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using EMua.Data;
using EMua.Models.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace EMua.Services.AI;

public class ParsedSearchQuery
{
    public string OriginalQuery { get; set; } = string.Empty;
    public string NormalizedQuery { get; set; } = string.Empty;

    public List<int> CategoryIds { get; set; } = new();
    public List<string> CategoryNames { get; set; } = new();
    public string? CanonicalCategoryKey { get; set; }
    public bool IsPureCategoryQuery { get; set; }

    public List<int> BrandIds { get; set; } = new();
    public List<string> BrandNames { get; set; } = new();

    public string? ProductModel { get; set; }
    public List<string> SearchTerms { get; set; } = new();
    public List<string> UnresolvedTerms { get; set; } = new();

    public decimal? MinPrice { get; set; }
    public decimal? MaxPrice { get; set; }
    public string? PriceRangeKey { get; set; }

    public int? RequiredRamGb { get; set; }
    public int? RequiredSsdGb { get; set; }
    public string? RequiredCpu { get; set; }
    public string? RequiredGpu { get; set; }

    public string SortPreference { get; set; } = "relevance";
}

/// <summary>
/// Bộ phân tích truy vấn tìm kiếm dùng chung cho Global Search, Autocomplete, Chatbot và Smart Advisor.
/// Hoạt động hoàn toàn tất định (không phụ thuộc Gemini/Groq), đọc danh mục & thương hiệu thật từ DB/Cache.
/// </summary>
public class SearchQueryParser
{
    private readonly EMuaDbContext _db;
    private readonly IMemoryCache _cache;

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "mua", "can", "muon", "tim", "tu", "van", "gia", "tam", "khoang", "duoi", "tren",
        "toi", "da", "thieu", "tu", "den", "trieu", "tr", "cu", "k", "nghin", "ngan",
        "hang", "con", "khong", "san", "pham", "loai", "nao", "mau", "cho", "hoac", "va",
        "chinh", "hang", "moi", "nhat", "tot", "re", "nhe", "mong"
    };

    private static readonly string[] CategoryWordsToStrip =
    {
        "dien thoai", "smartphone", "di dong", "dtdd", "laptop", "may tinh xach tay",
        "may tinh bang", "tablet", "tai nghe", "am thanh", "loa bluetooth", "phu kien",
        "gaming gear", "man hinh"
    };

    public SearchQueryParser(EMuaDbContext db, IMemoryCache cache)
    {
        _db = db;
        _cache = cache;
    }

    public async Task<ParsedSearchQuery> ParseAsync(string? rawQuery, CancellationToken ct = default)
    {
        var result = new ParsedSearchQuery
        {
            OriginalQuery = rawQuery?.Trim() ?? string.Empty
        };

        if (string.IsNullOrWhiteSpace(result.OriginalQuery))
            return result;

        var norm = VietnameseTextNormalizer.NormalizeForSearch(result.OriginalQuery);
        result.NormalizedQuery = norm;

        // 1. Tải danh mục & thương hiệu thực tế từ Cache/DB (không hardcode ID)
        var categories = await GetActiveCategoriesAsync(ct);
        var brands = await GetActiveBrandsAsync(ct);

        // 2. Nhận diện ngân sách (tôn trọng ngân sách gốc, không tự nâng +15%)
        var budget = RecommendationService.ExtractBudget(result.OriginalQuery);
        if (budget != null)
        {
            bool isApprox = budget.IsFlexibleRange;
            result.MinPrice = isApprox ? null : budget.MinPrice;
            result.MaxPrice = budget.OriginalMaxPrice ?? budget.MaxPrice;
            result.PriceRangeKey = MapPriceRangeKey(result.MinPrice, result.MaxPrice);
        }

        // 3. Nhận diện danh mục thực tế trong DB
        var catKey = VietnameseTextNormalizer.DetectCanonicalCategoryKey(norm);
        result.CanonicalCategoryKey = catKey;

        if (!string.IsNullOrEmpty(catKey))
        {
            var matchedCats = MatchCategoriesFromDb(categories, catKey);
            foreach (var c in matchedCats)
            {
                result.CategoryIds.Add(c.MaDanhMuc);
                if (!string.IsNullOrWhiteSpace(c.TenDanhMuc))
                    result.CategoryNames.Add(c.TenDanhMuc);
            }
        }
        else
        {
            // Kiểm tra khớp trực tiếp tên danh mục trong DB (có dấu hoặc không dấu)
            foreach (var c in categories)
            {
                var cNorm = VietnameseTextNormalizer.NormalizeForSearch(c.TenDanhMuc);
                if (!string.IsNullOrEmpty(cNorm) && (norm == cNorm || TextMatch.HasWord(norm, cNorm)))
                {
                    result.CategoryIds.Add(c.MaDanhMuc);
                    if (!string.IsNullOrWhiteSpace(c.TenDanhMuc))
                        result.CategoryNames.Add(c.TenDanhMuc);
                }
            }
        }

        // 4. Nhận diện thương hiệu thực tế trong DB (hỗ trợ nhiều thương hiệu: "samsung hoặc xiaomi")
        foreach (var b in brands)
        {
            var bNorm = VietnameseTextNormalizer.NormalizeForSearch(b.TenThuongHieu);
            if (string.IsNullOrEmpty(bNorm)) continue;

            if (TextMatch.HasWord(norm, bNorm))
            {
                result.BrandIds.Add(b.MaThuongHieu);
                if (!string.IsNullOrWhiteSpace(b.TenThuongHieu))
                    result.BrandNames.Add(b.TenThuongHieu);
            }
        }

        // Apple aliases (iPhone / MacBook / iPad / AirPods)
        if (TextMatch.HasAnyWord(norm, "iphone", "macbook", "ipad", "airpods"))
        {
            var apple = brands.FirstOrDefault(b => string.Equals(b.TenThuongHieu, "Apple", StringComparison.OrdinalIgnoreCase));
            if (apple != null && !result.BrandIds.Contains(apple.MaThuongHieu))
            {
                result.BrandIds.Add(apple.MaThuongHieu);
                if (!string.IsNullOrWhiteSpace(apple.TenThuongHieu))
                    result.BrandNames.Add(apple.TenThuongHieu);
            }
        }

        // 5. Nhận diện thông số kỹ thuật bắt buộc trong câu tìm kiếm
        var ramMatch = Regex.Match(norm, @"\b(?:ram\s*)?(8|12|16|32|64)\s*gb(?:\s*ram)?\b");
        if (ramMatch.Success && int.TryParse(ramMatch.Groups[1].Value, out var rGb) &&
            (norm.Contains("ram") || rGb <= 32))
        {
            result.RequiredRamGb = rGb;
        }

        var ssdMatch = Regex.Match(norm, @"\b(?:ssd|o cung)\s*(256|512|1|2)\s*(gb|tb)\b");
        if (ssdMatch.Success && int.TryParse(ssdMatch.Groups[1].Value, out var sVal))
        {
            result.RequiredSsdGb = ssdMatch.Groups[2].Value == "tb" ? sVal * 1024 : sVal;
        }

        var gpuMatch = Regex.Match(norm, @"\b((?:rtx|gtx)\s*\d{4}(?:\s*ti|\s*super)?)\b");
        if (gpuMatch.Success)
            result.RequiredGpu = Regex.Replace(gpuMatch.Groups[1].Value, @"\s+", " ").Trim().ToUpperInvariant();

        var cpuMatch = Regex.Match(norm, @"\b(core\s*(?:i[3579]|ultra\s*\d)|ryzen\s*[3579]|apple\s*m[1-4]|snapdragon\s*\d+)\b");
        if (cpuMatch.Success)
            result.RequiredCpu = cpuMatch.Groups[1].Value.Trim();

        // 6. Tách SearchTerms & ProductModel (loại bỏ từ khóa danh mục, giá, stop words)
        var cleanedForTerms = norm;
        foreach (var cw in CategoryWordsToStrip.OrderByDescending(x => x.Length))
        {
            cleanedForTerms = Regex.Replace(cleanedForTerms, $@"\b{Regex.Escape(cw)}\b", " ");
        }

        // Loại bỏ cụm giá khỏi search terms ("duoi 20 trieu", "tu 15 den 20 trieu")
        cleanedForTerms = Regex.Replace(cleanedForTerms, @"\b(?:tu\s+)?\d+\s*(?:tr|trieu|k)?\s*(?:den|toi)\s*\d+\s*(?:tr|trieu|k)?\b", " ");
        cleanedForTerms = Regex.Replace(cleanedForTerms, @"\b(?:duoi|tren|tam|khoang|toi da|toi thieu)\s*\d+\s*(?:tr|trieu|k|nghin|ngan)?\b", " ");
        cleanedForTerms = Regex.Replace(cleanedForTerms, @"\b\d+\s*(?:tr|trieu|cu)\b", " ");

        var rawTokens = cleanedForTerms.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => !StopWords.Contains(t))
            .ToList();

        // Nếu chỉ có tên danh mục (không còn token model/hãng/giá/spec) => PureCategoryQuery!
        result.IsPureCategoryQuery = result.CategoryIds.Count > 0 &&
                                     result.BrandIds.Count == 0 &&
                                     !result.MinPrice.HasValue &&
                                     !result.MaxPrice.HasValue &&
                                     !result.RequiredRamGb.HasValue &&
                                     !result.RequiredSsdGb.HasValue &&
                                     string.IsNullOrEmpty(result.RequiredGpu) &&
                                     string.IsNullOrEmpty(result.RequiredCpu) &&
                                     rawTokens.Count == 0;

        // Loại bỏ tên hãng khỏi SearchTerms nếu đã nhận diện thành BrandId (trừ khi là tên dòng máy như iphone/macbook/galaxy)
        var brandNormSet = result.BrandNames
            .Select(VietnameseTextNormalizer.NormalizeForSearch)
            .Where(x => x != "apple")
            .ToHashSet();

        result.SearchTerms = rawTokens
            .Where(t => !brandNormSet.Contains(t))
            .Distinct()
            .ToList();

        if (result.SearchTerms.Count > 0)
            result.ProductModel = string.Join(" ", result.SearchTerms);

        return result;
    }

    private async Task<List<DanhMucSanPham>> GetActiveCategoriesAsync(CancellationToken ct)
    {
        if (_cache.TryGetValue(AppCacheKeys.Categories, out List<DanhMucSanPham>? cached) && cached != null)
            return cached;

        var list = await _db.DanhMucSanPhams
            .AsNoTracking()
            .Where(x => x.TrangThaiDanhMuc == null || x.TrangThaiDanhMuc != "Ẩn")
            .OrderBy(x => x.TenDanhMuc)
            .ToListAsync(ct);

        _cache.Set(AppCacheKeys.Categories, list, TimeSpan.FromMinutes(20));
        return list;
    }

    private async Task<List<ThuongHieu>> GetActiveBrandsAsync(CancellationToken ct)
    {
        if (_cache.TryGetValue(AppCacheKeys.Brands, out List<ThuongHieu>? cached) && cached != null)
            return cached;

        var list = await _db.ThuongHieus
            .AsNoTracking()
            .Where(x => x.TrangThai)
            .OrderBy(x => x.TenThuongHieu)
            .ToListAsync(ct);

        _cache.Set(AppCacheKeys.Brands, list, TimeSpan.FromMinutes(20));
        return list;
    }

    private static List<DanhMucSanPham> MatchCategoriesFromDb(List<DanhMucSanPham> categories, string canonicalKey)
    {
        string[] aliases = canonicalKey switch
        {
            "DienThoai" => new[] { "điện thoại", "smartphone", "phone" },
            "Laptop" => new[] { "laptop" },
            "Tablet" => new[] { "máy tính bảng", "tablet", "ipad" },
            "AmThanh" => new[] { "âm thanh", "tai nghe", "loa", "audio" },
            "Gaming" => new[] { "gaming", "game" },
            "PhuKien" => new[] { "phụ kiện", "accessory" },
            "ManHinh" => new[] { "màn hình", "monitor" },
            _ => Array.Empty<string>()
        };

        return categories.Where(c => c.TenDanhMuc != null &&
            aliases.Any(a => c.TenDanhMuc.Contains(a, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    private static string? MapPriceRangeKey(decimal? min, decimal? max)
    {
        if (!min.HasValue && max == 5_000_000m) return "under-5m";
        if (min == 5_000_000m && max == 15_000_000m) return "5m-15m";
        if (min == 15_000_000m && max == 30_000_000m) return "15m-30m";
        if (min == 30_000_000m && !max.HasValue) return "over-30m";
        return null;
    }

    public static double ScoreProduct(SanPham p, ParsedSearchQuery q)
    {
        var nameNorm = VietnameseTextNormalizer.NormalizeForSearch(p.TenSanPham);
        var fullTextNorm = VietnameseTextNormalizer.NormalizeForSearch(
            $"{p.TenSanPham} {p.MaDanhMucNavigation?.TenDanhMuc} {p.MaThuongHieuNavigation?.TenThuongHieu} {p.ThongSoKyThuat} {p.MoTa}");

        // Strict spec checks
        if (q.RequiredRamGb.HasValue)
        {
            var ramRegex = new Regex($@"\b{q.RequiredRamGb.Value}\s*gb\b", RegexOptions.IgnoreCase);
            if (!ramRegex.IsMatch(fullTextNorm)) return 0;
        }
        if (q.RequiredSsdGb.HasValue)
        {
            var ssdRegex = q.RequiredSsdGb.Value >= 1000
                ? new Regex($@"\b({q.RequiredSsdGb.Value / 1000}\s*tb|{q.RequiredSsdGb.Value}\s*gb)\b", RegexOptions.IgnoreCase)
                : new Regex($@"\b{q.RequiredSsdGb.Value}\s*gb\b", RegexOptions.IgnoreCase);
            if (!ssdRegex.IsMatch(fullTextNorm)) return 0;
        }
        if (!string.IsNullOrEmpty(q.RequiredCpu))
        {
            var cpuNorm = VietnameseTextNormalizer.NormalizeForSearch(q.RequiredCpu);
            if (!fullTextNorm.Contains(cpuNorm, StringComparison.Ordinal)) return 0;
        }
        if (!string.IsNullOrEmpty(q.RequiredGpu))
        {
            var gpuNorm = VietnameseTextNormalizer.NormalizeForSearch(q.RequiredGpu);
            if (!Regex.IsMatch(fullTextNorm, $@"\b{Regex.Escape(gpuNorm)}\b")) return 0;
        }

        double score = 0;

        // Exact model matching (highest priority)
        if (!string.IsNullOrEmpty(q.ProductModel))
        {
            var modelNorm = VietnameseTextNormalizer.NormalizeForSearch(q.ProductModel);
            if (nameNorm == modelNorm)
                score += 200;
            else if (Regex.IsMatch(nameNorm, $@"\b{Regex.Escape(modelNorm)}\b"))
            {
                // Exact model boundary; penalize suffixes like Pro/Max/Plus/Ultra/e so base model ranks first
                score += 120;
                var afterModel = nameNorm.Substring(nameNorm.IndexOf(modelNorm, StringComparison.Ordinal) + modelNorm.Length).Trim();
                if (Regex.IsMatch(afterModel, @"^(pro|max|plus|ultra|mini|se|fe|e)\b"))
                    score -= 30;
            }
            else if (fullTextNorm.Contains(modelNorm, StringComparison.Ordinal))
            {
                score += 60;
            }
            else
            {
                return 0;
            }
        }

        if (q.SearchTerms.Count == 0 && string.IsNullOrEmpty(q.ProductModel))
        {
            return score > 0 ? score : 10;
        }

        if (q.SearchTerms.Count > 0)
        {
            var nameTokens = VietnameseTextNormalizer.Tokenize(p.TenSanPham);
            var fullTokens = VietnameseTextNormalizer.Tokenize(fullTextNorm);
            int matchedTerms = 0;

            foreach (var term in q.SearchTerms)
            {
                if (nameTokens.Contains(term))
                {
                    score += 30;
                    matchedTerms++;
                }
                else if (nameNorm.Contains(term, StringComparison.Ordinal))
                {
                    score += 20;
                    matchedTerms++;
                }
                else if (fullTokens.Contains(term) || fullTextNorm.Contains(term, StringComparison.Ordinal))
                {
                    score += 10;
                    matchedTerms++;
                }
                else if (term.Length >= 4 && nameTokens.Any(nt => VietnameseTextNormalizer.IsFuzzyTokenMatch(term, nt)))
                {
                    score += 8;
                    matchedTerms++;
                }
            }

            if (matchedTerms == 0 && string.IsNullOrEmpty(q.ProductModel))
                return 0;

            // Bonus if all search terms matched
            if (matchedTerms == q.SearchTerms.Count)
                score += 25;
        }

        // Stock bonus
        if (p.BienTheSanPhams.Any(v => v.SoLuong > 0))
            score += 5;

        return score;
    }
}
