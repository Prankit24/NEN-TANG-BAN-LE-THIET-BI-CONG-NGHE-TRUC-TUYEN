using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using EMua.Models.AI;
using Microsoft.Extensions.Logging;

namespace EMua.Services.AI;

/// <summary>
/// Chuyển nhu cầu ngôn ngữ tự nhiên + form cấu trúc thành ShoppingProfile chuẩn hóa, đã kiểm tra hợp lệ phía server.
/// Luôn có bộ phân tích dự phòng nội bộ khi Gemini và Groq lỗi hoặc hết quota.
/// </summary>
public class ShoppingProfileParser
{
    private static readonly HashSet<string> ValidCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "Laptop", "DienThoai", "Tablet", "AmThanh", "Gaming", "PhuKien", "ManHinh", "All"
    };

    private static readonly HashSet<string> ValidPurposes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Office", "ITStudent", "Programming", "Gaming", "GraphicDesign", "AI_Data", "Photography", "AudioEntertainment", "General"
    };

    private static readonly HashSet<string> ValidPerf = new(StringComparer.OrdinalIgnoreCase) { "Basic", "Medium", "High", "Extreme" };
    private static readonly HashSet<string> ValidBattery = new(StringComparer.OrdinalIgnoreCase) { "Low", "Medium", "High" };
    private static readonly HashSet<string> ValidWeight = new(StringComparer.OrdinalIgnoreCase) { "Any", "Light", "UltraLight" };
    private static readonly HashSet<string> ValidUpgrade = new(StringComparer.OrdinalIgnoreCase) { "None", "NiceToHave", "Required" };

    private readonly AIServiceOrchestrator _aiOrchestrator;
    private readonly EntityExtractor _entityExtractor;
    private readonly ILogger<ShoppingProfileParser> _logger;

    public ShoppingProfileParser(
        AIServiceOrchestrator aiOrchestrator,
        EntityExtractor entityExtractor,
        ILogger<ShoppingProfileParser> logger)
    {
        _aiOrchestrator = aiOrchestrator;
        _entityExtractor = entityExtractor;
        _logger = logger;
    }

    public async Task<(ShoppingProfile Profile, bool IsBlocked, string? SecurityWarning)> ParseAsync(
        AdvisorAnalyzeRequest request,
        CancellationToken cancellationToken = default)
    {
        var (isSafe, sanitizedQuery, rejectionReason) = PromptSecurityGuard.ValidateAndSanitize(request.Query);
        if (!isSafe)
        {
            return (new ShoppingProfile(), true, rejectionReason);
        }

        // Bắt đầu từ rule-based làm nền tảng an toàn
        var fallbackProfile = _entityExtractor.ExtractProfile(sanitizedQuery);
        ShoppingProfile profile = fallbackProfile;

        // Nếu có mô tả tự nhiên và bật AI: thử trích xuất JSON có cấu trúc qua Gemini -> Groq
        if (request.UseAiProvider && !string.IsNullOrWhiteSpace(sanitizedQuery))
        {
            try
            {
                var rawJson = await _aiOrchestrator.AskWithSystemPromptAsync(
                    AIPrompts.ProfileExtractor,
                    sanitizedQuery,
                    expectJson: true,
                    cancellationToken);

                var parsedAi = TryDeserializeAndValidateJson(rawJson, sanitizedQuery, _aiOrchestrator.LastUsedProvider);
                if (parsedAi != null)
                {
                    // Bảo toàn phân tích ngân sách gốc và đa thương hiệu từ rule-based nếu AI bị sót
                    if (!parsedAi.OriginalMaxBudget.HasValue && !parsedAi.MinBudget.HasValue)
                    {
                        parsedAi.MinBudget = fallbackProfile.MinBudget;
                        parsedAi.TargetBudget = fallbackProfile.TargetBudget;
                        parsedAi.OriginalMaxBudget = fallbackProfile.OriginalMaxBudget;
                        parsedAi.MaxBudget = fallbackProfile.MaxBudget;
                        parsedAi.FlexibleMaxBudget = fallbackProfile.FlexibleMaxBudget;
                    }
                    else if (fallbackProfile.OriginalMaxBudget.HasValue && parsedAi.OriginalMaxBudget.HasValue &&
                             parsedAi.OriginalMaxBudget > fallbackProfile.OriginalMaxBudget * 1.05m)
                    {
                        // Chống AI tự ý phình ngân sách gốc
                        parsedAi.OriginalMaxBudget = fallbackProfile.OriginalMaxBudget;
                        parsedAi.MaxBudget = fallbackProfile.OriginalMaxBudget;
                        parsedAi.TargetBudget = fallbackProfile.TargetBudget;
                        parsedAi.FlexibleMaxBudget = fallbackProfile.FlexibleMaxBudget;
                    }

                    if (parsedAi.ProductCategory == "All" && fallbackProfile.ProductCategory != "All")
                        parsedAi.ProductCategory = fallbackProfile.ProductCategory;

                    if (parsedAi.PreferredBrands.Count < fallbackProfile.PreferredBrands.Count)
                    {
                        parsedAi.PreferredBrands = fallbackProfile.PreferredBrands;
                        parsedAi.BrandConstraintMode = fallbackProfile.BrandConstraintMode;
                    }

                    // Tái dựng danh sách MandatoryConstraints & SoftPreferences chuẩn hóa từ profile + câu gốc
                    EntityExtractor.BuildConstraintsAndPreferences(sanitizedQuery.ToLowerInvariant(), parsedAi);
                    profile = parsedAi;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "SmartAdvisor Parser: AI API không phản hồi, chuyển sang RuleBasedFallback.");
                profile = fallbackProfile;
                profile.ParserSource = "RuleBasedFallback";
            }
        }
        else if (string.IsNullOrWhiteSpace(sanitizedQuery))
        {
            profile.ParserSource = "StructuredForm";
        }

        // Gộp & ghi đè bởi các trường khách chọn tường minh trên Form cấu trúc
        ApplyFormOverrides(profile, request);
        EntityExtractor.AnalyzeProfileIntegrity(profile);

        return (profile, false, null);
    }

    private static ShoppingProfile? TryDeserializeAndValidateJson(string rawText, string rawQuery, string providerName)
    {
        if (string.IsNullOrWhiteSpace(rawText)) return null;

        // Trích xuất khối JSON nếu provider bọc trong ```json ... ```
        var cleaned = rawText.Trim();
        var match = Regex.Match(cleaned, @"\{[\s\S]*\}");
        if (!match.Success) return null;

        try
        {
            using var doc = JsonDocument.Parse(match.Value);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var p = new ShoppingProfile
            {
                RawQuery = rawQuery,
                ParserSource = string.IsNullOrWhiteSpace(providerName) || providerName == "None" ? "AI" : providerName
            };

            p.ProductCategory = NormalizeEnum(GetString(root, "productCategory"), ValidCategories, "All");
            p.MinBudget = NormalizeBudget(GetDecimal(root, "minBudget"));
            var rawMax = NormalizeBudget(GetDecimal(root, "maxBudget"));
            var rawTarget = NormalizeBudget(GetDecimal(root, "targetBudget"));
            p.TargetBudget = rawTarget ?? rawMax;
            p.OriginalMaxBudget = rawMax ?? rawTarget;
            p.MaxBudget = p.OriginalMaxBudget;
            p.FlexibleMaxBudget = p.OriginalMaxBudget.HasValue ? Math.Round(p.OriginalMaxBudget.Value * 1.15m, 0) : null;

            if (p.MinBudget.HasValue && p.MaxBudget.HasValue && p.MinBudget > p.MaxBudget)
                (p.MinBudget, p.MaxBudget) = (p.MaxBudget, p.MinBudget);

            p.PrimaryPurpose = NormalizeEnum(GetString(root, "primaryPurpose"), ValidPurposes, "General");
            p.SecondaryPurpose = GetString(root, "secondaryPurpose");

            p.SoftwareNeeds = GetStringList(root, "softwareNeeds");
            p.GameNeeds = GetStringList(root, "gameNeeds");
            p.PreferredBrands = GetStringList(root, "preferredBrands");
            var bMode = GetString(root, "brandConstraintMode");
            p.BrandConstraintMode = p.PreferredBrands.Count == 0 ? "None"
                : string.Equals(bMode, "Preferred", StringComparison.OrdinalIgnoreCase) ? "Preferred" : "Mandatory";

            p.PerformanceRequirement = NormalizeEnum(GetString(root, "performanceRequirement"), ValidPerf, "Medium");
            p.BatteryRequirement = NormalizeEnum(GetString(root, "batteryRequirement"), ValidBattery, "Medium");
            p.WeightRequirement = NormalizeEnum(GetString(root, "weightRequirement"), ValidWeight, "Any");
            p.UpgradeabilityNeed = NormalizeEnum(GetString(root, "upgradeabilityNeed"), ValidUpgrade, "NiceToHave");

            if (root.TryGetProperty("expectedLifespanYears", out var lifeEl) && lifeEl.ValueKind == JsonValueKind.Number && lifeEl.TryGetInt32(out var yrs))
                p.ExpectedLifespanYears = Math.Clamp(yrs, 1, 10);

            if (root.TryGetProperty("minRamGb", out var ramEl) && ramEl.ValueKind == JsonValueKind.Number && ramEl.TryGetInt32(out var rGb))
                p.MinRamGb = Math.Clamp(rGb, 2, 128);

            if (root.TryGetProperty("requiresDedicatedGpu", out var gpuEl) && gpuEl.ValueKind == JsonValueKind.True)
                p.RequiresDedicatedGpu = true;

            p.MustHaveConstraints = GetStringList(root, "mustHaveConstraints");
            p.FlexiblePreferences = GetStringList(root, "flexiblePreferences");

            return p;
        }
        catch
        {
            return null;
        }
    }

    private static void ApplyFormOverrides(ShoppingProfile profile, AdvisorAnalyzeRequest req)
    {
        if (!string.IsNullOrWhiteSpace(req.Category) && ValidCategories.Contains(req.Category.Trim()))
            profile.ProductCategory = NormalizeEnum(req.Category.Trim(), ValidCategories, profile.ProductCategory);

        if (req.MinBudget.HasValue && req.MinBudget.Value > 0)
            profile.MinBudget = NormalizeBudget(req.MinBudget);

        if (req.MaxBudget.HasValue && req.MaxBudget.Value > 0)
        {
            var normMax = NormalizeBudget(req.MaxBudget);
            profile.MaxBudget = normMax;
            profile.OriginalMaxBudget = normMax;
            profile.TargetBudget ??= normMax;
            profile.FlexibleMaxBudget = normMax.HasValue ? Math.Round(normMax.Value * 1.15m, 0) : null;
        }

        if (profile.MinBudget.HasValue && profile.MaxBudget.HasValue && profile.MinBudget > profile.MaxBudget)
            (profile.MinBudget, profile.MaxBudget) = (profile.MaxBudget, profile.MinBudget);

        if (!string.IsNullOrWhiteSpace(req.PrimaryPurpose) && ValidPurposes.Contains(req.PrimaryPurpose.Trim()))
            profile.PrimaryPurpose = NormalizeEnum(req.PrimaryPurpose.Trim(), ValidPurposes, profile.PrimaryPurpose);

        if (!string.IsNullOrWhiteSpace(req.SecondaryPurpose))
            profile.SecondaryPurpose = req.SecondaryPurpose.Trim();

        if (req.SoftwareNeeds is { Count: > 0 })
            profile.SoftwareNeeds = req.SoftwareNeeds.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToList();

        if (req.GameNeeds is { Count: > 0 })
            profile.GameNeeds = req.GameNeeds.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToList();

        if (req.PreferredBrands is { Count: > 0 })
        {
            profile.PreferredBrands = req.PreferredBrands.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToList();
            if (profile.BrandConstraintMode == "None")
                profile.BrandConstraintMode = "Mandatory";
        }

        if (!string.IsNullOrWhiteSpace(req.PerformanceRequirement))
            profile.PerformanceRequirement = NormalizeEnum(req.PerformanceRequirement, ValidPerf, profile.PerformanceRequirement);

        if (!string.IsNullOrWhiteSpace(req.BatteryRequirement))
            profile.BatteryRequirement = NormalizeEnum(req.BatteryRequirement, ValidBattery, profile.BatteryRequirement);

        if (!string.IsNullOrWhiteSpace(req.WeightRequirement))
            profile.WeightRequirement = NormalizeEnum(req.WeightRequirement, ValidWeight, profile.WeightRequirement);

        if (!string.IsNullOrWhiteSpace(req.UpgradeabilityNeed))
            profile.UpgradeabilityNeed = NormalizeEnum(req.UpgradeabilityNeed, ValidUpgrade, profile.UpgradeabilityNeed);

        if (req.ExpectedLifespanYears.HasValue)
            profile.ExpectedLifespanYears = Math.Clamp(req.ExpectedLifespanYears.Value, 1, 10);

        if (req.MustHaveConstraints is { Count: > 0 })
        {
            foreach (var c in req.MustHaveConstraints.Where(x => !string.IsNullOrWhiteSpace(x)))
            {
                if (!profile.MustHaveConstraints.Contains(c.Trim(), StringComparer.OrdinalIgnoreCase))
                    profile.MustHaveConstraints.Add(c.Trim());
            }
        }

        // Đồng bộ lại MandatoryConstraints & SoftPreferences sau khi form override
        EntityExtractor.BuildConstraintsAndPreferences((profile.RawQuery ?? "").ToLowerInvariant(), profile);
    }

    private static string NormalizeEnum(string? value, HashSet<string> allowed, string defaultVal)
    {
        if (string.IsNullOrWhiteSpace(value)) return defaultVal;
        foreach (var item in allowed)
        {
            if (item.Equals(value.Trim(), StringComparison.OrdinalIgnoreCase))
                return item;
        }
        return defaultVal;
    }

    private static decimal? NormalizeBudget(decimal? val)
    {
        if (!val.HasValue || val.Value <= 0) return null;
        // Nếu AI trả về số nhỏ (vd 20 thay vì 20000000), quy đổi sang VNĐ
        var v = val.Value < 1000m ? val.Value * 1_000_000m : val.Value;
        return Math.Clamp(v, 50_000m, 500_000_000m);
    }

    private static string? GetString(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.String)
            return null;
        var s = el.GetString()?.Trim();
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    private static decimal? GetDecimal(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDecimal(out var d)) return d;
        if (el.ValueKind == JsonValueKind.String && decimal.TryParse(el.GetString(), out var parsed)) return parsed;
        return null;
    }

    private static List<string> GetStringList(JsonElement obj, string prop)
    {
        var result = new List<string>();
        if (!obj.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var v = item.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(v) && result.Count < 10)
                    result.Add(v);
            }
        }
        return result;
    }
}
