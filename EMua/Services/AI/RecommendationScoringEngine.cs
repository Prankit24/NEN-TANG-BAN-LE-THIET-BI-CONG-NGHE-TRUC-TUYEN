using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EMua.Data;
using EMua.Helpers;
using EMua.Models.AI;
using Microsoft.EntityFrameworkCore;

namespace EMua.Services.AI;

/// <summary>
/// Thuật toán chấm điểm & xếp hạng sản phẩm đa tiêu chí (Deterministic Recommendation Scoring Engine).
/// - Hoạt động hoàn toàn độc lập với AI API (Gemini/Groq).
/// - Lọc trước trực tiếp trên PostgreSQL/Supabase (không tải toàn bộ kho vào RAM).
/// - Không tạo điểm ngẫu nhiên, không tự tạo thông số, không coi thông số thiếu là đã xác thực.
/// </summary>
public class RecommendationScoringEngine
{
    private readonly EMuaDbContext _db;

    public RecommendationScoringEngine(EMuaDbContext db)
    {
        _db = db;
    }

    private sealed class CandidateProductRow
    {
        public int MaSanPham { get; set; }
        public string TenSanPham { get; set; } = string.Empty;
        public string CategoryName { get; set; } = string.Empty;
        public string BrandName { get; set; } = string.Empty;
        public string? MoTa { get; set; }
        public string? ThongSoKyThuat { get; set; }
        public string? BaoHanh { get; set; }
        public decimal? GiaGoc { get; set; }
        public string? ImageUrl { get; set; }
        public int ReviewCount { get; set; }
        public int RatedCount { get; set; }
        public int RatingSum { get; set; }
        public List<CandidateVariantRow> Variants { get; set; } = new();
    }

    private sealed class CandidateVariantRow
    {
        public int MaBienThe { get; set; }
        public string? MauSac { get; set; }
        public string? PhienBan { get; set; }
        public decimal Gia { get; set; }
        public int SoLuong { get; set; }
        public string? HinhAnh { get; set; }
    }

