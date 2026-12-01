using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EMua.Models.AI;

namespace EMua.Services.AI;

/// <summary>
/// So sánh tối đa 3 sản phẩm bằng dữ liệu thực tế và chấm điểm phù hợp theo hồ sơ nhu cầu.
/// Đánh dấu khác biệt quan trọng và giải thích sản phẩm nào hợp hơn cho từng mục đích sử dụng.
/// </summary>
public class SmartComparisonService
{
    private readonly RecommendationScoringEngine _scoringEngine;

    public SmartComparisonService(RecommendationScoringEngine scoringEngine)
    {
        _scoringEngine = scoringEngine;
    }

    public async Task<ComparisonResult> CompareAsync(
        IEnumerable<int> productIds,
        ShoppingProfile? profile = null,
        CancellationToken cancellationToken = default)
    {
        var ids = productIds.Where(id => id > 0).Distinct().Take(3).ToList();
        if (ids.Count < 2)
        {
            return new ComparisonResult
            {
                Success = false,
                Message = "Vui lòng chọn từ 2 đến 3 sản phẩm để so sánh chi tiết."
            };
        }

        profile ??= new ShoppingProfile { PrimaryPurpose = "General", ProductCategory = "All" };
        var products = await _scoringEngine.ScoreSpecificProductsAsync(ids, profile, cancellationToken);

        if (products.Count < 2)
        {
            return new ComparisonResult
            {
                Success = false,
                Message = "Không tìm thấy đủ sản phẩm đang hiển thị để so sánh."
            };
        }

        var culture = CultureInfo.GetCultureInfo("vi-VN");
        var result = new ComparisonResult
        {
            Success = true,
            Products = products
        };

        // 1. Đánh dấu khác biệt quan trọng dựa trên dữ liệu thực tế
        var bestScore = products.OrderByDescending(p => p.Score.TotalScore).First();
        var cheapest = products.OrderBy(p => p.RecommendedVariant.Price).First();
        var priciest = products.OrderByDescending(p => p.RecommendedVariant.Price).First();

        result.KeyDifferences.Add(new ComparisonDifferenceHighlight
        {
            Attribute = "Điểm phù hợp theo nhu cầu",
            WinnerProductName = bestScore.ProductName,
            Summary = $"{bestScore.ProductName} dẫn đầu với {bestScore.Score.TotalScore:0.0}/100 điểm cho nhu cầu {ResponseGenerator.FormatPurposeLabel(profile.PrimaryPurpose)}."
        });

        if (cheapest.ProductId != priciest.ProductId)
        {
            var diff = priciest.RecommendedVariant.Price - cheapest.RecommendedVariant.Price;
            result.KeyDifferences.Add(new ComparisonDifferenceHighlight
            {
                Attribute = "Chênh lệch giá bán",
                WinnerProductName = cheapest.ProductName,
                Summary = $"{cheapest.ProductName} ({cheapest.RecommendedVariant.Price.ToString("N0", culture)}đ) tiết kiệm hơn {diff.ToString("N0", culture)}đ so với {priciest.ProductName}."
            });
        }

        var cpuCandidates = products.Where(p => p.Specs.CpuScore.HasValue).ToList();
        if (cpuCandidates.Count >= 2)
        {
            var topCpu = cpuCandidates.OrderByDescending(p => p.Specs.CpuScore!.Value).First();
            result.KeyDifferences.Add(new ComparisonDifferenceHighlight
            {
                Attribute = "Vi xử lý (CPU)",
                WinnerProductName = topCpu.ProductName,
                Summary = $"{topCpu.ProductName} có CPU mạnh nhất trong nhóm ({topCpu.Specs.CpuModel})."
            });
        }

        var gpuCandidates = products.Where(p => p.Specs.GpuScore.HasValue).ToList();
        if (gpuCandidates.Count >= 1)
        {
            var topGpu = gpuCandidates.OrderByDescending(p => p.Specs.GpuScore!.Value).First();
            result.KeyDifferences.Add(new ComparisonDifferenceHighlight
            {
                Attribute = "Đồ họa (GPU)",
                WinnerProductName = topGpu.ProductName,
                Summary = $"{topGpu.ProductName} trang bị {topGpu.Specs.GpuModel} ({(topGpu.Specs.HasDedicatedGpu == true ? "GPU rời" : "GPU tích hợp")})."
            });
        }

        var ramCandidates = products.Where(p => p.Specs.RamGb.HasValue).ToList();
        if (ramCandidates.Count >= 2 && ramCandidates.Select(p => p.Specs.RamGb).Distinct().Count() > 1)
        {
            var topRam = ramCandidates.OrderByDescending(p => p.Specs.RamGb!.Value).First();
            result.KeyDifferences.Add(new ComparisonDifferenceHighlight
            {
                Attribute = "Dung lượng RAM",
                WinnerProductName = topRam.ProductName,
                Summary = $"{topRam.ProductName} có dung lượng RAM cao nhất ({topRam.Specs.RamGb}GB)."
            });
        }

        var ratedCandidates = products.Where(p => p.ReviewCount > 0).ToList();
        if (ratedCandidates.Count >= 1)
        {
            var topRated = ratedCandidates.OrderByDescending(p => p.AverageRating).ThenByDescending(p => p.ReviewCount).First();
            result.KeyDifferences.Add(new ComparisonDifferenceHighlight
            {
                Attribute = "Đánh giá khách hàng",
                WinnerProductName = topRated.ProductName,
                Summary = $"{topRated.ProductName} đạt {topRated.AverageRating:0.0}/5 sao từ {topRated.ReviewCount} đánh giá thực tế."
            });
        }

        // 2. Giải thích sản phẩm nào hợp hơn cho từng mục đích sử dụng (không mặc định đắt nhất là tốt nhất)
        var perfLeader = products.OrderByDescending(p => p.Score.Criteria.FirstOrDefault(c => c.Key == "performance")?.RawScore ?? 0).First();
        result.PurposeVerdicts.Add(new PurposeVerdictDto
        {
            PurposeLabel = "Gaming / Đồ họa nặng",
            RecommendedProductId = perfLeader.ProductId,
            RecommendedProductName = perfLeader.ProductName,
            Reason = $"{perfLeader.ProductName} có điểm hiệu năng phần cứng cao nhất ({perfLeader.Specs.CpuModel ?? "N/A"}{(perfLeader.Specs.GpuModel != null ? ", " + perfLeader.Specs.GpuModel : "")})."
        });

        var mobilityLeader = products.OrderByDescending(p => p.Score.Criteria.FirstOrDefault(c => c.Key == "mobility")?.RawScore ?? 0).First();
        result.PurposeVerdicts.Add(new PurposeVerdictDto
        {
            PurposeLabel = "Văn phòng & Di chuyển nhiều",
            RecommendedProductId = mobilityLeader.ProductId,
            RecommendedProductName = mobilityLeader.ProductName,
            Reason = mobilityLeader.Specs.MissingSpecs.Contains("Pin") && mobilityLeader.Specs.MissingSpecs.Contains("Trọng lượng")
                ? $"{mobilityLeader.ProductName} phù hợp hơn về giá/mức tiêu thụ cơ bản (lưu ý: kho chưa có đủ số liệu pin/trọng lượng)."
                : $"{mobilityLeader.ProductName} tối ưu hơn về tính di động ({mobilityLeader.Specs.BatteryText ?? "pin ổn"})."
        });

        var valueLeader = products.OrderByDescending(p => p.Score.Criteria.FirstOrDefault(c => c.Key == "price_value")?.RawScore ?? 0).First();
        result.PurposeVerdicts.Add(new PurposeVerdictDto
        {
            PurposeLabel = "Tối ưu ngân sách (Hiệu năng / Giá)",
            RecommendedProductId = valueLeader.ProductId,
            RecommendedProductName = valueLeader.ProductName,
            Reason = $"{valueLeader.ProductName} có tỷ lệ hiệu năng trên chi phí ({valueLeader.RecommendedVariant.Price.ToString("N0", culture)}đ) cân bằng nhất."
        });

        // 3. Giải thích rõ vì sao máy đắt nhất chưa chắc là lựa chọn tốt nhất
        if (bestScore.ProductId != priciest.ProductId)
        {
            result.CheapestVsBestExplanation = $"Sản phẩm đắt nhất ({priciest.ProductName}, {priciest.RecommendedVariant.Price.ToString("N0", culture)}đ) KHÔNG đứng #1 cho nhu cầu hiện tại: {bestScore.ProductName} ({bestScore.RecommendedVariant.Price.ToString("N0", culture)}đ) đạt điểm phù hợp cao hơn ({bestScore.Score.TotalScore:0.0} vs {priciest.Score.TotalScore:0.0}) và tiết kiệm chi phí hơn.";
        }
        else
        {
            result.CheapestVsBestExplanation = $"Trong nhóm so sánh này, {bestScore.ProductName} dẫn đầu cho nhu cầu hiện tại; tuy nhiên nếu ưu tiên tiết kiệm ngân sách hoặc tác vụ nhẹ, {cheapest.ProductName} ({cheapest.RecommendedVariant.Price.ToString("N0", culture)}đ) vẫn đáp ứng hợp lý và tiết kiệm hơn {(priciest.RecommendedVariant.Price - cheapest.RecommendedVariant.Price).ToString("N0", culture)}đ.";
        }

        return result;
    }
}
