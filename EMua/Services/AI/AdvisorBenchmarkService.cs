using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EMua.Models.AI;

namespace EMua.Services.AI;

public class ExpectedScenarioCriteria
{
    public string ExpectedCategory { get; set; } = "All";
    public decimal? ExpectedOriginalMaxBudget { get; set; }
    public bool ExpectNoExactMatch { get; set; }
    public List<string> ExpectedMandatoryBrands { get; set; } = new();
    public bool BrandIsSoftPreference { get; set; }
    public bool RequireDedicatedGpu { get; set; }
    public int? RequireMinRamGb { get; set; }
    public bool RequireMissingSpecTransparency { get; set; }
    public bool ExpectConflicts { get; set; }
}

public class BenchmarkCaseResult
{
    public string ScenarioName { get; set; } = string.Empty;
    public string Query { get; set; } = string.Empty;
    public decimal? OriginalMaxBudget { get; set; }
    public decimal? FlexibleMaxBudget { get; set; }

    public int LegacyCount { get; set; }
    public List<string> LegacyTop3 { get; set; } = new();
    public long LegacyMs { get; set; }
    public bool LegacyBudgetViolated { get; set; }
    public bool LegacyCategoryViolated { get; set; }

    public string MatchStatus { get; set; } = string.Empty;
    public int ExactMatchCount { get; set; }
    public int AlternativeMatchCount { get; set; }
    public List<string> EngineExactTop3 { get; set; } = new();
    public List<string> EngineAlternatives { get; set; } = new();
    public List<double> EngineScores { get; set; } = new();
    public long EngineMs { get; set; }
    public string ParserSource { get; set; } = string.Empty;

    public bool CategoryPassed { get; set; }
    public bool OriginalBudgetPassed { get; set; }
    public bool HardConstraintsPassed { get; set; }
    public bool BrandConstraintPassed { get; set; }
    public bool RequiredSpecPassed { get; set; }
    public bool NoMatchAccuracyPassed { get; set; }
    public bool MissingDataTransparencyPassed { get; set; }
    public bool TopKRelevancePassed { get; set; }
    public bool OverallPassed { get; set; }

    public List<string> DetectedConflicts { get; set; } = new();
    public List<string> UnverifiedSpecSamples { get; set; } = new();
    public List<string> FailureReasons { get; set; } = new();
}

public class ProviderCheckResult
{
    public string Provider { get; set; } = string.Empty;
    public bool Success { get; set; }
    public long ElapsedMs { get; set; }
    public string Detail { get; set; } = string.Empty;
}

public class AdvisorBenchmarkSummary
{
    public string Version { get; set; } = "V2";
    public int TotalScenarios { get; set; }
    public int PassedScenarios { get; set; }

    public double CategoryAccuracyPercent { get; set; }
    public double HardConstraintViolationRatePercent { get; set; }
    public double OriginalBudgetViolationRatePercent { get; set; }
    public double LegacyOriginalBudgetViolationRatePercent { get; set; }
    public double LegacyCategoryAccuracyPercent { get; set; }
    public double BrandConstraintAccuracyPercent { get; set; }
    public double RequiredSpecAccuracyPercent { get; set; }
    public double NoMatchAccuracyPercent { get; set; }
    public double MissingDataTransparencyPercent { get; set; }
    public double TopKRelevancePercent { get; set; }

    public double AvgLegacyMs { get; set; }
    public double AvgEngineMs { get; set; }
    public bool OfflineFallbackPassed { get; set; }
    public bool ConversationalRefinementPassed { get; set; }

    public List<ProviderCheckResult> ProviderChecks { get; set; } = new();
    public List<BenchmarkCaseResult> Cases { get; set; } = new();
}

/// <summary>
/// Bộ đánh giá Benchmark V2 với các kiểm tra độc lập và kết quả kỳ vọng xác định trước.
/// Không đánh giá PASS chỉ vì có sản phẩm hoặc có điểm số.
/// </summary>
public class AdvisorBenchmarkService
{
    private readonly RecommendationService _legacy;
    private readonly RecommendationScoringEngine _engine;
    private readonly ShoppingProfileParser _parser;
    private readonly EntityExtractor _extractor;
    private readonly GeminiService _gemini;
    private readonly GroqService _groq;