    public async Task<SmartAdvisorResponse> EvaluateAsync(
        ShoppingProfile profile,
        bool allowNearBudgetFallback = true,
        CancellationToken cancellationToken = default)
    {
        var culture = CultureInfo.GetCultureInfo("vi-VN");
        var response = new SmartAdvisorResponse
        {
            Profile = profile,
            RecommendedConfig = ResponseGenerator.BuildRecommendedConfig(profile)
        };

        // 1. Truy vấn lọc trước tại SQL (chỉ lấy sản phẩm hiển thị & có biến thể còn hàng hợp lệ)
        var baseQuery = _db.SanPhams
            .AsNoTracking()
            .Where(p => p.TrangThaiSanPham == null || p.TrangThaiSanPham != "Ẩn")
            .Where(p => p.BienTheSanPhams.Any(v =>
                v.SoLuong > 0 &&
                v.Gia > 0 &&
                v.TrangThai != "Ẩn" &&
                v.TrangThai != "Ngừng bán" &&
                v.TrangThai != "Hết hàng"));

        baseQuery = ApplyCategorySqlFilter(baseQuery, profile.ProductCategory);

        // Lấy mức giá thấp nhất còn hàng trong danh mục để thông báo chính xác nếu kho không có máy khớp ngân sách
        response.LowestCategoryPrice = await baseQuery
            .Select(p => p.BienTheSanPhams
                .Where(v => v.SoLuong > 0 && v.Gia > 0 && v.TrangThai != "Ẩn" && v.TrangThai != "Ngừng bán" && v.TrangThai != "Hết hàng")
                .Min(v => (decimal?)v.Gia))
            .Where(min => min.HasValue)
            .OrderBy(min => min)
            .FirstOrDefaultAsync(cancellationToken);

        // Lọc ngân sách bắt buộc trực tiếp bằng SQL nếu có MinBudget / MaxBudget
        var strictQuery = baseQuery;
        if (profile.MaxBudget.HasValue)
        {
            var maxB = profile.MaxBudget.Value;
            strictQuery = strictQuery.Where(p => p.BienTheSanPhams.Any(v =>
                v.SoLuong > 0 && v.Gia > 0 && v.TrangThai != "Ẩn" && v.TrangThai != "Ngừng bán" && v.TrangThai != "Hết hàng" &&
                v.Gia <= maxB));
        }
        if (profile.MinBudget.HasValue)
        {
            var minB = profile.MinBudget.Value;
            strictQuery = strictQuery.Where(p => p.BienTheSanPhams.Any(v =>
                v.SoLuong > 0 && v.Gia > 0 && v.TrangThai != "Ẩn" && v.TrangThai != "Ngừng bán" && v.TrangThai != "Hết hàng" &&
                v.Gia >= minB));
        }

        var candidates = await ProjectCandidatesAsync(strictQuery, 50, cancellationToken);
        response.CandidateEvaluatedCount = candidates.Count;

        // Lọc ràng buộc tối thiểu bắt buộc (chỉ lọc cứng khi user yêu cầu tường minh)
        var hardMinRam = ExtractExplicitMinRamRequirement(profile);
        var hardNeedsGpu = HasExplicitDedicatedGpuRequirement(profile);

        var scored = new List<ScoredProductResult>();
        var softExcluded = new List<ScoredProductResult>();

        foreach (var cand in candidates)
        {
            var item = ScoreCandidate(cand, profile, enforceBudget: true);
            if (item == null) continue;

            bool violatesHardSpec = false;
            if (hardMinRam.HasValue && item.Specs.RamGb.HasValue && item.Specs.RamGb.Value < hardMinRam.Value)
            {
                violatesHardSpec = true;
                item.Warnings.Add($"Không đạt yêu cầu bắt buộc RAM >= {hardMinRam.Value}GB (hiện có {item.Specs.RamGb.Value}GB).");
            }
            if (hardNeedsGpu && item.Specs.HasDedicatedGpu == false)
            {
                violatesHardSpec = true;
                item.Warnings.Add("Không đạt yêu cầu bắt buộc có GPU rời chuyên dụng.");
            }

            item.MeetsAllHardConstraints = !violatesHardSpec;
            if (violatesHardSpec)
                softExcluded.Add(item);
            else
                scored.Add(item);
        }

        // Xếp hạng tất định: Tổng điểm giảm dần, bằng điểm ưu tiên đánh giá cao hơn, rồi giá hợp lý hơn, rồi ID
        var ranked = scored
            .OrderByDescending(s => s.Score.TotalScore)
            .ThenByDescending(s => s.AverageRating)
            .ThenBy(s => s.RecommendedVariant.Price)
            .ThenBy(s => s.ProductId)
            .Take(3)
            .ToList();

        for (int i = 0; i < ranked.Count; i++)
            ranked[i].Rank = i + 1;

        response.TopProducts = ranked;

        // Nếu kết quả chính thức = 0 và có ngân sách/ràng buộc cứng, tùy chọn tìm phương án tham khảo gần nhất (KHÔNG trộn vào TopProducts)
        if (ranked.Count == 0 && allowNearBudgetFallback)
        {
            if (softExcluded.Count > 0)
            {
                response.NearBudgetAlternatives = softExcluded
                    .OrderByDescending(s => s.Score.TotalScore)
                    .Take(3)
                    .ToList();
            }
            else if (profile.MaxBudget.HasValue || profile.MinBudget.HasValue)
            {
                var nearCandidates = await ProjectCandidatesAsync(baseQuery, 20, cancellationToken);
                var nearScored = new List<ScoredProductResult>();
                foreach (var nc in nearCandidates)
                {
                    var s = ScoreCandidate(nc, profile, enforceBudget: false);
                    if (s == null) continue;
                    s.MeetsAllHardConstraints = false;
                    if (profile.MaxBudget.HasValue && s.RecommendedVariant.Price > profile.MaxBudget.Value)
                    {
                        var diff = s.RecommendedVariant.Price - profile.MaxBudget.Value;
                        s.Warnings.Insert(0, $"Vượt ngân sách {diff.ToString("N0", culture)}đ so với mức tối đa {profile.MaxBudget.Value.ToString("N0", culture)}đ.");
                    }
                    nearScored.Add(s);
                }

                response.NearBudgetAlternatives = nearScored
                    .OrderBy(s => profile.MaxBudget.HasValue ? Math.Abs(s.RecommendedVariant.Price - profile.MaxBudget.Value) : 0m)
                    .ThenByDescending(s => s.Score.TotalScore)
                    .Take(3)
                    .ToList();
            }
        }

        response.ExecutiveSummary = ResponseGenerator.BuildDeterministicExecutiveSummary(response);
        return response;
    }

    /// <summary>
    /// Chấm điểm tối đa 3 sản phẩm cụ thể theo hồ sơ nhu cầu (dùng cho Smart Comparison).
    /// </summary>
    public async Task<List<ScoredProductResult>> ScoreSpecificProductsAsync(
        IEnumerable<int> productIds,
        ShoppingProfile profile,
        CancellationToken cancellationToken = default)
    {
        var ids = productIds.Where(id => id > 0).Distinct().Take(3).ToList();
        if (ids.Count == 0) return new List<ScoredProductResult>();

        var query = _db.SanPhams
            .AsNoTracking()
            .Where(p => ids.Contains(p.MaSanPham))
            .Where(p => p.TrangThaiSanPham == null || p.TrangThaiSanPham != "Ẩn");

        var rows = await ProjectCandidatesAsync(query, 3, cancellationToken, includeOutOfStockVariants: true);
        var list = new List<ScoredProductResult>();

        foreach (var row in rows)
        {
            var scored = ScoreCandidate(row, profile, enforceBudget: false, allowOutOfStockFallback: true);
            if (scored != null) list.Add(scored);
        }

        return list.OrderBy(x => ids.IndexOf(x.ProductId)).ToList();
    }

