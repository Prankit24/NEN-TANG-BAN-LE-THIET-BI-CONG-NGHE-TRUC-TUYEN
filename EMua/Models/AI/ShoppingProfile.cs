using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace EMua.Models.AI;

public enum ConstraintStatus
{
    Satisfied,
    Violated,
    Unknown
}

public class ConstraintRule
{
    public string Type { get; set; } = string.Empty; // Category | Budget | Brand | CPU | GPU | RAM | SSD | Weight | Upgradeability | Stock | Visibility
    public string Label { get; set; } = string.Empty;
    public string ExpectedValue { get; set; } = string.Empty;
    public bool IsMandatory { get; set; }
}

public class ShoppingProfile
{
    public string ProductCategory { get; set; } = "All"; // Laptop | DienThoai | Tablet | AmThanh | Gaming | PhuKien | ManHinh | All
    public decimal? MinBudget { get; set; }
    public decimal? MaxBudget { get; set; }
    public decimal? TargetBudget { get; set; }
    public decimal? OriginalMaxBudget { get; set; }
    public decimal? FlexibleMaxBudget { get; set; }

    public string PrimaryPurpose { get; set; } = "General"; // Office | ITStudent | Programming | Gaming | GraphicDesign | AI_Data | Photography | AudioEntertainment | General
    public string? SecondaryPurpose { get; set; }

    public List<string> SoftwareNeeds { get; set; } = new();
    public List<string> GameNeeds { get; set; } = new();
    public List<string> PreferredBrands { get; set; } = new();
    public string BrandConstraintMode { get; set; } = "None"; // None | Mandatory | Preferred

    public string PerformanceRequirement { get; set; } = "Medium"; // Basic | Medium | High | Extreme
    public string BatteryRequirement { get; set; } = "Medium";     // Low | Medium | High
    public string WeightRequirement { get; set; } = "Any";         // Any | Light | UltraLight
    public string UpgradeabilityNeed { get; set; } = "NiceToHave"; // None | NiceToHave | Required
    public int? ExpectedLifespanYears { get; set; }

    public int? MinRamGb { get; set; }
    public int? MinSsdGb { get; set; }
    public bool RequiresDedicatedGpu { get; set; }
    public string? RequiredGpuKeyword { get; set; }
    public string? RequiredCpuKeyword { get; set; }
    public double? MaxWeightKg { get; set; }

    public List<ConstraintRule> MandatoryConstraints { get; set; } = new();
    public List<ConstraintRule> SoftPreferences { get; set; } = new();

    public List<string> MustHaveConstraints { get; set; } = new();
    public List<string> FlexiblePreferences { get; set; } = new();

    public string? RawQuery { get; set; }
    public string ParserSource { get; set; } = "RuleBasedFallback"; // Gemini | Groq | RuleBasedFallback | StructuredForm
    public List<string> ClarificationQuestions { get; set; } = new();
    public List<string> ConflictsDetected { get; set; } = new();
}

public class AdvisorAnalyzeRequest
{
    public string? Query { get; set; }
    public string? Category { get; set; }
    public decimal? MinBudget { get; set; }
    public decimal? MaxBudget { get; set; }
    public string? PrimaryPurpose { get; set; }
    public string? SecondaryPurpose { get; set; }
    public List<string>? SoftwareNeeds { get; set; }
    public List<string>? GameNeeds { get; set; }
    public List<string>? PreferredBrands { get; set; }
    public string? PerformanceRequirement { get; set; }
    public string? BatteryRequirement { get; set; }
    public string? WeightRequirement { get; set; }
    public string? UpgradeabilityNeed { get; set; }
    public int? ExpectedLifespanYears { get; set; }
    public List<string>? MustHaveConstraints { get; set; }
    public bool UseAiProvider { get; set; } = true;
    public bool AllowNearBudgetFallback { get; set; } = false;
}

