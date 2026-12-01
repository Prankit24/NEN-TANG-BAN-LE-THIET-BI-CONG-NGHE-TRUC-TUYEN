using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using EMua.Models.AI;

namespace EMua.Services.AI;

/// <summary>
/// Bộ phân tích & chuẩn hóa thông số kỹ thuật THẬT từ ThongSoKyThuat / MoTa / TenSanPham / PhienBan.
/// Nguyên tắc nghiêm ngặt: KHÔNG tự tạo thông số còn thiếu, KHÔNG coi dữ liệu thiếu là đã xác thực.
/// </summary>
public static class ProductSpecParser
{
    public static ParsedProductSpecs Parse(
        string? productName,
        string? categoryName,
        string? specsText,
        string? descriptionText,
        string? selectedVariantLabel = null,
        IEnumerable<string?>? allVariantLabels = null)
    {
        var result = new ParsedProductSpecs();
        var name = productName ?? string.Empty;
        var specs = specsText ?? string.Empty;
        var desc = descriptionText ?? string.Empty;
        var variant = selectedVariantLabel ?? string.Empty;
        var combined = string.Join(" | ", new[] { specs, name, variant, desc }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var combinedLower = combined.ToLowerInvariant();
        var catLower = (categoryName ?? "").ToLowerInvariant();
        var nameLower = name.ToLowerInvariant();

        bool isComputer = catLower.Contains("laptop") || nameLower.Contains("laptop") || nameLower.Contains("macbook");
        bool isPhoneOrTablet = catLower.Contains("điện thoại") || catLower.Contains("tablet") || catLower.Contains("smartphone");

        var rawSegments = string.Join(",", new[] { specs, ExtractParenthesizedSpecs(name) }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var segments = rawSegments.Split(new[] { ',', '|', ';', '\n', '\r', '/' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();

        // 1. CPU (chuẩn hóa từ ThongSoKyThuat + tên model có ghi cấu hình)
        result.CpuModel = ExtractCpu(segments, combined);
        if (!string.IsNullOrWhiteSpace(result.CpuModel))
            result.CpuScore = ScoreCpu(result.CpuModel);

        // 2. GPU
        (result.GpuModel, result.HasDedicatedGpu, result.GpuScore) = ExtractAndScoreGpu(segments, combined, result.CpuModel);

        // 3. RAM
        (result.RamGb, result.MaxAvailableRamGb) = ExtractRam(variant, $"{specs} {name}", allVariantLabels);

        // 4. SSD / Lưu trữ
        (result.SsdGb, result.MaxAvailableSsdGb) = ExtractStorage(variant, $"{specs} {name}", allVariantLabels);

        // 5. Màn hình & tần số quét
        (result.ScreenInfo, result.ScreenInches, result.RefreshRateHz) = ExtractScreen(segments, combined);

        // 6. Camera
        result.CameraText = segments.FirstOrDefault(s => Regex.IsMatch(s, @"\b(?:Camera|MP)\b", RegexOptions.IgnoreCase));

        // 7. Pin
        (result.BatteryText, result.BatteryWh, result.BatteryHours, result.BatteryMah) = ExtractBattery(segments, combined);

        // 8. Trọng lượng
        (result.WeightText, result.WeightKg) = ExtractWeight(segments, combined);

        // 9. Khả năng nâng cấp
        ExtractUpgradeability(combinedLower, name, result);

        // 10. Chuẩn hóa & đánh giá độ đầy đủ dữ liệu theo từng danh mục
        if (isComputer)
        {
            int expected = 8;
            int verified = 0;
            if (!string.IsNullOrWhiteSpace(result.CpuModel)) verified++; else result.MissingSpecs.Add("CPU");
            if (result.RamGb.HasValue) verified++; else result.MissingSpecs.Add("RAM");
            if (result.SsdGb.HasValue) verified++; else result.MissingSpecs.Add("SSD");
            if (!string.IsNullOrWhiteSpace(result.GpuModel)) verified++; else result.MissingSpecs.Add("GPU");
            if (!string.IsNullOrWhiteSpace(result.ScreenInfo)) verified++; else result.MissingSpecs.Add("Màn hình");
            if (!string.IsNullOrWhiteSpace(result.BatteryText)) verified++; else result.MissingSpecs.Add("Pin");
            if (result.WeightKg.HasValue) verified++; else result.MissingSpecs.Add("Trọng lượng");
            if (result.IsUpgradeableVerified.HasValue) verified++; else result.MissingSpecs.Add("Khả năng nâng cấp RAM/SSD");

            result.VerifiedSpecsCount = verified;
            result.TotalExpectedSpecsCount = expected;
        }
        else if (isPhoneOrTablet)
        {
            int expected = 6;
            int verified = 0;
            if (!string.IsNullOrWhiteSpace(result.CpuModel)) verified++; else result.MissingSpecs.Add("Chip/CPU");
            if (result.RamGb.HasValue) verified++; else result.MissingSpecs.Add("RAM");
            if (result.SsdGb.HasValue) verified++; else result.MissingSpecs.Add("Bộ nhớ trong");
            if (!string.IsNullOrWhiteSpace(result.ScreenInfo)) verified++; else result.MissingSpecs.Add("Màn hình");
            if (!string.IsNullOrWhiteSpace(result.BatteryText)) verified++; else result.MissingSpecs.Add("Pin");
            if (!string.IsNullOrWhiteSpace(result.CameraText)) verified++; else result.MissingSpecs.Add("Camera");

            result.VerifiedSpecsCount = verified;
            result.TotalExpectedSpecsCount = expected;
        }
        else
        {
            int expected = 2;
            int verified = 0;
            if (!string.IsNullOrWhiteSpace(specs)) verified++; else result.MissingSpecs.Add("Thông số kỹ thuật chi tiết");
            if (!string.IsNullOrWhiteSpace(result.BatteryText) || combinedLower.Contains("usb") || combinedLower.Contains("bluetooth") || combinedLower.Contains("dpi"))
                verified++;
            else
                result.MissingSpecs.Add("Kết nối / Pin / Chuẩn kỹ thuật");

            result.VerifiedSpecsCount = verified;
            result.TotalExpectedSpecsCount = expected;
        }

        result.DataCompletenessPercent = result.TotalExpectedSpecsCount > 0
            ? Math.Round(result.VerifiedSpecsCount * 100.0 / result.TotalExpectedSpecsCount, 0)
            : 0;
        result.DataCompletenessLabel = $"{result.VerifiedSpecsCount}/{result.TotalExpectedSpecsCount} thông số đã xác minh ({result.DataCompletenessPercent:0}%)";

        return result;
    }

    private static string ExtractParenthesizedSpecs(string name)
    {
        var matches = Regex.Matches(name, @"\(([^)]+)\)");
        if (matches.Count == 0) return string.Empty;
        return string.Join(", ", matches.Select(m => m.Groups[1].Value));
    }

    private static string? ExtractCpu(List<string> segments, string combined)
    {
        foreach (var seg in segments)
        {
            if (Regex.IsMatch(seg, @"\b(CPU|Chip|Vi xử lý|Intel|Core\s*(?:Ultra|\d|i\d)|AMD|Ryzen|Apple\s*M\d|Snapdragon|Exynos|Dimensity|Helio|MediaTek|A1[3-8]\b)\b", RegexOptions.IgnoreCase))
            {
                var clean = Regex.Replace(seg, @"^(?:CPU|Bộ vi xử lý|Vi xử lý|Chip)\s*[:=-]?\s*", "", RegexOptions.IgnoreCase).Trim();
                if (!string.IsNullOrWhiteSpace(clean) && clean.Length <= 80)
                    return clean;
            }
        }

        var fallbackMatch = Regex.Match(combined, @"\b((?:Intel\s+Core\s+(?:Ultra\s+\d+|i[3579](?:-\d{4,5}[A-Z]{0,2})?|\d-\d{3,4}[A-Z]?)|Core\s+\d-\d{3,4}[A-Z]?|AMD\s+Ryzen\s+\d+(?:\s+\d{4}[A-Z]{0,2})?|Apple\s+M[1-4](?:\s+(?:Pro|Max|Ultra))?|Snapdragon\s+[\w\s]+|Exynos\s+\d+|Dimensity\s+\d+|Helio\s+[A-Z]\d+|A1[3-8]\s*(?:Pro|Bionic)?))\b", RegexOptions.IgnoreCase);
        return fallbackMatch.Success ? fallbackMatch.Groups[1].Value.Trim() : null;
    }

    private static double ScoreCpu(string cpu)
    {
        var c = cpu.ToLowerInvariant();
        if (c.Contains("m3 max") || c.Contains("i9") || c.Contains("ryzen 9") || c.Contains("ultra 9")) return 96;
        if (c.Contains("m3 pro") || c.Contains("m2 pro") || c.Contains("ultra 7") || Regex.IsMatch(c, @"i7-1[34]\d{3}hx") || Regex.IsMatch(c, @"ryzen\s*7\s*7\d{3}hx")) return 90;
        if (Regex.IsMatch(c, @"i7-1[234]\d{3}h\b") || Regex.IsMatch(c, @"ryzen\s*7\s*\d{4}hs") || c.Contains("apple m3") || Regex.IsMatch(c, @"\bm3\b")) return 84;
        if (c.Contains("apple m2") || Regex.IsMatch(c, @"\bm2\b") || c.Contains("ultra 5") || Regex.IsMatch(c, @"i5-1[234]\d{3}h") || Regex.IsMatch(c, @"ryzen\s*5\s*\d{4}hs")) return 76;
        if (c.Contains("core i7") || c.Contains("ryzen 7") || c.Contains("core 7") || Regex.IsMatch(c, @"i5-1[34]\d{2}p")) return 72;
        if (c.Contains("core i5") || c.Contains("core 5") || c.Contains("ryzen 5") || c.Contains("apple m1")) return 64;
        if (c.Contains("core i3") || c.Contains("core 3") || c.Contains("ryzen 3")) return 48;

        if (c.Contains("a18") || c.Contains("a17 pro") || c.Contains("snapdragon 8 gen 3")) return 92;
        if (c.Contains("a16") || c.Contains("exynos 2400") || c.Contains("snapdragon 8 gen 2") || c.Contains("dimensity 9200")) return 82;
        if (c.Contains("a15") || c.Contains("dimensity 8200") || c.Contains("snapdragon 7")) return 70;
        if (c.Contains("exynos 1480") || c.Contains("snapdragon 6") || c.Contains("helio g99")) return 58;

        return 60;
    }

    private static (string? Model, bool? IsDedicated, double? Score) ExtractAndScoreGpu(List<string> segments, string combined, string? cpuModel)
    {
        var gpuSeg = segments.FirstOrDefault(s =>
            Regex.IsMatch(s, @"\b(RTX|GTX|GeForce|Radeon|VGA|GPU|Card|Iris\s*Xe|Intel\s*(?:Arc|UHD|Graphics)|Adreno|Mali)\b", RegexOptions.IgnoreCase));

        if (!string.IsNullOrWhiteSpace(gpuSeg))
        {
            var gl = gpuSeg.ToLowerInvariant();
            if (gl.Contains("rtx 4090") || gl.Contains("rtx 4080")) return (gpuSeg, true, 98);
            if (gl.Contains("rtx 4070")) return (gpuSeg, true, 92);
            if (gl.Contains("rtx 4060")) return (gpuSeg, true, 86);
            if (gl.Contains("rtx 4050")) return (gpuSeg, true, 76);
            if (gl.Contains("rtx 3050") || gl.Contains("rtx 2050")) return (gpuSeg, true, 66);
            if (gl.Contains("gtx 1650") || gl.Contains("radeon rx")) return (gpuSeg, true, 58);
            if (gl.Contains("arc")) return (gpuSeg, false, 52);
            if (gl.Contains("iris") || gl.Contains("radeon graphics") || gl.Contains("uhd") || gl.Contains("intel graphics")) return (gpuSeg, false, 40);
            return (gpuSeg, gl.Contains("rtx") || gl.Contains("gtx"), 60);
        }

        var rtxMatch = Regex.Match(combined, @"\b((?:RTX|GTX)\s*\d{4}(?:\s*Ti|\s*Super)?)\b", RegexOptions.IgnoreCase);
        if (rtxMatch.Success)
        {
            var g = rtxMatch.Groups[1].Value.ToUpperInvariant();
            if (g.Contains("4070")) return (g, true, 92);
            if (g.Contains("4060")) return (g, true, 86);
            if (g.Contains("4050")) return (g, true, 76);
            if (g.Contains("3050")) return (g, true, 66);
            return (g, true, 62);
        }

        if (!string.IsNullOrWhiteSpace(cpuModel) && Regex.IsMatch(cpuModel, @"Apple\s*M[1-4]", RegexOptions.IgnoreCase))
        {
            return ($"GPU tích hợp {cpuModel}", false, 56);
        }

        return (null, null, null);
    }

    private static (int? SelectedRam, int? MaxRam) ExtractRam(string variantLabel, string specsAndName, IEnumerable<string?>? allVariantLabels)
    {
        var allValues = new List<int>();
        int? variantRam = ParseRamFromText(variantLabel);
        if (variantRam.HasValue) allValues.Add(variantRam.Value);

        if (allVariantLabels != null)
        {
            foreach (var lbl in allVariantLabels)
            {
                var r = ParseRamFromText(lbl);
                if (r.HasValue) allValues.Add(r.Value);
            }
        }

        var specMatch = Regex.Match(specsAndName, @"RAM\s*[:=-]?\s*([\d/\sGB]+)", RegexOptions.IgnoreCase);
        int? specRam = null;
        if (specMatch.Success)
        {
            foreach (Match n in Regex.Matches(specMatch.Groups[1].Value, @"(\d+)\s*GB", RegexOptions.IgnoreCase))
            {
                if (int.TryParse(n.Groups[1].Value, out var gb) && gb is >= 2 and <= 128)
                {
                    specRam ??= gb;
                    allValues.Add(gb);
                }
            }
        }

        specRam ??= ParseRamFromText(specsAndName);
        if (specRam.HasValue) allValues.Add(specRam.Value);

        var selected = variantRam ?? specRam;
        var max = allValues.Count > 0 ? allValues.Max() : selected;
        return (selected, max);
    }

    private static int? ParseRamFromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var slashMatch = Regex.Match(text, @"\b(\d+)\s*GB\s*/\s*\d+\s*(?:GB|TB)\b", RegexOptions.IgnoreCase);
        if (slashMatch.Success && int.TryParse(slashMatch.Groups[1].Value, out var r1) && r1 is >= 2 and <= 64)
            return r1;

        foreach (Match m in Regex.Matches(text, @"\b(\d+)\s*GB\b", RegexOptions.IgnoreCase))
        {
            if (int.TryParse(m.Groups[1].Value, out var r2) && r2 is >= 2 and <= 64)
                return r2;
        }
        return null;
    }

    private static (int? SelectedSsd, int? MaxSsd) ExtractStorage(string variantLabel, string specsAndName, IEnumerable<string?>? allVariantLabels)
    {
        var allValues = new List<int>();
        int? variantStorage = ParseStorageFromText(variantLabel);
        if (variantStorage.HasValue) allValues.Add(variantStorage.Value);

        if (allVariantLabels != null)
        {
            foreach (var lbl in allVariantLabels)
            {
                var st = ParseStorageFromText(lbl);
                if (st.HasValue) allValues.Add(st.Value);
            }
        }

        var specMatch = Regex.Match(specsAndName, @"(?:SSD|HDD|Lưu trữ|Ổ cứng)\s*[:=-]?\s*([\d/\sGBTB]+)", RegexOptions.IgnoreCase);
        int? specStorage = null;
        if (specMatch.Success)
        {
            foreach (Match m in Regex.Matches(specMatch.Groups[1].Value, @"(\d+)\s*(GB|TB)", RegexOptions.IgnoreCase))
            {
                if (int.TryParse(m.Groups[1].Value, out var num))
                {
                    var gb = m.Groups[2].Value.Equals("TB", StringComparison.OrdinalIgnoreCase) ? num * 1024 : num;
                    if (gb >= 128)
                    {
                        specStorage ??= gb;
                        allValues.Add(gb);
                    }
                }
            }
        }

        specStorage ??= ParseStorageFromText(specsAndName);
        if (specStorage.HasValue) allValues.Add(specStorage.Value);

        var selected = variantStorage ?? specStorage;
        var max = allValues.Count > 0 ? allValues.Max() : selected;
        return (selected, max);
    }

    private static int? ParseStorageFromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        foreach (Match m in Regex.Matches(text, @"\b(\d+)\s*(GB|TB)\b", RegexOptions.IgnoreCase))
        {
            if (int.TryParse(m.Groups[1].Value, out var num))
            {
                var gb = m.Groups[2].Value.Equals("TB", StringComparison.OrdinalIgnoreCase) ? num * 1024 : num;
                if (gb >= 128) return gb;
            }
        }
        return null;
    }

    private static (string? Info, double? Inches, int? Hz) ExtractScreen(List<string> segments, string combined)
    {
        var scrSeg = segments.FirstOrDefault(s =>
            Regex.IsMatch(s, @"\b(Màn|Màn hình|Display|OLED|AMOLED|Retina|IPS|WQXGA|WQHD|FHD|inch|\d{2,3}\s*Hz)\b", RegexOptions.IgnoreCase) ||
            Regex.IsMatch(s, @"\d{1,2}(?:\.\d)?"""));

        double? inches = null;
        var inchMatch = Regex.Match(combined, @"(\d{1,2}(?:\.\d)?)\s*(?:inch|"")", RegexOptions.IgnoreCase);
        if (inchMatch.Success && double.TryParse(inchMatch.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var inc))
            inches = inc;

        int? hz = null;
        var hzMatch = Regex.Match(combined, @"(\d{2,3})\s*Hz", RegexOptions.IgnoreCase);
        if (hzMatch.Success && int.TryParse(hzMatch.Groups[1].Value, out var hVal))
            hz = hVal;

        return (scrSeg, inches, hz);
    }

    private static (string? Text, double? Wh, double? Hours, int? Mah) ExtractBattery(List<string> segments, string combined)
    {
        var batSeg = segments.FirstOrDefault(s =>
            Regex.IsMatch(s, @"\b(Pin|Battery|Wh|mAh)\b", RegexOptions.IgnoreCase));

        double? wh = null;
        var whMatch = Regex.Match(combined, @"(\d+(?:\.\d+)?)\s*Wh\b", RegexOptions.IgnoreCase);
        if (whMatch.Success && double.TryParse(whMatch.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var wv))
            wh = wv;

        double? hours = null;
        var hrMatch = Regex.Match(combined, @"Pin\s*(\d+(?:\.\d+)?)\s*h\b", RegexOptions.IgnoreCase);
        if (hrMatch.Success && double.TryParse(hrMatch.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var hv))
            hours = hv;

        int? mah = null;
        var mahMatch = Regex.Match(combined, @"(\d{3,5})\s*mAh", RegexOptions.IgnoreCase);
        if (mahMatch.Success && int.TryParse(mahMatch.Groups[1].Value, out var mv))
            mah = mv;

        return (batSeg, wh, hours, mah);
    }

    private static (string? Text, double? Kg) ExtractWeight(List<string> segments, string combined)
    {
        var wSeg = segments.FirstOrDefault(s =>
            Regex.IsMatch(s, @"(Trọng lượng|Khối lượng|\b\d+(?:\.\d+)?\s*kg\b|\b\d{2,4}\s*g\b)", RegexOptions.IgnoreCase));

        double? kg = null;
        var kgMatch = Regex.Match(combined, @"(\d+(?:\.\d+)?)\s*kg\b", RegexOptions.IgnoreCase);
        if (kgMatch.Success && double.TryParse(kgMatch.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var kv))
            kg = kv;
        else
        {
            var gMatch = Regex.Match(combined, @"\b(\d{2,4})\s*g\b", RegexOptions.IgnoreCase);
            if (gMatch.Success && double.TryParse(gMatch.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var gv) && gv >= 50)
                kg = Math.Round(gv / 1000.0, 3);
        }

        return (wSeg, kg);
    }

    private static void ExtractUpgradeability(string combinedLower, string? productName, ParsedProductSpecs specs)
    {
        var nameLower = (productName ?? "").ToLowerInvariant();
        if (nameLower.Contains("macbook") || combinedLower.Contains("apple m1") || combinedLower.Contains("apple m2") || combinedLower.Contains("apple m3") || combinedLower.Contains("apple m4"))
        {
            specs.IsUpgradeableVerified = false;
            specs.UpgradeabilityText = "RAM/SSD hàn liền (Unified Memory), không hỗ trợ nâng cấp sau khi mua";
            return;
        }

        if (combinedLower.Contains("hàn chết") || combinedLower.Contains("onboard") || combinedLower.Contains("không nâng cấp"))
        {
            specs.IsUpgradeableVerified = false;
            specs.UpgradeabilityText = "RAM hàn liền theo thông số công bố";
            return;
        }

        if (combinedLower.Contains("nâng cấp") || combinedLower.Contains("khe ram") || combinedLower.Contains("2 khe") || combinedLower.Contains("so-dimm"))
        {
            specs.IsUpgradeableVerified = true;
            specs.UpgradeabilityText = "Có hỗ trợ khe nâng cấp theo thông số công bố";
            return;
        }

        specs.IsUpgradeableVerified = null;
        specs.UpgradeabilityText = "Chưa có dữ liệu khe cắm nâng cấp chi tiết trong kho";
    }
}