    private static IQueryable<Models.Database.SanPham> ApplyCategorySqlFilter(
        IQueryable<Models.Database.SanPham> query,
        string? categoryKey)
    {
        if (string.IsNullOrWhiteSpace(categoryKey) || categoryKey.Equals("All", StringComparison.OrdinalIgnoreCase))
            return query;

        return categoryKey switch
        {
            "Laptop" => query.Where(p =>
                p.MaDanhMucNavigation != null && p.MaDanhMucNavigation.TenDanhMuc != null &&
                p.MaDanhMucNavigation.TenDanhMuc.ToLower().Contains("laptop")),

            "DienThoai" => query.Where(p =>
                p.MaDanhMucNavigation != null && p.MaDanhMucNavigation.TenDanhMuc != null &&
                (p.MaDanhMucNavigation.TenDanhMuc.ToLower().Contains("điện thoại") ||
                 p.MaDanhMucNavigation.TenDanhMuc.ToLower().Contains("smartphone"))),

            "Tablet" => query.Where(p =>
                p.MaDanhMucNavigation != null && p.MaDanhMucNavigation.TenDanhMuc != null &&
                (p.MaDanhMucNavigation.TenDanhMuc.ToLower().Contains("tablet") ||
                 p.MaDanhMucNavigation.TenDanhMuc.ToLower().Contains("máy tính bảng"))),

            "AmThanh" => query.Where(p =>
                p.MaDanhMucNavigation != null && p.MaDanhMucNavigation.TenDanhMuc != null &&
                (p.MaDanhMucNavigation.TenDanhMuc.ToLower().Contains("tai nghe") ||
                 p.MaDanhMucNavigation.TenDanhMuc.ToLower().Contains("loa") ||
                 p.MaDanhMucNavigation.TenDanhMuc.ToLower().Contains("âm thanh"))),

            "PhuKien" => query.Where(p =>
                p.MaDanhMucNavigation != null && p.MaDanhMucNavigation.TenDanhMuc != null &&
                p.MaDanhMucNavigation.TenDanhMuc.ToLower().Contains("phụ kiện")),

            "Gaming" => query.Where(p =>
                (p.MaDanhMucNavigation != null && p.MaDanhMucNavigation.TenDanhMuc != null &&
                 (p.MaDanhMucNavigation.TenDanhMuc.ToLower().Contains("gaming") ||
                  p.MaDanhMucNavigation.TenDanhMuc.ToLower().Contains("laptop") ||
                  p.MaDanhMucNavigation.TenDanhMuc.ToLower().Contains("phụ kiện")))),

            "ManHinh" => query.Where(p =>
                (p.MaDanhMucNavigation != null && p.MaDanhMucNavigation.TenDanhMuc != null &&
                 p.MaDanhMucNavigation.TenDanhMuc.ToLower().Contains("màn hình")) ||
                (p.TenSanPham != null && p.TenSanPham.ToLower().Contains("màn hình"))),

            _ => query
        };
    }

    private static async Task<List<CandidateProductRow>> ProjectCandidatesAsync(
        IQueryable<Models.Database.SanPham> query,
        int takeLimit,
        CancellationToken ct,
        bool includeOutOfStockVariants = false)
    {
        return await query
            .Select(p => new CandidateProductRow
            {
                MaSanPham = p.MaSanPham,
                TenSanPham = p.TenSanPham ?? "Sản phẩm EMUA",
                CategoryName = p.MaDanhMucNavigation != null && p.MaDanhMucNavigation.TenDanhMuc != null
                    ? p.MaDanhMucNavigation.TenDanhMuc
                    : "Công nghệ",
                BrandName = p.MaThuongHieuNavigation != null && p.MaThuongHieuNavigation.TenThuongHieu != null
                    ? p.MaThuongHieuNavigation.TenThuongHieu
                    : "EMUA",
                MoTa = p.MoTa,
                ThongSoKyThuat = p.ThongSoKyThuat,
                BaoHanh = p.BaoHanh,
                GiaGoc = p.GiaGoc,
                ImageUrl = p.SanPhamHinhAnhs
                    .OrderByDescending(i => i.LaAnhChinh)
                    .ThenBy(i => i.ThuTu)
                    .Select(i => i.DuongDanAnh)
                    .FirstOrDefault(),
                ReviewCount = p.DanhGiaSanPhams.Count(r => r.TrangThai == true),
                RatedCount = p.DanhGiaSanPhams.Count(r => r.TrangThai == true && r.SoLuongSao.HasValue),
                RatingSum = p.DanhGiaSanPhams
                    .Where(r => r.TrangThai == true && r.SoLuongSao.HasValue)
                    .Sum(r => (int?)r.SoLuongSao) ?? 0,
                Variants = p.BienTheSanPhams
                    .Where(v => includeOutOfStockVariants || (v.SoLuong > 0 && v.Gia > 0 && v.TrangThai != "Ẩn" && v.TrangThai != "Ngừng bán" && v.TrangThai != "Hết hàng"))
                    .OrderBy(v => v.Gia)
                    .Select(v => new CandidateVariantRow
                    {
                        MaBienThe = v.MaBienThe,
                        MauSac = v.MauSac,
                        PhienBan = v.PhienBan,
                        Gia = v.Gia,
                        SoLuong = v.SoLuong,
                        HinhAnh = v.HinhAnh
                    })
                    .ToList()
            })
            .Take(takeLimit)
            .ToListAsync(ct);
    }