public class ParsedProductSpecs
{
    public string? CpuModel { get; set; }
    public double? CpuScore { get; set; }
    public string? GpuModel { get; set; }
    public bool? HasDedicatedGpu { get; set; }
    public double? GpuScore { get; set; }
    public int? RamGb { get; set; }
    public int? MaxAvailableRamGb { get; set; }
    public int? SsdGb { get; set; }
    public int? MaxAvailableSsdGb { get; set; }
    public string? ScreenInfo { get; set; }
    public double? ScreenInches { get; set; }
    public int? RefreshRateHz { get; set; }
    public string? BatteryText { get; set; }
    public double? BatteryWh { get; set; }
    public double? BatteryHours { get; set; }
    public int? BatteryMah { get; set; }
    public string? WeightText { get; set; }
    public double? WeightKg { get; set; }
    public string? CameraText { get; set; }
    public string? UpgradeabilityText { get; set; }
    public bool? IsUpgradeableVerified { get; set; }
    public int VerifiedSpecsCount { get; set; }
    public int TotalExpectedSpecsCount { get; set; }
    public double DataCompletenessPercent { get; set; }
    public string DataCompletenessLabel { get; set; } = string.Empty;
    public List<string> MissingSpecs { get; set; } = new();
}

public class ScoreCriterionDetail
{
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public double RawScore { get; set; }
    public double Weight { get; set; }
    public double WeightedScore { get; set; }
    public string Explanation { get; set; } = string.Empty;
    public bool HasMissingData { get; set; }
}

public class ScoreBreakdown
{
    public double TotalScore { get; set; }
    public string FormulaSummary { get; set; } = string.Empty;
    public List<ScoreCriterionDetail> Criteria { get; set; } = new();
}

public class RecommendedVariantDto
{
    public int VariantId { get; set; }
    public string Label { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public int Stock { get; set; }
    public string? ImageUrl { get; set; }
}

public class ScoredProductResult
{
    public int ProductId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public string BrandName { get; set; } = string.Empty;
    public string? Warranty { get; set; }
    public string? ImageUrl { get; set; }
    public string DetailUrl { get; set; } = string.Empty;

    public int TotalStock { get; set; }
    public decimal MinPrice { get; set; }
    public RecommendedVariantDto RecommendedVariant { get; set; } = new();
    public List<RecommendedVariantDto> AvailableVariants { get; set; } = new();

    public double AverageRating { get; set; }
    public int ReviewCount { get; set; }

    public ParsedProductSpecs Specs { get; set; } = new();
    public ScoreBreakdown Score { get; set; } = new();

    public int Rank { get; set; }
    public double DataCompletenessPercent { get; set; }
    public string DataCompletenessLabel { get; set; } = string.Empty;
    public List<string> MetRequirements { get; set; } = new();
    public List<string> UnmetRequirements { get; set; } = new();
    public List<string> UnverifiedSpecs { get; set; } = new();
    public decimal? BudgetExcessAmount { get; set; }
    public string ScoreExplanationNote { get; set; } = "Điểm phù hợp được tính tất định từ trọng số tiêu chí và dữ liệu kho thực tế, không phải xác suất của AI.";

    public List<string> Reasons { get; set; } = new();
    public List<string> Strengths { get; set; } = new();
    public List<string> Weaknesses { get; set; } = new();
    public List<string> Considerations { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public bool MeetsAllHardConstraints { get; set; } = true;
}

public class RecommendedConfigDto
{
    public string SummaryTitle { get; set; } = string.Empty;
    public string CpuTarget { get; set; } = string.Empty;
    public string RamTarget { get; set; } = string.Empty;
    public string StorageTarget { get; set; } = string.Empty;
    public string GpuTarget { get; set; } = string.Empty;
    public string DisplayBatteryTarget { get; set; } = string.Empty;
    public List<string> PriorityNotes { get; set; } = new();
}

public class SmartAdvisorResponse
{
    public bool Success { get; set; } = true;
    public bool IsBlockedBySecurity { get; set; }
    public string? SecurityWarning { get; set; }
    public string MatchStatus { get; set; } = "ExactMatch"; // ExactMatch | NoExactMatch | Blocked