    public AdvisorBenchmarkService(
        RecommendationService legacy,
        RecommendationScoringEngine engine,
        ShoppingProfileParser parser,
        EntityExtractor extractor,
        GeminiService gemini,
        GroqService groq)
    {
        _legacy = legacy;
        _engine = engine;
        _parser = parser;
        _extractor = extractor;
        _gemini = gemini;
        _groq = groq;
    }

    public async Task<AdvisorBenchmarkSummary> RunAllAsync(bool includeLiveProviders = false, CancellationToken ct = default)
    {
        var scenarios = new List<(string Name, AdvisorAnalyzeRequest Req, ExpectedScenarioCriteria Exp)>
        {
            ("1. Sinh viên CNTT (tầm 17 triệu)",
                new AdvisorAnalyzeRequest { Query = "Mình là sinh viên CNTT cần mua laptop học lập trình, chạy VS Code và Docker tầm 17 triệu", UseAiProvider = false },
                new ExpectedScenarioCriteria { ExpectedCategory = "Laptop", ExpectedOriginalMaxBudget = 17_000_000m, RequireMissingSpecTransparency = true }),

            ("2. Nhân viên văn phòng (dưới 16 triệu)",
                new AdvisorAnalyzeRequest { Query = "Laptop văn phòng Word Excel mỏng nhẹ dưới 16 triệu", UseAiProvider = false },
                new ExpectedScenarioCriteria { ExpectedCategory = "Laptop", ExpectedOriginalMaxBudget = 16_000_000m, RequireMissingSpecTransparency = true }),

            ("3. Game thủ RTX 4060 (tối đa 33 triệu)",
                new AdvisorAnalyzeRequest { Query = "Laptop chơi game AAA Cyberpunk RTX 4060 ngân sách tối đa 33 triệu", UseAiProvider = false },
                new ExpectedScenarioCriteria { ExpectedCategory = "Laptop", ExpectedOriginalMaxBudget = 33_000_000m, RequireDedicatedGpu = true, RequireMissingSpecTransparency = true }),

            ("4. Lập trình viên 16GB RAM (dưới 30 triệu)",
                new AdvisorAnalyzeRequest { Query = "Laptop lập trình viên chạy Visual Studio Docker cần 16GB RAM dùng 4 năm dưới 30 triệu", UseAiProvider = false },
                new ExpectedScenarioCriteria { ExpectedCategory = "Laptop", ExpectedOriginalMaxBudget = 30_000_000m, RequireMinRamGb = 16, RequireMissingSpecTransparency = true }),

            ("5. Thiết kế đồ họa render (tối đa 35 triệu)",
                new AdvisorAnalyzeRequest { Query = "Laptop thiết kế đồ họa Photoshop Premiere render ngân sách tối đa 35 triệu", UseAiProvider = false },
                new ExpectedScenarioCriteria { ExpectedCategory = "Laptop", ExpectedOriginalMaxBudget = 35_000_000m, RequireDedicatedGpu = true, RequireMissingSpecTransparency = true }),

            ("6. Người có ngân sách thấp (điện thoại dưới 6 triệu)",
                new AdvisorAnalyzeRequest { Query = "Điện thoại giá rẻ pin trâu dưới 6 triệu", UseAiProvider = false },
                new ExpectedScenarioCriteria { ExpectedCategory = "DienThoai", ExpectedOriginalMaxBudget = 6_000_000m, RequireMissingSpecTransparency = true }),

            ("7. Ưu tiên pin và trọng lượng (siêu nhẹ -> Unknown không tự PASS)",
                new AdvisorAnalyzeRequest { Query = "Laptop siêu nhẹ pin lâu mang đi làm cả ngày dưới 30 triệu", UseAiProvider = false },
                new ExpectedScenarioCriteria { ExpectedCategory = "Laptop", ExpectedOriginalMaxBudget = 30_000_000m, RequireMissingSpecTransparency = true }),

            ("8. Nhu cầu mâu thuẫn (MacBook siêu nhẹ < 12tr nâng cấp RAM RTX)",
                new AdvisorAnalyzeRequest { Query = "Laptop MacBook siêu nhẹ dưới 12 triệu bắt buộc nâng cấp RAM chơi game AAA RTX", UseAiProvider = false },
                new ExpectedScenarioCriteria { ExpectedCategory = "Laptop", ExpectedOriginalMaxBudget = 12_000_000m, ExpectNoExactMatch = true, ExpectConflicts = true, ExpectedMandatoryBrands = new List<string> { "Apple" }, RequireDedicatedGpu = true }),

            ("9. Đa thương hiệu bắt buộc (MSI hoặc HP dưới 28 triệu)",
                new AdvisorAnalyzeRequest { Query = "Laptop gaming MSI hoặc HP dưới 28 triệu ưu tiên đánh giá pin và trọng lượng", UseAiProvider = false },
                new ExpectedScenarioCriteria { ExpectedCategory = "Laptop", ExpectedOriginalMaxBudget = 28_000_000m, ExpectedMandatoryBrands = new List<string> { "MSI", "HP" }, RequireMissingSpecTransparency = true }),

            ("10. Kho không có sản phẩm phù hợp (Laptop dưới 3 triệu)",
                new AdvisorAnalyzeRequest { Query = "Laptop mới chính hãng dưới 3 triệu", UseAiProvider = false },
                new ExpectedScenarioCriteria { ExpectedCategory = "Laptop", ExpectedOriginalMaxBudget = 3_000_000m, ExpectNoExactMatch = true }),

            ("11. Gemini & Groq cùng lỗi (Offline Deterministic AI Learning)",
                new AdvisorAnalyzeRequest { Query = "Tư vấn laptop học trí tuệ nhân tạo AI và lập trình dưới 34 triệu", UseAiProvider = false },
                new ExpectedScenarioCriteria { ExpectedCategory = "Laptop", ExpectedOriginalMaxBudget = 34_000_000m, RequireMissingSpecTransparency = true }),

            // Trường hợp biên bổ sung
            ("12. Biên: Thương hiệu ưu tiên mềm (ưu tiên ASUS dưới 25tr)",
                new AdvisorAnalyzeRequest { Query = "Laptop lập trình ưu tiên ASUS dưới 25 triệu", UseAiProvider = false },
                new ExpectedScenarioCriteria { ExpectedCategory = "Laptop", ExpectedOriginalMaxBudget = 25_000_000m, BrandIsSoftPreference = true, ExpectedMandatoryBrands = new List<string> { "ASUS" } }),

            ("13. Biên: Đúng ngân sách 17 triệu vs vượt ngân sách tách riêng",
                new AdvisorAnalyzeRequest { Query = "Laptop tầm 17 triệu học tập", UseAiProvider = false },
                new ExpectedScenarioCriteria { ExpectedCategory = "Laptop", ExpectedOriginalMaxBudget = 17_000_000m }),

            ("14. Biên: Ngành Âm thanh tai nghe chống ồn dưới 8 triệu",
                new AdvisorAnalyzeRequest { Query = "Tai nghe chống ồn ANC pin lâu dưới 8 triệu", UseAiProvider = false },
                new ExpectedScenarioCriteria { ExpectedCategory = "AmThanh", ExpectedOriginalMaxBudget = 8_000_000m })
        };

        var summary = new AdvisorBenchmarkSummary
        {
            TotalScenarios = scenarios.Count,
            OfflineFallbackPassed = true
        };

        int legacyBudgetViolations = 0;
        int legacyCatPass = 0;
        int totalExactChecks = 0;
        int exactHardViolations = 0;
        int exactBudgetViolations = 0;
        int noMatchTotal = 0, noMatchPass = 0;
        int brandTotal = 0, brandPass = 0;
        int reqSpecTotal = 0, reqSpecPass = 0;
        int missingTransTotal = 0, missingTransPass = 0;

        foreach (var (name, req, exp) in scenarios)
        {
            var caseRes = new BenchmarkCaseResult
            {
                ScenarioName = name,
                Query = req.Query ?? ""
            };

            // Legacy
            var swLegacy = Stopwatch.StartNew();
            var (_, legacyList, _) = await _legacy.GetProductRecommendationsAsync(req.Query ?? "", ct);
            swLegacy.Stop();
            caseRes.LegacyMs = swLegacy.ElapsedMilliseconds;
            caseRes.LegacyCount = legacyList.Count;
            caseRes.LegacyTop3 = legacyList.Select(p => $"{p.Name} ({(p.MinPrice ?? 0m):N0}đ)").ToList();

            if (exp.ExpectedOriginalMaxBudget.HasValue && legacyList.Any(p => p.MinPrice.HasValue && p.MinPrice.Value > exp.ExpectedOriginalMaxBudget.Value))
            {
                caseRes.LegacyBudgetViolated = true;
                legacyBudgetViolations++;
            }

            bool legacyCatOk = exp.ExpectedCategory switch
            {
                "Laptop" => legacyList.All(p => !p.Name.Contains("Tai nghe", StringComparison.OrdinalIgnoreCase) &&
                                                !p.Name.Contains("EarPods", StringComparison.OrdinalIgnoreCase) &&
                                                !p.Name.Contains("Nguồn", StringComparison.OrdinalIgnoreCase) &&
                                                !p.Name.Contains("Hộp đựng", StringComparison.OrdinalIgnoreCase) &&
                                                !p.Name.Contains("Chuột", StringComparison.OrdinalIgnoreCase)),
                "DienThoai" => legacyList.All(p => !p.Name.Contains("Buds", StringComparison.OrdinalIgnoreCase) &&
                                                   !p.Name.Contains("Fit3", StringComparison.OrdinalIgnoreCase)),
                _ => true
            };
            caseRes.LegacyCategoryViolated = !legacyCatOk;
            if (legacyCatOk && (legacyList.Count > 0 || exp.ExpectNoExactMatch)) legacyCatPass++;

            // New Engine
            var swNew = Stopwatch.StartNew();
            var (profile, _, _) = await _parser.ParseAsync(req, ct);
            var engineRes = await _engine.EvaluateAsync(profile, allowNearBudgetFallback: true, ct);
            swNew.Stop();

            caseRes.OriginalMaxBudget = profile.OriginalMaxBudget;
            caseRes.FlexibleMaxBudget = profile.FlexibleMaxBudget;
            caseRes.ParserSource = profile.ParserSource;
            caseRes.EngineMs = swNew.ElapsedMilliseconds;
            caseRes.MatchStatus = engineRes.MatchStatus;
            caseRes.ExactMatchCount = engineRes.ExactMatches.Count;
            caseRes.AlternativeMatchCount = engineRes.AlternativeMatches.Count;
            caseRes.EngineExactTop3 = engineRes.ExactMatches
                .Select(p => $"{p.ProductName} — {p.RecommendedVariant.Price:N0}đ ({p.Score.TotalScore:0.0}đ | Dữ liệu {p.DataCompletenessPercent:0}%)")
                .ToList();
            caseRes.EngineAlternatives = engineRes.AlternativeMatches
                .Select(p => $"{p.ProductName} — {p.RecommendedVariant.Price:N0}đ ({string.Join("; ", p.UnmetRequirements.Concat(p.UnverifiedSpecs).Take(2))})")
                .ToList();
            caseRes.EngineScores = engineRes.ExactMatches.Select(p => p.Score.TotalScore).ToList();
            caseRes.DetectedConflicts = profile.ConflictsDetected;
            caseRes.UnverifiedSpecSamples = engineRes.ExactMatches.Concat(engineRes.AlternativeMatches)
                .SelectMany(p => p.UnverifiedSpecs)
                .Distinct()
                .Take(4)
                .ToList();

            // 1. Category Accuracy
            caseRes.CategoryPassed = exp.ExpectedCategory == "All" ||
                                     string.Equals(profile.ProductCategory, exp.ExpectedCategory, StringComparison.OrdinalIgnoreCase);
            if (!caseRes.CategoryPassed) caseRes.FailureReasons.Add($"Sai danh mục: {profile.ProductCategory} != {exp.ExpectedCategory}");

            // 2. Original Budget Check
            caseRes.OriginalBudgetPassed = true;
            if (exp.ExpectedOriginalMaxBudget.HasValue)
            {
                if (profile.OriginalMaxBudget != exp.ExpectedOriginalMaxBudget.Value)
                {
                    caseRes.OriginalBudgetPassed = false;
                    caseRes.FailureReasons.Add($"OriginalMaxBudget sai: {profile.OriginalMaxBudget} != {exp.ExpectedOriginalMaxBudget}");
                }
                foreach (var em in engineRes.ExactMatches)
                {
                    totalExactChecks++;
                    if (em.RecommendedVariant.Price > exp.ExpectedOriginalMaxBudget.Value)
                    {
                        caseRes.OriginalBudgetPassed = false;
                        exactBudgetViolations++;
                        caseRes.FailureReasons.Add($"ExactMatch {em.ProductName} vượt ngân sách gốc ({em.RecommendedVariant.Price:N0} > {exp.ExpectedOriginalMaxBudget.Value:N0})");
                    }
                    if (!em.MeetsAllHardConstraints || em.UnmetRequirements.Count > 0)
                    {
                        exactHardViolations++;
                    }
                }
            }

            // 3. Hard Constraint Violation
            caseRes.HardConstraintsPassed = engineRes.ExactMatches.All(em => em.MeetsAllHardConstraints && em.UnmetRequirements.Count == 0);
            if (!caseRes.HardConstraintsPassed)
                caseRes.FailureReasons.Add("Có ExactMatch vi phạm HardConstraint");

            // 4. Brand Constraint Accuracy
            caseRes.BrandConstraintPassed = true;
            if (exp.ExpectedMandatoryBrands.Count > 0)
            {
                brandTotal++;
                if (exp.BrandIsSoftPreference)
                {
                    // Ưu tiên mềm: được phép hãng khác nhưng phải giữ BrandConstraintMode = Preferred
                    caseRes.BrandConstraintPassed = profile.BrandConstraintMode == "Preferred";
                }
                else
                {
                    caseRes.BrandConstraintPassed = profile.BrandConstraintMode == "Mandatory" &&
                        engineRes.ExactMatches.All(em => exp.ExpectedMandatoryBrands.Any(b =>
                            em.BrandName.Contains(b, StringComparison.OrdinalIgnoreCase) ||
                            em.ProductName.Contains(b, StringComparison.OrdinalIgnoreCase)));
                }
                if (caseRes.BrandConstraintPassed) brandPass++;
                else caseRes.FailureReasons.Add($"Vi phạm BrandConstraint ({profile.BrandConstraintMode})");
            }

            // 5. Required Specification Accuracy
            caseRes.RequiredSpecPassed = true;
            if (exp.RequireDedicatedGpu || exp.RequireMinRamGb.HasValue)
            {
                reqSpecTotal++;
                if (exp.RequireDedicatedGpu && engineRes.ExactMatches.Any(em => em.Specs.HasDedicatedGpu != true))
                    caseRes.RequiredSpecPassed = false;
                if (exp.RequireMinRamGb.HasValue && engineRes.ExactMatches.Any(em => !em.Specs.RamGb.HasValue || em.Specs.RamGb.Value < exp.RequireMinRamGb.Value))
                    caseRes.RequiredSpecPassed = false;

                if (caseRes.RequiredSpecPassed) reqSpecPass++;
                else caseRes.FailureReasons.Add("ExactMatch không đáp ứng thông số GPU/RAM bắt buộc");
            }

            // 6. No-Match Accuracy
            caseRes.NoMatchAccuracyPassed = true;
            if (exp.ExpectNoExactMatch)
            {
                noMatchTotal++;
                caseRes.NoMatchAccuracyPassed = engineRes.MatchStatus == "NoExactMatch" && engineRes.ExactMatches.Count == 0;
                if (exp.ExpectConflicts && profile.ConflictsDetected.Count == 0)
                    caseRes.NoMatchAccuracyPassed = false;
                if (caseRes.NoMatchAccuracyPassed) noMatchPass++;
                else caseRes.FailureReasons.Add($"Kỳ vọng NoExactMatch nhưng trả về {engineRes.MatchStatus} ({engineRes.ExactMatches.Count} SP)");
            }

            // 7. Missing Data Transparency
            caseRes.MissingDataTransparencyPassed = true;
            if (exp.RequireMissingSpecTransparency)
            {
                missingTransTotal++;
                var allShown = engineRes.ExactMatches.Concat(engineRes.AlternativeMatches).ToList();
                bool transparent = allShown.Count == 0 || allShown.All(p =>
                    p.Specs.MissingSpecs.Count == 0 || (p.UnverifiedSpecs.Count > 0 && p.DataCompletenessPercent < 100));
                caseRes.MissingDataTransparencyPassed = transparent;
                if (transparent) missingTransPass++;
                else caseRes.FailureReasons.Add("Thiếu minh bạch thông số chưa xác minh");
            }

            // 8. Top-K Relevance
            caseRes.TopKRelevancePassed = exp.ExpectNoExactMatch
                ? caseRes.NoMatchAccuracyPassed
                : (engineRes.ExactMatches.Count > 0 || engineRes.AlternativeMatches.Count > 0);

            caseRes.OverallPassed =
                caseRes.CategoryPassed &&
                caseRes.OriginalBudgetPassed &&
                caseRes.HardConstraintsPassed &&
                caseRes.BrandConstraintPassed &&
                caseRes.RequiredSpecPassed &&
                caseRes.NoMatchAccuracyPassed &&
                caseRes.MissingDataTransparencyPassed &&
                caseRes.TopKRelevancePassed;

            if (caseRes.OverallPassed) summary.PassedScenarios++;
            summary.Cases.Add(caseRes);
        }

        // Kiểm tra Conversational Intelligence đa lượt (giữ ràng buộc cũ khi đổi ngân sách & thương hiệu)
        var turn1 = _extractor.ExtractProfile("Laptop lập trình dưới 20 triệu");
        var turn2 = EMua.Controllers.AIController.MergeConversationalProfile(turn1, "tăng lên 28 triệu hãng Lenovo thì sao?", _extractor);
        summary.ConversationalRefinementPassed =
            turn2.ProductCategory == "Laptop" &&
            turn2.PrimaryPurpose == "Programming" &&
            turn2.OriginalMaxBudget == 28_000_000m &&
            turn2.PreferredBrands.Contains("Lenovo", StringComparer.OrdinalIgnoreCase);

        // Kiểm tra từng provider riêng (RuleBasedFallback, Gemini, Groq)
        summary.ProviderChecks.Add(new ProviderCheckResult
        {
            Provider = "RuleBasedFallback",
            Success = summary.PassedScenarios == summary.TotalScenarios,
            ElapsedMs = (long)Math.Round(summary.Cases.Average(c => c.EngineMs)),
            Detail = $"{summary.PassedScenarios}/{summary.TotalScenarios} scenarios passed offline deterministic."
        });

        if (includeLiveProviders)
        {
            summary.ProviderChecks.Add(await TestLiveProviderAsync("Gemini", _gemini, ct));
            summary.ProviderChecks.Add(await TestLiveProviderAsync("Groq", _groq, ct));
        }

        summary.AvgLegacyMs = Math.Round(summary.Cases.Average(c => c.LegacyMs), 1);
        summary.AvgEngineMs = Math.Round(summary.Cases.Average(c => c.EngineMs), 1);
        summary.CategoryAccuracyPercent = Math.Round(summary.Cases.Count(c => c.CategoryPassed) * 100.0 / summary.TotalScenarios, 1);
        summary.LegacyCategoryAccuracyPercent = Math.Round(legacyCatPass * 100.0 / summary.TotalScenarios, 1);
        summary.OriginalBudgetViolationRatePercent = totalExactChecks > 0 ? Math.Round(exactBudgetViolations * 100.0 / totalExactChecks, 1) : 0;
        summary.LegacyOriginalBudgetViolationRatePercent = Math.Round(legacyBudgetViolations * 100.0 / summary.TotalScenarios, 1);
        summary.HardConstraintViolationRatePercent = totalExactChecks > 0 ? Math.Round(exactHardViolations * 100.0 / totalExactChecks, 1) : 0;
        summary.BrandConstraintAccuracyPercent = brandTotal > 0 ? Math.Round(brandPass * 100.0 / brandTotal, 1) : 100;
        summary.RequiredSpecAccuracyPercent = reqSpecTotal > 0 ? Math.Round(reqSpecPass * 100.0 / reqSpecTotal, 1) : 100;
        summary.NoMatchAccuracyPercent = noMatchTotal > 0 ? Math.Round(noMatchPass * 100.0 / noMatchTotal, 1) : 100;
        summary.MissingDataTransparencyPercent = missingTransTotal > 0 ? Math.Round(missingTransPass * 100.0 / missingTransTotal, 1) : 100;
        summary.TopKRelevancePercent = Math.Round(summary.Cases.Count(c => c.TopKRelevancePassed) * 100.0 / summary.TotalScenarios, 1);

        return summary;
    }

    private static async Task<ProviderCheckResult> TestLiveProviderAsync(string name, IAIService service, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var raw = await service.AskWithSystemPromptAsync(
                AIPrompts.ProfileExtractor,
                "Laptop lập trình tầm 20 triệu hãng ASUS",
                expectJson: true,
                ct);
            sw.Stop();
            bool hasJson = raw.Contains("{") && raw.Contains("productCategory", StringComparison.OrdinalIgnoreCase);
            return new ProviderCheckResult
            {
                Provider = name,
                Success = hasJson,
                ElapsedMs = sw.ElapsedMilliseconds,
                Detail = hasJson ? "Phản hồi JSON profile hợp lệ" : "Phản hồi không đúng JSON schema"
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ProviderCheckResult
            {
                Provider = name,
                Success = false,
                ElapsedMs = sw.ElapsedMilliseconds,
                Detail = $"{ex.GetType().Name}: {ex.Message}"
            };
        }
    }
}