    private ScoredProductResult? ScoreCandidate(
        CandidateProductRow cand,
        ShoppingProfile profile,
        bool enforceBudget,
        bool allowOutOfStockFallback = false)
    {
        var eligibleVariants = cand.Variants
            .Where(v => allowOutOfStockFallback || (v.SoLuong > 0 && v.Gia > 0))
            .ToList();

        if (enforceBudget)
        {
            if (profile.MaxBudget.HasValue)
                eligibleVariants = eligibleVariants.Where(v => v.Gia <= profile.MaxBudget.Value).ToList();
            if (profile.MinBudget.HasValue)
                eligibleVariants = eligibleVariants.Where(v => v.Gia >= profile.MinBudget.Value).ToList();
        }

        if (eligibleVariants.Count == 0)
            return null;

        // Chọn biến thể phù hợp nhất với nhu cầu (không mặc định đắt nhất hay rẻ nhất)
        var chosenVariant = PickBestVariant(cand, eligibleVariants, profile);
        var variantLabel = BuildVariantLabel(chosenVariant);
        var allLabels = cand.Variants.Select(BuildVariantLabel).ToList();

        var parsedSpecs = ProductSpecParser.Parse(
            cand.TenSanPham,
            cand.CategoryName,
            cand.ThongSoKyThuat,
            cand.MoTa,
            variantLabel,
            allLabels);

        var weights = GetWeightsForPurpose(profile);
        var criteria = new List<ScoreCriterionDetail>();

        // 1. Performance Score
        var (perfScore, perfMissing, perfExplain) = ScorePerformance(parsedSpecs, profile, cand.CategoryName);
        criteria.Add(new ScoreCriterionDetail
        {
            Key = "performance",
            Label = "Hiệu năng phần cứng",
            RawScore = Math.Round(perfScore, 1),
            Weight = weights.Performance,
            WeightedScore = Math.Round(perfScore * weights.Performance, 2),
            HasMissingData = perfMissing,
            Explanation = perfExplain
        });

        // 2. Price-to-Value Score
        var (priceScore, priceExplain) = ScorePriceValue(chosenVariant.Gia, perfScore, profile);
        criteria.Add(new ScoreCriterionDetail
        {
            Key = "price_value",
            Label = "Giá thành & Hiệu quả/Giá",
            RawScore = Math.Round(priceScore, 1),
            Weight = weights.PriceValue,
            WeightedScore = Math.Round(priceScore * weights.PriceValue, 2),
            HasMissingData = false,
            Explanation = priceExplain
        });

        // 3. Need Fit Score
        var (needScore, needMissing, needExplain) = ScoreNeedFit(cand, parsedSpecs, profile);
        criteria.Add(new ScoreCriterionDetail
        {
            Key = "need_fit",
            Label = "Mức độ đáp ứng nhu cầu",
            RawScore = Math.Round(needScore, 1),
            Weight = weights.NeedFit,
            WeightedScore = Math.Round(needScore * weights.NeedFit, 2),
            HasMissingData = needMissing,
            Explanation = needExplain
        });

        // 4. Upgradeability Score
        var (upgScore, upgMissing, upgExplain) = ScoreUpgradeability(parsedSpecs, profile, cand.CategoryName);
        criteria.Add(new ScoreCriterionDetail
        {
            Key = "upgradeability",
            Label = "Khả năng nâng cấp & Tuổi thọ",
            RawScore = Math.Round(upgScore, 1),
            Weight = weights.Upgradeability,
            WeightedScore = Math.Round(upgScore * weights.Upgradeability, 2),
            HasMissingData = upgMissing,
            Explanation = upgExplain
        });

        // 5. Mobility (Pin & Trọng lượng)
        var (mobScore, mobMissing, mobExplain) = ScoreMobility(parsedSpecs, profile, cand.CategoryName);
        criteria.Add(new ScoreCriterionDetail
        {
            Key = "mobility",
            Label = "Tính di động (Pin & Trọng lượng)",
            RawScore = Math.Round(mobScore, 1),
            Weight = weights.Mobility,
            WeightedScore = Math.Round(mobScore * weights.Mobility, 2),
            HasMissingData = mobMissing,
            Explanation = mobExplain
        });

        // 6. Customer Review Score (Bayesian smoothed)
        double avgRating = cand.RatedCount > 0 ? Math.Round((double)cand.RatingSum / cand.RatedCount, 2) : 0;
        var (revScore, revMissing, revExplain) = ScoreReviews(avgRating, cand.RatedCount);
        criteria.Add(new ScoreCriterionDetail
        {
            Key = "reviews",
            Label = "Đánh giá khách hàng thật",
            RawScore = Math.Round(revScore, 1),
            Weight = weights.Review,
            WeightedScore = Math.Round(revScore * weights.Review, 2),
            HasMissingData = revMissing,
            Explanation = revExplain
        });

        // 7. Personal Preferences (Brand, Display, Refresh Rate)
        var (prefScore, prefExplain) = ScorePreferences(cand, parsedSpecs, profile);
        criteria.Add(new ScoreCriterionDetail
        {
            Key = "preferences",
            Label = "Ưu tiên thương hiệu & Màn hình",
            RawScore = Math.Round(prefScore, 1),
            Weight = weights.Preference,
            WeightedScore = Math.Round(prefScore * weights.Preference, 2),
            HasMissingData = false,
            Explanation = prefExplain
        });

        var totalScore = Math.Round(criteria.Sum(c => c.WeightedScore), 1);
        var formulaText = string.Join(" + ", criteria.Select(c => $"{c.Weight:P0}×{c.Label}"));

        var resolvedMainImg = ImageUrlHelper.FixImageUrl(cand.ImageUrl, checkPhysicalFile: true);
        var variantImg = ImageUrlHelper.FixImageUrl(chosenVariant.HinhAnh, checkPhysicalFile: true);
        if (string.IsNullOrWhiteSpace(variantImg) || variantImg.Contains("no-image"))
            variantImg = resolvedMainImg;

        var result = new ScoredProductResult
        {
            ProductId = cand.MaSanPham,
            ProductName = cand.TenSanPham,
            CategoryName = cand.CategoryName,
            BrandName = cand.BrandName,
            Warranty = cand.BaoHanh,
            ImageUrl = resolvedMainImg,
            DetailUrl = $"/Product/Details/{cand.MaSanPham}",
            TotalStock = cand.Variants.Where(v => v.SoLuong > 0).Sum(v => v.SoLuong),
            MinPrice = eligibleVariants.Min(v => v.Gia),
            RecommendedVariant = new RecommendedVariantDto
            {
                VariantId = chosenVariant.MaBienThe,
                Label = variantLabel,
                Price = chosenVariant.Gia,
                Stock = chosenVariant.SoLuong,
                ImageUrl = variantImg
            },
            AvailableVariants = eligibleVariants.Select(v => new RecommendedVariantDto
            {
                VariantId = v.MaBienThe,
                Label = BuildVariantLabel(v),
                Price = v.Gia,
                Stock = v.SoLuong,
                ImageUrl = ImageUrlHelper.FixImageUrl(v.HinhAnh, checkPhysicalFile: true)
            }).ToList(),
            AverageRating = avgRating,
            ReviewCount = cand.ReviewCount,
            Specs = parsedSpecs,
            Score = new ScoreBreakdown
            {
                TotalScore = totalScore,
                FormulaSummary = formulaText,
                Criteria = criteria
            }
        };

        BuildInsightsAndWarnings(result, profile);
        return result;
    }

