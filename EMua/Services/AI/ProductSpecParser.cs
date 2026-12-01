using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using EMua.Models.AI;

namespace EMua.Services.AI;

/// <summary>
/// Bộ phân tích thông số kỹ thuật THẬT từ chuỗi ThongSoKyThuat / MoTa / PhienBan của sản phẩm trong PostgreSQL.
/// Nguyên tắc nghiêm ngặt: KHÔNG tự tạo thông số, KHÔNG coi thông số thiếu là đã xác thực.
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
        var specs = specsText ?? string.Empty;
        var desc = descriptionText ?? string.Empty;
        var variant = selectedVariantLabel ?? string.Empty;
        var combined = string.Join(" | ", new[] { specs, variant, desc }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var combinedLower = combined.ToLowerInvariant();
        var catLower = (categoryName ?? "").ToLowerInvariant();
        var isComputer = catLower.Contains("laptop") || (productName ?? "").ToLowerInvariant().Contains("laptop") || (productName ?? "").ToLowerInvariant().Contains("macbook");
        var isPhoneOrTablet = catLower.Contains("điện thoại") || catLower.Contains("tablet");

        var segments = specs.Split(new[] { ',', '|', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();

        // 1. CPU
        result.CpuModel = ExtractCpu(segments, combined);
        if (!string.IsNullOrWhiteSpace(result.CpuModel))
            result.CpuScore = ScoreCpu(result.CpuModel);

        // 2. GPU
        (result.GpuModel, result.HasDedicatedGpu, result.GpuScore) = ExtractAndScoreGpu(segments, combined, result.CpuModel);

        // 3. RAM (ưu tiên thông số biến thể đang xét nếu có, ví dụ "16GB/512GB")
        (result.RamGb, result.MaxAvailableRamGb) = ExtractRam(variant, specs, allVariantLabels);

        // 4. SSD / Storage
        (result.SsdGb, result.MaxAvailableSsdGb) = ExtractStorage(variant, specs, allVariantLabels);

        // 5. Màn hình & tần số quét
        (result.ScreenInfo, result.ScreenInches, result.RefreshRateHz) = ExtractScreen(segments, combined);

        // 6. Camera (nếu có)
        result.CameraText = segments.FirstOrDefault(s => Regex.IsMatch(s, @"\b(?:Camera|MP)\b", RegexOptions.IgnoreCase));

        // 7. Pin
        (result.BatteryText, result.BatteryWh, result.BatteryHours, result.BatteryMah) = ExtractBattery(segments, combined);

        // 8. Trọng lượng
        (result.WeightText, result.WeightKg) = ExtractWeight(segments, combined);

        // 9. Khả năng nâng cấp — chỉ xác nhận khi có dữ liệu hoặc kiến trúc xác thực rõ (ví dụ Apple Silicon / từ khóa nâng cấp)
        ExtractUpgradeability(combinedLower, productName, result);

        // 10. Ghi nhận minh bạch các thông số còn thiếu
        if (isComputer)
        {
            if (string.IsNullOrWhiteSpace(result.CpuModel)) result.MissingSpecs.Add("CPU");
            if (!result.RamGb.HasValue) result.MissingSpecs.Add("RAM");
            if (!result.SsdGb.HasValue) result.MissingSpecs.Add("SSD");
            if (string.IsNullOrWhiteSpace(result.GpuModel)) result.MissingSpecs.Add("GPU");
            if (string.IsNullOrWhiteSpace(result.ScreenInfo)) result.MissingSpecs.Add("Màn hình");
            if (string.IsNullOrWhiteSpace(result.BatteryText)) result.MissingSpecs.Add("Pin");
            if (!result.WeightKg.HasValue) result.MissingSpecs.Add("Trọng lượng");
            if (result.IsUpgradeableVerified == null) result.MissingSpecs.Add("Khả năng nâng cấp RAM/SSD");
        }
        else if (isPhoneOrTablet)
        {
            if (string.IsNullOrWhiteSpace(result.CpuModel)) result.MissingSpecs.Add("Chip/CPU");
            if (!result.RamGb.HasValue) result.MissingSpecs.Add("RAM");
            if (string.IsNullOrWhiteSpace(result.BatteryText)) result.MissingSpecs.Add("Pin");
            if (string.IsNullOrWhiteSpace(result.ScreenInfo)) result.MissingSpecs.Add("Màn hình");
        }
        else if (string.IsNullOrWhiteSpace(specs))
        {
            result.MissingSpecs.Add("Thông số kỹ thuật chi tiết");
        }

        return result;
    }

    private static string? ExtractCpu(List<string> segments, string combined)
    {
        foreach (var seg in segments)
        {
            if (Regex.IsMatch(seg, @"\b(CPU|Chip|Vi xử lý|Intel|AMD|Ryzen|Apple\s*M\d|Snapdragon|Exynos|Dimensity|Helio|MediaTek)\b", RegexOptions.IgnoreCase))
            {
                var clean = Regex.Replace(seg, @"^(?:CPU|Bộ vi xử lý|Vi xử lý|Chip)\s*[:=-]?\s*", "", RegexOptions.IgnoreCase).Trim();
                if (!string.IsNullOrWhiteSpace(clean))
                    return clean;
            }
        }

        var fallbackMatch = Regex.Match(combined, @"\b((?:Intel\s+Core\s+(?:Ultra\s+\d+|i[3579](?:-\d{4,5}[A-Z]{0,2})?)|AMD\s+Ryzen\s+\d+(?:\s+\d{4}[A-Z]{0,2})?|Apple\s+M[1-4](?:\s+(?:Pro|Max|Ultra))?|Snapdragon\s+[\w\s]+|Exynos\s+\d+|Dimensity\s+\d+|A1[3-8]\s*(?:Pro|Bionic)?))\b", RegexOptions.IgnoreCase);
        return fallbackMatch.Success ? fallbackMatch.Groups[1].Value.Trim() : null;
    }

    private static double ScoreCpu(string cpu)
    {
        var c = cpu.ToLowerInvariant();
        if (c.Contains("m3 max") || c.Contains("i9") || c.Contains("ryzen 9") || c.Contains("ultra 9")) return 96;
        if (c.Contains("m3 pro") || c.Contains("m2 pro") || c.Contains("ultra 7") || Regex.IsMatch(c, @"i7-1[34]\d{3}hx") || Regex.IsMatch(c, @"ryzen\s*7\s*7\d{3}hx")) return 90;
        if (Regex.IsMatch(c, @"i7-1[234]\d{3}h\b") || Regex.IsMatch(c, @"ryzen\s*7\s*\d{4}hs") || c.Contains("apple m3") || c.Contains("m3")) return 84;
        if (c.Contains("apple m2") || c.Contains("m2") || c.Contains("ultra 5") || Regex.IsMatch(c, @"i5-1[234]\d{3}h") || Regex.IsMatch(c, @"ryzen\s*5\s*\d{4}hs")) return 76;
        if (c.Contains("core i7") || c.Contains("ryzen 7") || Regex.IsMatch(c, @"i5-1[34]\d{2}p")) return 72;
        if (c.Contains("core i5") || c.Contains("ryzen 5") || c.Contains("apple m1")) return 64;
        if (c.Contains("core i3") || c.Contains("ryzen 3")) return 48;

        // Mobile SoCs
        if (c.Contains("a18") || c.Contains("a17 pro") || c.Contains("snapdragon 8 gen 3")) return 92;
        if (c.Contains("a16") || c.Contains("exynos 2400") || c.Contains("snapdragon 8 gen 2") || c.Contains("dimensity 9200")) return 82;
        if (c.Contains("a15") || c.Contains("dimensity 8200") || c.Contains("snapdragon 7")) return 70;
        if (c.Contains("exynos 1480") || c.Contains("snapdragon 6") || c.Contains("helio g99")) return 58;

        return 60;
    }

    private static (string? Model, bool? IsDedicated, double? Score) ExtractAndScoreGpu(List<string> segments, string combined, string? cpuModel)
    {
        var gpuSeg = segments.FirstOrDefault(s =>
            Regex.IsMatch(s, @"\b(RTX|GTX|GeForce|Radeon|VGA|GPU|Card|Iris\s*Xe|Intel\s*Arc|Adreno|Mali)\b", RegexOptions.IgnoreCase));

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
            if (gl.Contains("iris") || gl.Contains("radeon graphics") || gl.Contains("uhd")) return (gpuSeg, false, 40);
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

        // Apple M-series có GPU tích hợp hiệu năng ổn định (không phải card rời NVIDIA)
        if (!string.IsNullOrWhiteSpace(cpuModel) && Regex.IsMatch(cpuModel, @"Apple\s*M[1-4]", RegexOptions.IgnoreCase))
        {
            return ($"GPU tích hợp {cpuModel}", false, 56);
        }

        return (null, null, null);
    }

    private static (int? SelectedRam, int? MaxRam) ExtractRam(string variantLabel, string specs, IEnumerable<string?>? allVariantLabels)
    {
        var allValues = new List<int>();

        // Kiểm tra định dạng "8GB/256GB", "16GB/512GB", "i7/RTX4060/16GB" trên variant trước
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

        // Từ specs: "RAM 8GB/16GB", "RAM 16GB"
        var specMatch = Regex.Match(specs, @"RAM\s*[:=-]?\s*([\d/\sGB]+)", RegexOptions.IgnoreCase);
        int? specRam = null;
        if (specMatch.Success)
        {
            var nums = Regex.Matches(specMatch.Groups[1].Value, @"(\d+)\s*GB", RegexOptions.IgnoreCase);
            foreach (Match n in nums)
            {
                if (int.TryParse(n.Groups[1].Value, out var gb) && gb is >= 2 and <= 128)
                {
                    specRam ??= gb;
                    allValues.Add(gb);
                }
            }
        }

        var selected = variantRam ?? specRam;
        var max = allValues.Count > 0 ? allValues.Max() : selected;
        return (selected, max);
    }

    private static int? ParseRamFromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        // Format phổ biến: "16GB/512GB" -> số đầu trước dấu / nếu <= 64 là RAM
        var slashMatch = Regex.Match(text, @"\b(\d+)\s*GB\s*/\s*\d+\s*(?:GB|TB)\b", RegexOptions.IgnoreCase);
        if (slashMatch.Success && int.TryParse(slashMatch.Groups[1].Value, out var r1) && r1 is >= 2 and <= 64)
            return r1;

        // Hoặc các token GB nhỏ <= 64 như "i7/RTX4060/16GB"
        foreach (Match m in Regex.Matches(text, @"\b(\d+)\s*GB\b", RegexOptions.IgnoreCase))
        {
            if (int.TryParse(m.Groups[1].Value, out var r2) && r2 is >= 2 and <= 64)
                return r2;
        }
        return null;
    }

    private static (int? SelectedSsd, int? MaxSsd) ExtractStorage(string variantLabel, string specs, IEnumerable<string?>? allVariantLabels)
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

        var specMatch = Regex.Match(specs, @"(?:SSD|HDD|Lưu trữ|Ổ cứng)\s*[:=-]?\s*([\d/\sGBTB]+)", RegexOptions.IgnoreCase);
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
            Regex.IsMatch(s, @"\b(Màn|Màn hình|Display|OLED|AMOLED|Retina|IPS|WQXGA|WQHD|FHD|inch|\d{2,3}\s*Hz)\b", RegexOptions.IgnoreCase));

        double? inches = null;
        var inchMatch = Regex.Match(combined, @"(\d{1,2}(?:\.\d)?)\s*inch", RegexOptions.IgnoreCase);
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
        if (nameLower.Contains("macbook") || combinedLower.Contains("apple m1") || combinedLower.Contains("apple m2") || combinedLower.Contains("apple m3"))
        {
            specs.IsUpgradeableVerified = false;
            specs.UpgradeabilityText = "RAM/SSD hàn liền (Unified Memory), không hỗ trợ nâng cấp sau khi mua";
            return;
        }

        if (combinedLower.Contains("nâng cấp") || combinedLower.Contains("khe ram") || combinedLower.Contains("2 khe"))
        {
            specs.IsUpgradeableVerified = true;
            specs.UpgradeabilityText = "Có hỗ trợ khe nâng cấp theo thông số công bố";
            return;
        }

        specs.IsUpgradeableVerified = null;
        specs.UpgradeabilityText = "Chưa có dữ liệu khe cắm nâng cấp chi tiết trong kho";
    }
}
