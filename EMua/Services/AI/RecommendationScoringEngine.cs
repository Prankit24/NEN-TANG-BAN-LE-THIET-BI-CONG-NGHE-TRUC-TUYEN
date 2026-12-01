using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using EMua.Data;
using EMua.Helpers;
using EMua.Models.AI;
using Microsoft.EntityFrameworkCore;

namespace EMua.Services.AI;

/// <summary>
/// Thuật toán chấm điểm & kiểm tra ràng buộc đa tiêu chí (Hard Constraint + Scoring Engine).
/// - Phân tách rạch ròi MandatoryConstraints vs SoftPreferences.
/// - Không tự ý tăng ngân sách gốc bắt buộc.
/// - Nếu thiếu thông số để xác minh điều kiện bắt buộc -> đánh dấu Unknown (không tự PASS).
/// - Tách biệt ExactMatches (đáp ứng 100% điều kiện bắt buộc) và AlternativeMatches (phương án thay thế).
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
        var response = new SmartAdvisorResponse
        {
            Profile = profile,
            RecommendedConfig = ResponseGenerator.BuildRecommendedConfig(profile)
        };

        // 1. Truy vấn lọc trước tại SQL (chỉ sản phẩm hiển thị & biến thể còn hàng hợp lệ)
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

        // Giá thấp nhất còn hàng trong danh mục
        response.LowestCategoryPrice = await baseQuery
            .Select(p => p.BienTheSanPhams
                .Where(v => v.SoLuong > 0 && v.Gia > 0 && v.TrangThai != "Ẩn" && v.TrangThai != "Ngừng bán" && v.TrangThai != "Hết hàng")
                .Min(v => (decimal?)v.Gia))
            .Where(min => min.HasValue)
            .OrderBy(min => min)
            .FirstOrDefaultAsync(cancellationToken);

        // Nếu Brand là bắt buộc, lọc thương hiệu ngay tại SQL cho tập ứng viên chính;
        // nếu không có máy nào hoặc cần tìm Alternative, vẫn có baseQuery dự phòng.
        var effectiveMaxForPool = allowNearBudgetFallback
            ? (profile.FlexibleMaxBudget ?? profile.OriginalMaxBudget ?? profile.MaxBudget)
            : (profile.OriginalMaxBudget ?? profile.MaxBudget);

        var poolQuery = baseQuery;
        if (effectiveMaxForPool.HasValue)
        {
            var poolMax = effectiveMaxForPool.Value;
            poolQuery = poolQuery.Where(p => p.BienTheSanPhams.Any(v =>
                v.SoLuong > 0 && v.Gia > 0 && v.TrangThai != "Ẩn" && v.TrangThai != "Ngừng bán" && v.TrangThai != "Hết hàng" &&
                v.Gia <= poolMax));
        }

        // Nếu Brand bắt buộc, ưu tiên tải các hãng được yêu cầu trước để không bị Top 60 cắt mất hãng yêu cầu
        List<CandidateProductRow> candidates;
        if (profile.BrandConstraintMode == "Mandatory" && profile.PreferredBrands.Count > 0)
        {
            var brandFilteredQuery = ApplyBrandSqlFilter(poolQuery, profile.PreferredBrands);
            candidates = await ProjectCandidatesAsync(brandFilteredQuery, 50, cancellationToken);

            if (candidates.Count < 3 && allowNearBudgetFallback)
            {
                var extra = await ProjectCandidatesAsync(poolQuery, 30, cancellationToken);
                var existingIds = candidates.Select(c => c.MaSanPham).ToHashSet();
                candidates.AddRange(extra.Where(e => !existingIds.Contains(e.MaSanPham)));
            }
        }
        else
        {
            candidates = await ProjectCandidatesAsync(poolQuery, 60, cancellationToken);
        }

        // Nếu ngân sách quá thấp đến mức poolQuery (<= FlexibleMax) trống hoàn toàn, lấy top rẻ nhất để làm Alternative minh bạch
        if (candidates.Count == 0 && allowNearBudgetFallback)
        {
            candidates = await ProjectCandidatesAsync(baseQuery.OrderBy(p => p.BienTheSanPhams.Where(v => v.SoLuong > 0).Min(v => (decimal?)v.Gia)), 15, cancellationToken);
        }

        response.CandidateEvaluatedCount = candidates.Count;

        var originalMax = profile.OriginalMaxBudget ?? profile.MaxBudget;
        var exactList = new List<ScoredProductResult>();
        var altEntries = new List<(ScoredProductResult Item, int ViolatedCount, int UnknownCount)>();

        foreach (var cand in candidates)
        {
            // Nếu có ngân sách gốc, thử đánh giá biến thể tốt nhất TRONG ngân sách gốc trước;
            // nếu không có biến thể nào trong ngân sách gốc mới xét biến thể gần nhất làm Alternative.
            var inBudgetVariants = cand.Variants.Where(v => v.SoLuong > 0 && v.Gia > 0).ToList();
            bool hasVariantInOriginalMax = !originalMax.HasValue || inBudgetVariants.Any(v => v.Gia <= originalMax.Value);

            var scored = ScoreCandidate(cand, profile, preferWithinOriginalBudget: hasVariantInOriginalMax);
            if (scored == null) continue;

            var (allSatisfied, violatedCount, unknownCount) = EvaluateHardConstraints(cand, scored, profile);
            scored.MeetsAllHardConstraints = allSatisfied;

            if (allSatisfied)
            {
                exactList.Add(scored);
            }
            else if (allowNearBudgetFallback)
            {
                altEntries.Add((scored, violatedCount, unknownCount));
            }
        }

        // Sắp xếp ExactMatches: Tổng điểm giảm dần -> Rating -> Giá -> ID
        var exactTop = exactList
            .OrderByDescending(s => s.Score.TotalScore)
            .ThenByDescending(s => s.AverageRating)
            .ThenBy(s => s.RecommendedVariant.Price)
            .ThenBy(s => s.ProductId)
            .Take(3)
            .ToList();

        for (int i = 0; i < exactTop.Count; i++)
            exactTop[i].Rank = i + 1;

        response.ExactMatches = exactTop;
        response.MatchStatus = exactTop.Count > 0 ? "ExactMatch" : "NoExactMatch";

        // Phương án thay thế: tách riêng hoàn toàn khỏi ExactMatches
        // Nếu ExactMatches < 3 (hoặc = 0), gợi ý tối đa 3 phương án thay thế ít vi phạm nhất & điểm cao nhất
        if (allowNearBudgetFallback && exactTop.Count < 3 && altEntries.Count > 0)
        {
            var exactIds = exactTop.Select(e => e.ProductId).ToHashSet();
            var altTop = altEntries
                .Where(a => !exactIds.Contains(a.Item.ProductId))
                .OrderBy(a => a.ViolatedCount)
                .ThenBy(a => a.UnknownCount)
                .ThenBy(a => a.Item.BudgetExcessAmount ?? 0m)
                .ThenByDescending(a => a.Item.Score.TotalScore)
                .Take(3)
                .Select(a => a.Item)
                .ToList();

            response.AlternativeMatches = altTop;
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
            var scored = ScoreCandidate(row, profile, preferWithinOriginalBudget: true, allowOutOfStockFallback: true);
            if (scored != null)
            {
                var (allSatisfied, _, _) = EvaluateHardConstraints(row, scored, profile);
                scored.MeetsAllHardConstraints = allSatisfied;
                list.Add(scored);
            }
        }

        return list.OrderBy(x => ids.IndexOf(x.ProductId)).ToList();
    }

    private static (bool AllSatisfied, int ViolatedCount, int UnknownCount) EvaluateHardConstraints(
        CandidateProductRow cand,
        ScoredProductResult scored,
        ShoppingProfile profile)
    {
        var culture = CultureInfo.GetCultureInfo("vi-VN");
        int violated = 0;
        int unknown = 0;

        scored.MetRequirements.Clear();
        scored.UnmetRequirements.Clear();
        scored.UnverifiedSpecs.Clear();
        scored.BudgetExcessAmount = null;

        // 1. Visibility & Stock
        scored.MetRequirements.Add("Trạng thái đang hiển thị và còn hàng thực tế trong kho");

        // 2. Category
        if (profile.ProductCategory != "All")
            scored.MetRequirements.Add($"Đúng danh mục {ResponseGenerator.FormatCategoryLabel(profile.ProductCategory)}");

        // 3. Budget (Ngân sách gốc bắt buộc)
        var originalMax = profile.OriginalMaxBudget ?? profile.MaxBudget;
        var price = scored.RecommendedVariant.Price;
        if (originalMax.HasValue)
        {
            if (price <= originalMax.Value)
            {
                scored.MetRequirements.Add($"Giá {price.ToString("N0", culture)}đ nằm trong ngân sách tối đa {originalMax.Value.ToString("N0", culture)}đ");
            }
            else
            {
                violated++;
                var excess = price - originalMax.Value;
                scored.BudgetExcessAmount = excess;
                scored.UnmetRequirements.Add($"Vượt ngân sách gốc +{excess.ToString("N0", culture)}đ (giá {price.ToString("N0", culture)}đ > {originalMax.Value.ToString("N0", culture)}đ)");
            }
        }

        // Chỉ coi MinBudget là hard constraint nếu khách nói rõ "trên X" / "từ X đến Y" (không phải flex range của "tầm X")
        bool isHardMin = profile.MinBudget.HasValue && (!profile.TargetBudget.HasValue || profile.MinBudget.Value >= profile.TargetBudget.Value * 0.85m);
        if (isHardMin && price < profile.MinBudget!.Value)
        {
            violated++;
            scored.UnmetRequirements.Add($"Thấp hơn ngưỡng tối thiểu {profile.MinBudget.Value.ToString("N0", culture)}đ");
        }

        // 4. Brand (Bắt buộc vs Ưu tiên)
        if (profile.PreferredBrands.Count > 0)
        {
            bool brandMatched = profile.PreferredBrands.Any(b =>
                cand.BrandName.Contains(b, StringComparison.OrdinalIgnoreCase) ||
                cand.TenSanPham.Contains(b, StringComparison.OrdinalIgnoreCase));

            if (brandMatched)
            {
                scored.MetRequirements.Add($"Đúng thương hiệu yêu cầu ({cand.BrandName})");
            }
            else if (profile.BrandConstraintMode == "Mandatory")
            {
                violated++;
                scored.UnmetRequirements.Add($"Không thuộc thương hiệu bắt buộc ({string.Join(" hoặc ", profile.PreferredBrands)}, sản phẩm là {cand.BrandName})");
            }
            else
            {
                scored.Considerations.Add($"Khác thương hiệu ưu tiên ({string.Join(" / ", profile.PreferredBrands)}); đề xuất {cand.BrandName} do phù hợp cấu hình/giá.");
            }
        }

        // 5. CPU (nếu có yêu cầu cụ thể)
        if (!string.IsNullOrWhiteSpace(profile.RequiredCpuKeyword))
        {
            if (string.IsNullOrWhiteSpace(scored.Specs.CpuModel))
            {
                unknown++;
                scored.UnverifiedSpecs.Add($"CPU (chưa xác minh được để đối chiếu yêu cầu {profile.RequiredCpuKeyword})");
            }
            else if (CpuMatchesRequirement(scored.Specs.CpuModel, profile.RequiredCpuKeyword))
            {
                scored.MetRequirements.Add($"CPU {scored.Specs.CpuModel} đáp ứng yêu cầu {profile.RequiredCpuKeyword}");
            }
            else
            {
                violated++;
                scored.UnmetRequirements.Add($"CPU {scored.Specs.CpuModel} không khớp yêu cầu {profile.RequiredCpuKeyword}");
            }
        }

        // 6. GPU (nếu bắt buộc GPU rời / RTX)
        if (profile.RequiresDedicatedGpu)
        {
            if (scored.Specs.HasDedicatedGpu == null)
            {
                unknown++;
                scored.UnverifiedSpecs.Add("Card đồ họa (GPU) chưa được xác minh trong thông số kho");
            }
            else if (scored.Specs.HasDedicatedGpu == false)
            {
                violated++;
                scored.UnmetRequirements.Add($"Không có GPU rời chuyên dụng (hiện chỉ ghi nhận: {scored.Specs.GpuModel ?? "đồ họa tích hợp"})");
            }
            else if (!string.IsNullOrWhiteSpace(profile.RequiredGpuKeyword))
            {
                if (GpuMatchesRequirement(scored.Specs.GpuModel, profile.RequiredGpuKeyword))
                    scored.MetRequirements.Add($"GPU {scored.Specs.GpuModel} đáp ứng yêu cầu {profile.RequiredGpuKeyword}");
                else
                {
                    violated++;
                    scored.UnmetRequirements.Add($"GPU {scored.Specs.GpuModel} chưa đạt mức {profile.RequiredGpuKeyword} yêu cầu");
                }
            }
            else
            {
                scored.MetRequirements.Add($"Có GPU rời {scored.Specs.GpuModel}");
            }
        }

        // 7. RAM (nếu bắt buộc >= MinRamGb)
        if (profile.MinRamGb.HasValue)
        {
            if (!scored.Specs.RamGb.HasValue)
            {
                unknown++;
                scored.UnverifiedSpecs.Add($"Dung lượng RAM (chưa xác minh được yêu cầu >= {profile.MinRamGb}GB)");
            }
            else if (scored.Specs.RamGb.Value >= profile.MinRamGb.Value)
            {
                scored.MetRequirements.Add($"RAM {scored.Specs.RamGb}GB đáp ứng mức tối thiểu {profile.MinRamGb}GB");
            }
            else
            {
                violated++;
                scored.UnmetRequirements.Add($"RAM {scored.Specs.RamGb}GB thấp hơn yêu cầu tối thiểu {profile.MinRamGb}GB");
            }
        }

        // 8. SSD (nếu bắt buộc >= MinSsdGb)
        if (profile.MinSsdGb.HasValue)
        {
            if (!scored.Specs.SsdGb.HasValue)
            {
                unknown++;
                scored.UnverifiedSpecs.Add($"Dung lượng SSD (chưa xác minh được yêu cầu >= {profile.MinSsdGb}GB)");
            }
            else if (scored.Specs.SsdGb.Value >= profile.MinSsdGb.Value)
            {
                scored.MetRequirements.Add($"SSD {scored.Specs.SsdGb}GB đáp ứng mức tối thiểu");
            }
            else
            {
                violated++;
                scored.UnmetRequirements.Add($"SSD {scored.Specs.SsdGb}GB thấp hơn yêu cầu");
            }
        }

        // 9. Trọng lượng (nếu bắt buộc <= MaxWeightKg / siêu nhẹ)
        if (profile.MaxWeightKg.HasValue)
        {
            if (!scored.Specs.WeightKg.HasValue)
            {
                unknown++;
                scored.UnverifiedSpecs.Add($"Trọng lượng (chưa có dữ liệu kg để xác minh yêu cầu <= {profile.MaxWeightKg:0.##}kg)");
            }
            else if (scored.Specs.WeightKg.Value <= profile.MaxWeightKg.Value)
            {
                scored.MetRequirements.Add($"Trọng lượng {scored.Specs.WeightKg:0.##}kg đạt yêu cầu <= {profile.MaxWeightKg:0.##}kg");
            }
            else
            {
                violated++;
                scored.UnmetRequirements.Add($"Trọng lượng {scored.Specs.WeightKg:0.##}kg nặng hơn mức yêu cầu <= {profile.MaxWeightKg:0.##}kg");
            }
        }

        // 10. Khả năng nâng cấp (nếu bắt buộc)
        if (profile.UpgradeabilityNeed == "Required")
        {
            if (scored.Specs.IsUpgradeableVerified == null)
            {
                unknown++;
                scored.UnverifiedSpecs.Add("Khả năng nâng cấp RAM/SSD (chưa có thông tin xác thực trong kho)");
            }
            else if (scored.Specs.IsUpgradeableVerified == true)
            {
                scored.MetRequirements.Add("Xác minh có hỗ trợ nâng cấp RAM/SSD");
            }
            else
            {
                violated++;
                scored.UnmetRequirements.Add(scored.Specs.UpgradeabilityText ?? "Không hỗ trợ nâng cấp RAM/SSD");
            }
        }

        // Bổ sung danh sách thông số chưa xác minh chung của sản phẩm để minh bạch tuyệt đối
        foreach (var ms in scored.Specs.MissingSpecs)
        {
            if (!scored.UnverifiedSpecs.Any(u => u.StartsWith(ms, StringComparison.OrdinalIgnoreCase)))
                scored.UnverifiedSpecs.Add($"{ms} chưa cập nhật trong dữ liệu kho");
        }

        // Đồng bộ Warnings cho UI hiện tại
        foreach (var unmet in scored.UnmetRequirements)
        {
            if (!scored.Warnings.Contains(unmet)) scored.Warnings.Add(unmet);
        }

        return (violated == 0 && unknown == 0, violated, unknown);
    }

    private static bool CpuMatchesRequirement(string actualCpu, string requiredCpu)
    {
        var a = actualCpu.ToLowerInvariant().Replace(" ", "");
        var r = requiredCpu.ToLowerInvariant().Replace(" ", "");
        if (a.Contains(r)) return true;
        // Core Ultra 7 đáp ứng hoặc tương đương Core i7
        if (r == "corei7" && (a.Contains("ultra7") || a.Contains("i7"))) return true;
        if (r == "corei5" && (a.Contains("ultra5") || a.Contains("i5") || a.Contains("core5") || a.Contains("i7") || a.Contains("ultra7"))) return true;
        return false;
    }

    private static bool GpuMatchesRequirement(string? actualGpu, string requiredGpu)
    {
        if (string.IsNullOrWhiteSpace(actualGpu)) return false;
        var mReq = Regex.Match(requiredGpu, @"(\d{4})");
        var mAct = Regex.Match(actualGpu, @"(\d{4})");
        if (mReq.Success && mAct.Success &&
            int.TryParse(mReq.Groups[1].Value, out var reqNum) &&
            int.TryParse(mAct.Groups[1].Value, out var actNum))
        {
            return actNum >= reqNum; // RTX 4060 / 4070 đạt RTX 4060; RTX 4050 / 3050 không đạt
        }
        return actualGpu.Contains(requiredGpu, StringComparison.OrdinalIgnoreCase);
    }

    private static IQueryable<Models.Database.SanPham> ApplyBrandSqlFilter(
        IQueryable<Models.Database.SanPham> query,
        List<string> brands)
    {
        var lowers = brands.Select(b => b.ToLowerInvariant()).Distinct().ToList();
        return query.Where(p =>
            (p.MaThuongHieuNavigation != null && p.MaThuongHieuNavigation.TenThuongHieu != null &&
             lowers.Any(b => p.MaThuongHieuNavigation.TenThuongHieu.ToLower().Contains(b))) ||
            (p.TenSanPham != null && lowers.Any(b => p.TenSanPham.ToLower().Contains(b))));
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
                p.MaDanhMucNavigation != null && p.MaDanhMucNavigation.TenDanhMuc != null &&
                (p.MaDanhMucNavigation.TenDanhMuc.ToLower().Contains("gaming") ||
                 p.MaDanhMucNavigation.TenDanhMuc.ToLower().Contains("laptop") ||
                 p.MaDanhMucNavigation.TenDanhMuc.ToLower().Contains("phụ kiện"))),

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
        bool preferWithinOriginalBudget,
        bool allowOutOfStockFallback = false)
    {
        var allValidVariants = cand.Variants
            .Where(v => allowOutOfStockFallback || (v.SoLuong > 0 && v.Gia > 0))
            .ToList();

        if (allValidVariants.Count == 0)
            return null;

        var originalMax = profile.OriginalMaxBudget ?? profile.MaxBudget;
        var eligibleVariants = (preferWithinOriginalBudget && originalMax.HasValue)
            ? allValidVariants.Where(v => v.Gia <= originalMax.Value).ToList()
            : allValidVariants;

        if (eligibleVariants.Count == 0)
            eligibleVariants = allValidVariants;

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

        var (perfScore, perfMissing, perfExplain) = ScorePerformance(parsedSpecs, cand.CategoryName);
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
            DataCompletenessPercent = parsedSpecs.DataCompletenessPercent,
            DataCompletenessLabel = parsedSpecs.DataCompletenessLabel,
            RecommendedVariant = new RecommendedVariantDto
            {
                VariantId = chosenVariant.MaBienThe,
                Label = variantLabel,
                Price = chosenVariant.Gia,
                Stock = chosenVariant.SoLuong,
                ImageUrl = variantImg
            },
            AvailableVariants = allValidVariants.Select(v => new RecommendedVariantDto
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

        BuildInsights(result, profile);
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
                              profile.ExpectedLifespanYears >= 4 ||
                              profile.MinRamGb >= 16 ||
                              profile.RequiresDedicatedGpu;

        if (!needsHighSpecs)
            return eligibleVariants.OrderBy(v => v.Gia).First();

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
        ParsedProductSpecs specs, string categoryName)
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
        if (missing) avg -= 8;
        avg = Math.Clamp(avg, 20, 100);

        return (avg, missing, notes.Count > 0 ? string.Join(", ", notes) : "Dựa trên dữ liệu phần cứng thực tế");
    }

    private static (double Score, string Explain) ScorePriceValue(decimal price, double perfScore, ShoppingProfile profile)
    {
        var culture = CultureInfo.GetCultureInfo("vi-VN");
        var targetOrMax = profile.TargetBudget ?? profile.OriginalMaxBudget ?? profile.MaxBudget;

        if (targetOrMax.HasValue && targetOrMax.Value > 0)
        {
            var ratio = (double)(price / targetOrMax.Value);
            if (ratio > 1.0)
                return (Math.Max(15, 50 - (ratio - 1.0) * 120), $"Giá {price.ToString("N0", culture)}đ vượt ngân sách gốc.");

            double budgetFit = ratio switch
            {
                <= 0.55 => 76 + (perfScore * 0.12),
                <= 0.92 => 84 + (perfScore * 0.14),
                _ => 78 + (perfScore * 0.14)
            };
            return (Math.Clamp(budgetFit, 40, 99), $"Trong ngân sách gốc ({ratio:P0} mức mục tiêu/tối đa), tỷ lệ hiệu năng/giá tốt.");
        }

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
                if (specs.HasDedicatedGpu == true) score -= 5;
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
            score = Math.Min(score, 72);
            notes.Add("thiếu dữ liệu trọng lượng");
        }

        return (Math.Clamp(score, 20, 100), !hasBat || !hasWeight, string.Join(", ", notes));
    }

    private static (double Score, bool Missing, string Explain) ScoreReviews(double avgRating, int ratedCount)
    {
        if (ratedCount <= 0)
            return (55, true, "Sản phẩm chưa có đánh giá thực tế được công khai.");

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

    private static void BuildInsights(ScoredProductResult r, ShoppingProfile profile)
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

        r.Reasons.Add($"Phiên bản {r.RecommendedVariant.Label} giá {r.RecommendedVariant.Price.ToString("N0", culture)}đ (còn {r.RecommendedVariant.Stock} sản phẩm).");

        if (!string.IsNullOrWhiteSpace(r.Specs.CpuModel) || r.Specs.RamGb.HasValue)
            r.Reasons.Add($"Thông số thực tế: {string.Join(", ", new[] { r.Specs.CpuModel, r.Specs.RamGb.HasValue ? $"RAM {r.Specs.RamGb}GB" : null, r.Specs.GpuModel }.Where(x => !string.IsNullOrWhiteSpace(x)))}.");

        foreach (var c in r.Score.Criteria.Where(x => x.RawScore < 60 && !x.HasMissingData))
        {
            var note = $"{c.Label}: {c.Explanation}";
            r.Weaknesses.Add(note);
            if (!r.Considerations.Contains(note)) r.Considerations.Add(note);
        }

        if (r.Specs.MissingSpecs.Count > 0)
        {
            var missWarn = $"Kho chưa cập nhật: {string.Join(", ", r.Specs.MissingSpecs)} (Độ đầy đủ dữ liệu {r.DataCompletenessPercent:0}%).";
            r.Warnings.Add(missWarn);
            r.Considerations.Add(missWarn);
        }

        if (profile.PrimaryPurpose == "Gaming" && r.Specs.HasDedicatedGpu == false)
        {
            var gWarn = "Không có GPU rời: chỉ phù hợp game nhẹ/eSports cơ bản, không phù hợp game 3D AAA.";
            r.Warnings.Add(gWarn);
            r.Considerations.Add(gWarn);
        }
    }

    private static string BuildVariantLabel(CandidateVariantRow v)
    {
        var parts = new[] { v.MauSac, v.PhienBan }.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        return parts.Count > 0 ? string.Join(" / ", parts) : "Bản tiêu chuẩn";
    }
}