    private static CandidateVariantRow PickBestVariant(
        CandidateProductRow cand,
        List<CandidateVariantRow> eligibleVariants,
        ShoppingProfile profile)
    {
        if (eligibleVariants.Count == 1) return eligibleVariants[0];

        bool needsHighSpecs = profile.PerformanceRequirement is "High" or "Extreme" ||
                              profile.PrimaryPurpose is "Gaming" or "GraphicDesign" or "AI_Data" or "Programming" or "ITStudent" ||
                              profile.ExpectedLifespanYears >= 4;

        if (!needsHighSpecs)
            return eligibleVariants.OrderBy(v => v.Gia).First();

        // Chọn biến thể có RAM/GPU tốt nhất trong ngân sách mà không lãng phí quá mức nếu RAM giống nhau
        return eligibleVariants
            .OrderByDescending(v =>
            {
                var lbl = BuildVariantLabel(v);
                var parsed = ProductSpecParser.Parse(cand.TenSanPham, cand.CategoryName, cand.ThongSoKyThuat, cand.MoTa, lbl);
                double s = 0;
                if (parsed.RamGb >= 16) s += 30;
                if (parsed.RamGb >= 32) s += 10;
                if (parsed.HasDedicatedGpu == true) s += (parsed.GpuScore ?? 60) * 0.4;
                if (parsed.SsdGb >= 512) s += 10;
                return s;
            })
            .ThenBy(v => v.Gia)
            .First();
    }

    private static (double Performance, double PriceValue, double NeedFit, double Upgradeability, double Mobility, double Review, double Preference)
        GetWeightsForPurpose(ShoppingProfile profile)
    {
        return profile.PrimaryPurpose switch
        {
            "Gaming" => (0.35, 0.15, 0.25, 0.10, 0.03, 0.07, 0.05),
            "GraphicDesign" or "AI_Data" => (0.33, 0.12, 0.27, 0.10, 0.05, 0.08, 0.05),
            "Programming" or "ITStudent" => (0.26, 0.18, 0.24, 0.12, 0.10, 0.06, 0.04),
            "Office" => (0.13, 0.24, 0.22, 0.03, 0.26, 0.08, 0.04),
            _ => (0.22, 0.22, 0.23, 0.05, 0.12, 0.11, 0.05)
        };
    }