    public ShoppingProfile Profile { get; set; } = new();
    public RecommendedConfigDto RecommendedConfig { get; set; } = new();

    public List<ScoredProductResult> ExactMatches { get; set; } = new();
    public List<ScoredProductResult> AlternativeMatches { get; set; } = new();

    public List<ScoredProductResult> TopProducts
    {
        get => ExactMatches;
        set => ExactMatches = value ?? new List<ScoredProductResult>();
    }

    public List<ScoredProductResult> NearBudgetAlternatives
    {
        get => AlternativeMatches;
        set => AlternativeMatches = value ?? new List<ScoredProductResult>();
    }

    public int CandidateEvaluatedCount { get; set; }
    public decimal? LowestCategoryPrice { get; set; }

    public string ExecutiveSummary { get; set; } = string.Empty;
    public string AiNarrationProvider { get; set; } = "DeterministicEngine";
    public long ElapsedMs { get; set; }
}

public class CompareRequest
{
    public List<int> ProductIds { get; set; } = new();
    public AdvisorAnalyzeRequest? ProfileContext { get; set; }
}

public class ComparisonDifferenceHighlight
{
    public string Attribute { get; set; } = string.Empty;
    public string WinnerProductName { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
}

public class PurposeVerdictDto
{
    public string PurposeLabel { get; set; } = string.Empty;
    public int RecommendedProductId { get; set; }
    public string RecommendedProductName { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
}

public class ComparisonResult
{
    public bool Success { get; set; } = true;
    public string? Message { get; set; }
    public List<ScoredProductResult> Products { get; set; } = new();
    public List<ComparisonDifferenceHighlight> KeyDifferences { get; set; } = new();
    public List<PurposeVerdictDto> PurposeVerdicts { get; set; } = new();
    public string CheapestVsBestExplanation { get; set; } = string.Empty;
}

public class BundleRequest
{
    public decimal MaxTotalBudget { get; set; }
    public string PrimaryPurpose { get; set; } = "ITStudent";
    public bool IncludeLaptop { get; set; } = true;
    public bool IncludeMonitor { get; set; } = false;
    public bool IncludeMouse { get; set; } = true;
    public bool IncludeKeyboard { get; set; } = true;
    public bool IncludeAudio { get; set; } = true;
    public bool IncludeAccessory { get; set; } = true;
}

public class BundleItemDto
{
    public string SlotName { get; set; } = string.Empty;
    public int ProductId { get; set; }
    public int VariantId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string VariantLabel { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public int Stock { get; set; }
    public string? ImageUrl { get; set; }
    public string DetailUrl { get; set; } = string.Empty;
    public double FitScore { get; set; }
    public string CompatibilityNote { get; set; } = string.Empty;
    public bool CompatibilityVerified { get; set; }
}

public class BundleResponse
{
    public bool Success { get; set; } = true;
    public string? Message { get; set; }
    public decimal BudgetLimit { get; set; }
    public decimal TotalPrice { get; set; }
    public decimal RemainingBudget { get; set; }
    public double TotalOptimizationScore { get; set; }
    public List<BundleItemDto> Items { get; set; } = new();
    public List<string> CompatibilityChecks { get; set; } = new();
    public List<string> MissingSlots { get; set; } = new();
}

public class ReviewAspectStat
{
    public string Aspect { get; set; } = string.Empty;
    public int PositiveCount { get; set; }
    public int NegativeCount { get; set; }
    public int MentionCount { get; set; }
}

public class ReviewIntelligenceSummary
{
    public int ProductId { get; set; }
    public bool HasSufficientData { get; set; }
    public int TotalVerifiedReviews { get; set; }
    public double AverageRating { get; set; }
    public string StatusMessage { get; set; } = string.Empty;
    public List<string> TopStrengths { get; set; } = new();
    public List<string> TopWeaknesses { get; set; } = new();
    public List<ReviewAspectStat> Aspects { get; set; } = new();
    public DateTime CachedAtUtc { get; set; }
}