    private static (double Score, bool Missing, string Explain) ScorePerformance(
        ParsedProductSpecs specs, ShoppingProfile profile, string categoryName)
    {
        bool isAccessoryOrAudio = categoryName.Contains("Phụ kiện", StringComparison.OrdinalIgnoreCase) ||
                                  categoryName.Contains("Tai nghe", StringComparison.OrdinalIgnoreCase) ||
                                  categoryName.Contains("Loa", StringComparison.OrdinalIgnoreCase);

        if (isAccessoryOrAudio)
        {
            if (specs.MissingSpecs.Contains("Thông số kỹ thuật chi tiết"))
                return (45, true, "Thiếu thông số kỹ thuật chi tiết trong kho.");
            return (78, false, "Thông số phần cứng đáp ứng tốt nhóm phụ kiện/âm thanh.");
        }

        var parts = new List<double>();
        var notes = new List<string>();
        bool missing = false;

        if (specs.CpuScore.HasValue)
        {
            parts.Add(specs.CpuScore.Value);
            notes.Add($"CPU {specs.CpuModel}");
        }
        else missing = true;

        if (specs.RamGb.HasValue)
        {
            double ramScore = specs.RamGb.Value switch
            {
                >= 32 => 98,
                >= 16 => 88,
                >= 12 => 76,
                >= 8 => 62,
                >= 6 => 50,
                _ => 38
            };
            parts.Add(ramScore);
            notes.Add($"RAM {specs.RamGb}GB");
        }
        else missing = true;

        if (specs.GpuScore.HasValue)
        {
            parts.Add(specs.GpuScore.Value);
            notes.Add($"GPU {specs.GpuModel}");
        }

        if (specs.SsdGb.HasValue)
        {
            double ssdScore = specs.SsdGb.Value >= 1024 ? 95 : specs.SsdGb.Value >= 512 ? 82 : specs.SsdGb.Value >= 256 ? 65 : 48;
            parts.Add(ssdScore);
        }

        if (parts.Count == 0)
            return (35, true, "Chưa đủ dữ liệu CPU/RAM/GPU trong kho để xác thực hiệu năng.");

        double avg = parts.Average();
        if (missing) avg -= 8; // Phạt nhẹ nếu thiếu thông số trọng yếu để tránh đánh giá quá cao máy thiếu thông tin
        avg = Math.Clamp(avg, 20, 100);

        return (avg, missing, notes.Count > 0 ? string.Join(", ", notes) : "Dựa trên dữ liệu phần cứng thực tế");
    }

    private static (double Score, string Explain) ScorePriceValue(decimal price, double perfScore, ShoppingProfile profile)
    {
        var culture = CultureInfo.GetCultureInfo("vi-VN");
        if (profile.MaxBudget.HasValue && profile.MaxBudget.Value > 0)
        {
            var ratio = (double)(price / profile.MaxBudget.Value);
            if (ratio > 1.0)
                return (Math.Max(15, 50 - (ratio - 1.0) * 100), $"Giá {price.ToString("N0", culture)}đ vượt trần ngân sách.");

            // Điểm ngọt: 65%–92% ngân sách cho giá trị cấu hình tối đa mà không chạm kịch trần
            double budgetFit = ratio switch
            {
                <= 0.55 => 78 + (perfScore * 0.12),
                <= 0.90 => 84 + (perfScore * 0.14),
                _ => 74 + (perfScore * 0.14)
            };
            return (Math.Clamp(budgetFit, 40, 99), $"Nằm gọn trong ngân sách ({ratio:P0} mức tối đa), tỷ lệ hiệu năng/giá tốt.");
        }

        // Không có ngân sách cụ thể: tính cân bằng hiệu năng trên giá tiền (triệu VNĐ)
        double millions = (double)(price / 1_000_000m);
        if (millions <= 0.1) return (60, "Chưa rõ tương quan giá.");
        double pp = Math.Clamp(60 + (perfScore / Math.Max(4.0, millions)) * 6.5, 45, 96);
        return (pp, $"Tối ưu hiệu năng trên mức giá {price.ToString("N0", culture)}đ.");
    }

    private static (double Score, bool Missing, string Explain) ScoreNeedFit(
        CandidateProductRow cand,
        ParsedProductSpecs specs,
        ShoppingProfile profile)
    {
        double score = 68;
        bool missing = specs.MissingSpecs.Count >= 4;
        var reasons = new List<string>();
        var text = $"{cand.TenSanPham} {cand.ThongSoKyThuat} {cand.MoTa}".ToLowerInvariant();

        switch (profile.PrimaryPurpose)
        {
            case "Gaming":
                if (specs.HasDedicatedGpu == true)
                {
                    score += 22;
                    reasons.Add($"có GPU rời {specs.GpuModel}");
                }
                else
                {
                    score -= 30;
                    reasons.Add("không có GPU rời cho game nặng");
                }
                if (specs.RefreshRateHz >= 144) score += 8;
                if (specs.RamGb >= 16) score += 6;
                else if (specs.RamGb.HasValue && specs.RamGb < 16) score -= 10;
                break;

            case "GraphicDesign":
            case "AI_Data":
                if (specs.RamGb >= 16) { score += 16; reasons.Add($"RAM {specs.RamGb}GB phù hợp xử lý dữ liệu/đồ họa"); }
                else if (specs.RamGb.HasValue) { score -= 18; reasons.Add($"RAM {specs.RamGb}GB còn hạn chế với đồ họa/AI nặng"); }
                if (specs.HasDedicatedGpu == true) { score += 14; reasons.Add($"GPU rời {specs.GpuModel}"); }
                else if (profile.PrimaryPurpose == "AI_Data") { score -= 10; }
                break;

            case "Programming":
            case "ITStudent":
                if (specs.RamGb >= 16) { score += 18; reasons.Add($"RAM {specs.RamGb}GB đa nhiệm IDE/Docker mượt"); }
                else if (specs.RamGb >= 8) { score += 4; reasons.Add("RAM 8GB đủ code cơ bản (nên nâng cấp khi chạy Docker/AI)"); }
                if (specs.SsdGb >= 512) score += 6;
                if (specs.CpuScore >= 72) score += 6;
                break;

            case "Office":
                if (specs.RamGb >= 8) score += 10;
                if (specs.HasDedicatedGpu == true) score -= 5; // Máy gaming thường cồng kềnh, tốn pin hơn cho dân văn phòng
                if (specs.ScreenInches is >= 13 and <= 15.6) score += 6;
                reasons.Add("phù hợp tác vụ văn phòng, học tập hàng ngày");
                break;

            case "AudioEntertainment":
                if (text.Contains("anc") || text.Contains("chống ồn")) { score += 16; reasons.Add("hỗ trợ chống ồn ANC"); }
                if (text.Contains("ldac") || text.Contains("spatial") || text.Contains("bass")) { score += 10; }
                break;

            case "Photography":
                if (text.Contains("200mp") || text.Contains("48mp") || text.Contains("leica") || text.Contains("zeiss") || text.Contains("ois"))
                {
                    score += 20;
                    reasons.Add("cụm camera độ phân giải cao/chống rung");
                }
                break;
        }

        // Tuổi thọ dự kiến >= 4 năm đòi hỏi tối thiểu 16GB RAM và SSD 512GB
        if (profile.ExpectedLifespanYears >= 4)
        {
            if (specs.RamGb >= 16) score += 5;
            else if (specs.RamGb.HasValue && specs.RamGb < 16) score -= 8;
        }

        if (missing) score = Math.Min(score, 62);
        score = Math.Clamp(score, 15, 100);

        return (score, missing, reasons.Count > 0 ? string.Join(", ", reasons) : $"Khớp nhóm nhu cầu {ResponseGenerator.FormatPurposeLabel(profile.PrimaryPurpose)}");
    }

    private static (double Score, bool Missing, string Explain) ScoreUpgradeability(
        ParsedProductSpecs specs,
        ShoppingProfile profile,
        string categoryName)
    {
        if (!categoryName.Contains("Laptop", StringComparison.OrdinalIgnoreCase))
            return (65, false, "Tiêu chí nâng cấp chủ yếu áp dụng cho Laptop.");

        if (specs.IsUpgradeableVerified == true)
            return (92, false, specs.UpgradeabilityText ?? "Hỗ trợ nâng cấp.");

        if (specs.IsUpgradeableVerified == false)
        {
            double s = profile.UpgradeabilityNeed == "Required" ? 20 : 52;
            return (s, false, specs.UpgradeabilityText ?? "RAM/SSD hàn liền, không nâng cấp được.");
        }

        // Không tự đoán có khe nâng cấp nếu DB không công bố!
        return (45, true, "Chưa có dữ liệu xác thực về khe RAM/SSD trống trong thông số kho.");
    }

    private static (double Score, bool Missing, string Explain) ScoreMobility(
        ParsedProductSpecs specs,
        ShoppingProfile profile,
        string categoryName)
    {
        bool hasBat = specs.BatteryWh.HasValue || specs.BatteryHours.HasValue || specs.BatteryMah.HasValue;
        bool hasWeight = specs.WeightKg.HasValue;

        if (!hasBat && !hasWeight)
            return (40, true, "Chưa có thông số Pin và Trọng lượng trong kho (không tự suy đoán).");

        double score = 60;
        var notes = new List<string>();

        if (specs.BatteryHours.HasValue)
        {
            score += specs.BatteryHours >= 15 ? 25 : specs.BatteryHours >= 10 ? 18 : 8;
            notes.Add($"Pin ~{specs.BatteryHours}h");
        }
        else if (specs.BatteryWh.HasValue)
        {
            score += specs.BatteryWh >= 60 ? 22 : specs.BatteryWh >= 50 ? 15 : 5;
            notes.Add($"Pin {specs.BatteryWh}Wh");
        }
        else if (specs.BatteryMah.HasValue)
        {
            score += specs.BatteryMah >= 4800 ? 22 : specs.BatteryMah >= 4000 ? 15 : 8;
            notes.Add($"Pin {specs.BatteryMah}mAh");
        }

        if (hasWeight)
        {
            if (categoryName.Contains("Laptop", StringComparison.OrdinalIgnoreCase))
            {
                if (specs.WeightKg <= 1.35) { score += 15; notes.Add($"siêu nhẹ {specs.WeightKg:0.##}kg"); }
                else if (specs.WeightKg <= 1.7) { score += 8; notes.Add($"gọn nhẹ {specs.WeightKg:0.##}kg"); }
                else { score -= (profile.WeightRequirement == "UltraLight" ? 20 : 5); notes.Add($"nặng {specs.WeightKg:0.##}kg"); }
            }
            else
            {
                score += 10;
                notes.Add(specs.WeightText ?? $"{specs.WeightKg:0.##}kg");
            }
        }
        else if (categoryName.Contains("Laptop", StringComparison.OrdinalIgnoreCase))
        {
            // Thiếu trọng lượng -> không chấm tối đa
            score = Math.Min(score, 72);
            notes.Add("thiếu dữ liệu trọng lượng");
        }

        return (Math.Clamp(score, 20, 100), !hasBat || !hasWeight, string.Join(", ", notes));
    }

    private static (double Score, bool Missing, string Explain) ScoreReviews(double avgRating, int ratedCount)
    {
        if (ratedCount <= 0)
            return (55, true, "Sản phẩm chưa có đánh giá thực tế được công khai.");

        // Bayesian average kéo về mức trung tính 3.8 khi ít đánh giá
        double bayesian = (avgRating * ratedCount + 3.8 * 3) / (ratedCount + 3);
        double score = Math.Clamp(bayesian * 20.0, 20, 100);
        return (score, false, $"Trung bình {avgRating:0.0}/5 sao từ {ratedCount} đánh giá xác thực.");
    }

    private static (double Score, string Explain) ScorePreferences(
        CandidateProductRow cand,
        ParsedProductSpecs specs,
        ShoppingProfile profile)
    {
        double score = 68;
        var notes = new List<string>();

        if (profile.PreferredBrands.Count > 0)
        {
            if (profile.PreferredBrands.Any(b => cand.BrandName.Contains(b, StringComparison.OrdinalIgnoreCase) ||
                                                 cand.TenSanPham.Contains(b, StringComparison.OrdinalIgnoreCase)))
            {
                score += 28;
                notes.Add($"đúng thương hiệu ưu tiên ({cand.BrandName})");
            }
            else
            {
                score -= 10;
            }
        }

        if (specs.RefreshRateHz >= 120)
        {
            score += 8;
            notes.Add($"màn hình mượt {specs.RefreshRateHz}Hz");
        }

        return (Math.Clamp(score, 30, 100), notes.Count > 0 ? string.Join(", ", notes) : "Cân đối các tiêu chí phụ.");
    }

    private static void BuildInsightsAndWarnings(ScoredProductResult r, ShoppingProfile profile)
    {
        var culture = CultureInfo.GetCultureInfo("vi-VN");
        var topCriteria = r.Score.Criteria.OrderByDescending(c => c.RawScore).Take(3).ToList();

        foreach (var c in topCriteria)
        {
            if (c.RawScore >= 72 && !c.HasMissingData)
                r.Strengths.Add($"{c.Label}: {c.Explanation}");
        }

        if (r.AverageRating >= 4.5 && r.ReviewCount > 0)
            r.Reasons.Add($"Được khách hàng EMUA đánh giá {r.AverageRating:0.0}/5 sao ({r.ReviewCount} lượt).");

        if (profile.MaxBudget.HasValue)
            r.Reasons.Add($"Phiên bản {r.RecommendedVariant.Label} giá {r.RecommendedVariant.Price.ToString("N0", culture)}đ nằm trong ngân sách tối đa {profile.MaxBudget.Value.ToString("N0", culture)}đ.");

        if (!string.IsNullOrWhiteSpace(r.Specs.CpuModel) || r.Specs.RamGb.HasValue)
            r.Reasons.Add($"Cấu hình thực tế: {string.Join(", ", new[] { r.Specs.CpuModel, r.Specs.RamGb.HasValue ? $"RAM {r.Specs.RamGb}GB" : null, r.Specs.GpuModel }.Where(x => !string.IsNullOrWhiteSpace(x)))}.");

        foreach (var c in r.Score.Criteria.Where(x => x.RawScore < 60 && !x.HasMissingData))
        {
            r.Weaknesses.Add($"{c.Label} ở mức hạn chế ({c.Explanation}).");
        }

        if (r.Specs.MissingSpecs.Count > 0)
        {
            r.Warnings.Add($"Kho chưa cập nhật đầy đủ: {string.Join(", ", r.Specs.MissingSpecs)} — không tự suy đoán các thông số này.");
        }

        if (profile.PrimaryPurpose == "Gaming" && r.Specs.HasDedicatedGpu == false)
        {
            r.Warnings.Add("Không có GPU rời: chỉ phù hợp game nhẹ/eSports cơ bản, không phù hợp game 3D AAA.");
        }

        if (profile.UpgradeabilityNeed == "Required" && r.Specs.IsUpgradeableVerified == false)
        {
            r.Warnings.Add("Không hỗ trợ nâng cấp RAM/SSD sau khi mua.");
        }
    }

    private static int? ExtractExplicitMinRamRequirement(ShoppingProfile profile)
    {
        foreach (var c in profile.MustHaveConstraints)
        {
            var cl = c.ToLowerInvariant();
            if ((cl.Contains("bắt buộc") || cl.Contains("tối thiểu")) && cl.Contains("16gb"))
                return 16;
            if ((cl.Contains("bắt buộc") || cl.Contains("tối thiểu")) && cl.Contains("32gb"))
                return 32;
        }
        return null;
    }

    private static bool HasExplicitDedicatedGpuRequirement(ShoppingProfile profile)
    {
        var q = (profile.RawQuery ?? "").ToLowerInvariant();
        return q.Contains("bắt buộc card rời") || q.Contains("phải có card rời") || q.Contains("bắt buộc rtx") ||
               profile.MustHaveConstraints.Any(c => c.Contains("bắt buộc", StringComparison.OrdinalIgnoreCase) && c.Contains("GPU", StringComparison.OrdinalIgnoreCase));
    }

    private static string BuildVariantLabel(CandidateVariantRow v)
    {
        var parts = new[] { v.MauSac, v.PhienBan }.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        return parts.Count > 0 ? string.Join(" / ", parts) : "Bản tiêu chuẩn";
    }
}
