using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using EMua.Models.AI;

namespace EMua.Services.AI;

/// <summary>
/// Bộ trích xuất thực thể mua sắm tất định (không phụ thuộc API ngoài).
/// Phân tách rõ MandatoryConstraints (điều kiện bắt buộc) và SoftPreferences (ưu tiên mềm),
/// phân biệt ngân sách mục tiêu / tối đa gốc / linh hoạt, và nhận diện đa thương hiệu.
/// </summary>
public class EntityExtractor
{
    private static readonly string[] KnownBrands =
    {
        "Apple", "MacBook", "iPhone", "Samsung", "Xiaomi", "OPPO", "Vivo",
        "ASUS", "Dell", "HP", "Lenovo", "MSI", "Acer", "Sony", "JBL",
        "Logitech", "Royal Kludge", "Anker", "Realme"
    };

    private static readonly string[] KnownSoftware =
    {
        "VS Code", "Visual Studio", "Docker", "PyCharm", "IntelliJ", "Android Studio",
        "Xcode", "MATLAB", "Photoshop", "Illustrator", "Premiere", "After Effects",
        "AutoCAD", "Blender", "Figma", "Canva", "Office", "Excel", "Word",
        "Python", "Jupyter", "TensorFlow", "PyTorch", "SolidWorks"
    };

    private static readonly string[] KnownGames =
    {
        "Liên Minh Huyền Thoại", "LOL", "Valorant", "CS2", "CS:GO", "FIFA", "FO4",
        "Genshin Impact", "PUBG", "Cyberpunk", "GTA V", "Elden Ring", "Black Myth Wukong", "AAA"
    };

    public ShoppingProfile ExtractProfile(string? query)
    {
        var profile = new ShoppingProfile
        {
            RawQuery = query ?? string.Empty,
            ParserSource = "RuleBasedFallback"
        };

        if (string.IsNullOrWhiteSpace(query))
            return profile;

        var q = query.Trim().ToLowerInvariant();

        // 1. Ngân sách (KHÔNG tự ý nâng trần ngân sách gốc!)
        var budget = RecommendationService.ExtractBudget(query);
        if (budget != null)
        {
            profile.MinBudget = budget.MinPrice;
            profile.TargetBudget = budget.TargetPrice ?? budget.MaxPrice;
            profile.OriginalMaxBudget = budget.OriginalMaxPrice ?? budget.MaxPrice;
            profile.MaxBudget = profile.OriginalMaxBudget;
            profile.FlexibleMaxBudget = budget.FlexibleMaxPrice ?? profile.OriginalMaxBudget;
        }

        // 2. Danh mục sản phẩm
        profile.ProductCategory = DetectCategory(q);

        // 3. Mục đích sử dụng chính & phụ
        var purposes = DetectPurposes(q);
        if (purposes.Count > 0)
        {
            profile.PrimaryPurpose = purposes[0];
            if (purposes.Count > 1)
                profile.SecondaryPurpose = purposes[1];
        }

        // 4. Phần mềm, game, đa thương hiệu
        foreach (var sw in KnownSoftware)
        {
            if (q.Contains(sw.ToLowerInvariant()))
                profile.SoftwareNeeds.Add(sw);
        }

        foreach (var gm in KnownGames)
        {
            var gLower = gm.ToLowerInvariant();
            if (gLower == "lol" || gLower == "cs2" || gLower == "fo4" || gLower == "aaa")
            {
                if (TextMatch.HasWord(q, gLower))
                    profile.GameNeeds.Add(gm);
            }
            else if (q.Contains(gLower))
            {
                profile.GameNeeds.Add(gm);
            }
        }

        ExtractBrands(q, profile);

        // 5. Yêu cầu hiệu năng, pin, trọng lượng, nâng cấp, thời gian dùng
        profile.PerformanceRequirement = InferPerformanceRequirement(q, profile.PrimaryPurpose, profile.SoftwareNeeds, profile.GameNeeds);
        profile.BatteryRequirement = InferBatteryRequirement(q, profile.PrimaryPurpose);
        profile.WeightRequirement = InferWeightRequirement(q, profile.PrimaryPurpose);
        profile.UpgradeabilityNeed = InferUpgradeabilityNeed(q, profile.PrimaryPurpose);
        profile.ExpectedLifespanYears = ExtractLifespanYears(q);

        // 6. Ràng buộc bắt buộc vs Ưu tiên linh hoạt (CPU, GPU, RAM, SSD, Weight, Brand, Budget, Category, Upgradeability)
        BuildConstraintsAndPreferences(q, profile);

        // 7. Kiểm tra mâu thuẫn & câu hỏi bổ sung
        AnalyzeProfileIntegrity(profile);

        return profile;
    }

    private static void ExtractBrands(string q, ShoppingProfile profile)
    {
        foreach (var br in KnownBrands)
        {
            var bLower = br.ToLowerInvariant();
            bool matched = bLower is "hp" or "msi"
                ? TextMatch.HasWord(q, bLower)
                : q.Contains(bLower);

            if (!matched) continue;

            var normalized = bLower switch
            {
                "macbook" or "iphone" => "Apple",
                "hp" => "HP",
                "msi" => "MSI",
                "asus" => "ASUS",
                "oppo" => "OPPO",
                "jbl" => "JBL",
                _ => br
            };

            if (!profile.PreferredBrands.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                profile.PreferredBrands.Add(normalized);
        }

        if (profile.PreferredBrands.Count == 0)
        {
            profile.BrandConstraintMode = "None";
            return;
        }

        // Phân biệt bắt buộc ("MSI hoặc HP", "mua MacBook") vs ưu tiên mềm ("ưu tiên Dell", "thích ASUS nếu có")
        bool isSoftBrand = Regex.IsMatch(q, @"(?:ưu tiên|thích|gợi ý thêm|có thể xem thêm)\s+(?:hãng|thương hiệu)?\s*(?:" +
            string.Join("|", profile.PreferredBrands.Select(Regex.Escape)) + @")", RegexOptions.IgnoreCase);

        profile.BrandConstraintMode = isSoftBrand ? "Preferred" : "Mandatory";
    }

    private static string DetectCategory(string q)
    {
        if (q.Contains("tai nghe") || q.Contains("loa") || q.Contains("âm thanh") || q.Contains("airpods") || q.Contains("headphone"))
            return "AmThanh";

        if (q.Contains("chuột") || q.Contains("bàn phím") || q.Contains("cáp") || q.Contains("sạc") ||
            q.Contains("ốp lưng") || q.Contains("phụ kiện") || q.Contains("túi chống sốc"))
            return "PhuKien";

        if (q.Contains("màn hình rời") || (q.Contains("màn hình") && !q.Contains("laptop") && !q.Contains("điện thoại")))
            return "ManHinh";

        if (q.Contains("điện thoại") || q.Contains("smartphone") || q.Contains("iphone") ||
            q.Contains("galaxy") || q.Contains("redmi") || q.Contains("oppo") || q.Contains("vivo"))
            return "DienThoai";

        if (q.Contains("ipad") || q.Contains("tablet") || q.Contains("máy tính bảng"))
            return "Tablet";

        if (q.Contains("laptop") || q.Contains("macbook") || q.Contains("máy tính") ||
            q.Contains("lập trình") || q.Contains("code") || q.Contains("đồ họa") ||
            q.Contains("render") || q.Contains("sinh viên") || q.Contains("văn phòng") ||
            q.Contains("autocad") || q.Contains("docker") || q.Contains("gaming"))
            return "Laptop";

        return "All";
    }

    private static List<string> DetectPurposes(string q)
    {
        var list = new List<string>();

        if (q.Contains("trí tuệ nhân tạo") || TextMatch.HasWord(q, "ai") || q.Contains("machine learning") || q.Contains("data science"))
            list.Add("AI_Data");

        if (q.Contains("sinh viên cntt") || q.Contains("sinh viên it") || q.Contains("ngành cntt") ||
            q.Contains("công nghệ thông tin") || (q.Contains("sinh viên") && (q.Contains("code") || q.Contains("lập trình"))))
            list.Add("ITStudent");

        if (q.Contains("lập trình") || q.Contains("code") || TextMatch.HasWord(q, "dev") ||
            q.Contains("docker") || q.Contains("máy ảo") || q.Contains("phần mềm"))
            list.Add("Programming");

        if (q.Contains("đồ họa") || q.Contains("thiết kế") || q.Contains("photoshop") ||
            q.Contains("illustrator") || q.Contains("premiere") || q.Contains("render") ||
            q.Contains("autocad") || q.Contains("blender") || q.Contains("dựng phim"))
            list.Add("GraphicDesign");

        if (q.Contains("game") || q.Contains("gaming") || TextMatch.HasWord(q, "lol") ||
            q.Contains("valorant") || q.Contains("genshin") || q.Contains("cyberpunk") || q.Contains("aaa"))
            list.Add("Gaming");

        if (q.Contains("văn phòng") || q.Contains("kế toán") || q.Contains("word") ||
            q.Contains("excel") || q.Contains("học tập") || q.Contains("sinh viên"))
            list.Add("Office");

        if (q.Contains("chụp ảnh") || q.Contains("camera") || q.Contains("quay phim") || q.Contains("tiktok"))
            list.Add("Photography");

        if (q.Contains("nghe nhạc") || q.Contains("chống ồn") || q.Contains("anc") || q.Contains("âm thanh"))
            list.Add("AudioEntertainment");

        if (list.Count == 0)
            list.Add("General");

        return list.Distinct().ToList();
    }

    private static string InferPerformanceRequirement(string q, string purpose, List<string> sw, List<string> games)
    {
        if (q.Contains("cực mạnh") || q.Contains("hiệu năng cao") || q.Contains("render 3d") ||
            games.Any(g => g.Contains("AAA", StringComparison.OrdinalIgnoreCase) || g.Contains("Cyberpunk", StringComparison.OrdinalIgnoreCase)))
            return "Extreme";

        if (purpose is "Gaming" or "GraphicDesign" or "AI_Data" or "Programming" or "ITStudent" ||
            sw.Any() || games.Any() || q.Contains("mạnh") || q.Contains("đa nhiệm"))
            return "High";

        if (purpose == "Office" || q.Contains("cơ bản") || q.Contains("nhẹ nhàng"))
            return "Basic";

        return "Medium";
    }

    private static string InferBatteryRequirement(string q, string purpose)
    {
        if (q.Contains("pin trâu") || q.Contains("pin lâu") || q.Contains("pin khỏe") ||
            q.Contains("pin tốt") || q.Contains("pin cả ngày") || q.Contains("mang đi học") || q.Contains("di chuyển nhiều"))
            return "High";

        if (purpose == "Gaming")
            return "Low";

        return "Medium";
    }

    private static string InferWeightRequirement(string q, string purpose)
    {
        if (q.Contains("siêu nhẹ") || q.Contains("siêu mỏng") || q.Contains("dưới 1.3") || q.Contains("dưới 1.4") || q.Contains("dưới 1.5"))
            return "UltraLight";

        if (q.Contains("mỏng nhẹ") || q.Contains("nhẹ") || q.Contains("mang đi") || q.Contains("gọn nhẹ") || purpose == "Office")
            return "Light";

        return "Any";
    }

    private static string InferUpgradeabilityNeed(string q, string purpose)
    {
        if (q.Contains("bắt buộc nâng cấp") || q.Contains("phải nâng cấp") || q.Contains("nâng cấp ram") || q.Contains("nâng cấp ssd") || q.Contains("nâng cấp"))
            return "Required";

        if (purpose is "ITStudent" or "Programming" or "Gaming" or "AI_Data")
            return "NiceToHave";

        return "None";
    }

    private static int? ExtractLifespanYears(string q)
    {
        var m = Regex.Match(q, @"(\d+)\s*năm");
        if (m.Success && int.TryParse(m.Groups[1].Value, out var yrs) && yrs is >= 1 and <= 10)
            return yrs;
        return null;
    }

    public static void BuildConstraintsAndPreferences(string q, ShoppingProfile profile)
    {
        profile.MandatoryConstraints.Clear();
        profile.SoftPreferences.Clear();
        profile.MustHaveConstraints.Clear();
        profile.FlexiblePreferences.Clear();

        // Luôn bắt buộc: đang hiển thị & còn hàng
        profile.MandatoryConstraints.Add(new ConstraintRule { Type = "Visibility", Label = "Trạng thái hiển thị", ExpectedValue = "Đang bán (không ẩn)", IsMandatory = true });
        profile.MandatoryConstraints.Add(new ConstraintRule { Type = "Stock", Label = "Tồn kho", ExpectedValue = "Còn hàng > 0", IsMandatory = true });

        if (profile.ProductCategory != "All")
        {
            profile.MandatoryConstraints.Add(new ConstraintRule
            {
                Type = "Category",
                Label = "Danh mục sản phẩm",
                ExpectedValue = ResponseGenerator.FormatCategoryLabel(profile.ProductCategory),
                IsMandatory = true
            });
        }

        if (profile.OriginalMaxBudget.HasValue || profile.MinBudget.HasValue)
        {
            var desc = profile.OriginalMaxBudget.HasValue
                ? $"<= {profile.OriginalMaxBudget.Value:N0}đ"
                : $">= {profile.MinBudget!.Value:N0}đ";
            profile.MandatoryConstraints.Add(new ConstraintRule
            {
                Type = "Budget",
                Label = "Ngân sách tối đa",
                ExpectedValue = desc,
                IsMandatory = true
            });
        }

        // Thương hiệu
        if (profile.PreferredBrands.Count > 0)
        {
            var brandText = string.Join(" hoặc ", profile.PreferredBrands);
            if (profile.BrandConstraintMode == "Mandatory")
            {
                profile.MandatoryConstraints.Add(new ConstraintRule
                {
                    Type = "Brand",
                    Label = "Thương hiệu bắt buộc",
                    ExpectedValue = brandText,
                    IsMandatory = true
                });
                profile.MustHaveConstraints.Add($"Thương hiệu: {brandText}");
            }
            else
            {
                profile.SoftPreferences.Add(new ConstraintRule
                {
                    Type = "Brand",
                    Label = "Ưu tiên thương hiệu",
                    ExpectedValue = brandText,
                    IsMandatory = false
                });
                profile.FlexiblePreferences.Add($"Ưu tiên hãng {brandText}");
            }
        }

        // GPU rời / RTX / Gaming AAA
        var rtxMatch = Regex.Match(q, @"\b((?:rtx|gtx)\s*\d{4})\b", RegexOptions.IgnoreCase);
        bool explicitGpu = rtxMatch.Success || q.Contains("card rời") || q.Contains("gpu rời") ||
                           q.Contains("game aaa") || q.Contains("cyberpunk") || q.Contains("render");
        if (explicitGpu)
        {
            profile.RequiresDedicatedGpu = true;
            profile.RequiredGpuKeyword = rtxMatch.Success ? rtxMatch.Groups[1].Value.ToUpperInvariant() : null;
            var gpuLabel = profile.RequiredGpuKeyword ?? "GPU rời chuyên dụng";
            profile.MandatoryConstraints.Add(new ConstraintRule
            {
                Type = "GPU",
                Label = "Card đồ họa (GPU)",
                ExpectedValue = gpuLabel,
                IsMandatory = true
            });
            profile.MustHaveConstraints.Add($"Bắt buộc có {gpuLabel}");
        }
        else if (profile.PrimaryPurpose is "Gaming" or "GraphicDesign" or "AI_Data")
        {
            profile.SoftPreferences.Add(new ConstraintRule
            {
                Type = "GPU",
                Label = "GPU xử lý đồ họa",
                ExpectedValue = "Ưu tiên GPU rời hoặc GPU tích hợp mạnh",
                IsMandatory = false
            });
        }

        // CPU cụ thể nếu user chỉ định (vd: Core i7, Ryzen 7, Apple M3, Core Ultra)
        var cpuMatch = Regex.Match(q, @"\b(core\s*i[3579]|core\s*ultra\s*\d|ryzen\s*[3579]|apple\s*m[1-4]|snapdragon\s*8)\b", RegexOptions.IgnoreCase);
        if (cpuMatch.Success)
        {
            profile.RequiredCpuKeyword = cpuMatch.Groups[1].Value.Trim();
            profile.MandatoryConstraints.Add(new ConstraintRule
            {
                Type = "CPU",
                Label = "Vi xử lý (CPU)",
                ExpectedValue = profile.RequiredCpuKeyword,
                IsMandatory = true
            });
            profile.MustHaveConstraints.Add($"CPU yêu cầu: {profile.RequiredCpuKeyword}");
        }

        // RAM: Bắt buộc khi user nêu rõ số GB (vd "16GB RAM", "32GB")
        var ramMatch = Regex.Match(q, @"\b(8|12|16|32|64)\s*gb(?:\s*ram)?\b", RegexOptions.IgnoreCase);
        if (ramMatch.Success && int.TryParse(ramMatch.Groups[1].Value, out var rGb))
        {
            profile.MinRamGb = rGb;
            profile.MandatoryConstraints.Add(new ConstraintRule
            {
                Type = "RAM",
                Label = "Dung lượng RAM tối thiểu",
                ExpectedValue = $">= {rGb}GB",
                IsMandatory = true
            });
            profile.MustHaveConstraints.Add($"Bắt buộc RAM >= {rGb}GB");
        }
        else if (profile.PrimaryPurpose is "AI_Data" or "Programming" or "GraphicDesign" or "ITStudent" || profile.ExpectedLifespanYears >= 4)
        {
            profile.SoftPreferences.Add(new ConstraintRule
            {
                Type = "RAM",
                Label = "RAM khuyến nghị",
                ExpectedValue = ">= 16GB",
                IsMandatory = false
            });
            profile.FlexiblePreferences.Add("Khuyến nghị RAM từ 16GB");
        }

        // SSD: Bắt buộc khi user nêu rõ 512GB / 1TB SSD
        var ssdMatch = Regex.Match(q, @"(?:ssd|ổ cứng)\s*(?:từ|>=|tối thiểu)?\s*(256|512|1|2)\s*(gb|tb)", RegexOptions.IgnoreCase);
        if (ssdMatch.Success && int.TryParse(ssdMatch.Groups[1].Value, out var sNum))
        {
            var sGb = ssdMatch.Groups[2].Value.Equals("tb", StringComparison.OrdinalIgnoreCase) ? sNum * 1024 : sNum;
            profile.MinSsdGb = sGb;
            profile.MandatoryConstraints.Add(new ConstraintRule
            {
                Type = "SSD",
                Label = "Ổ cứng SSD tối thiểu",
                ExpectedValue = $">= {(sGb >= 1024 ? (sGb / 1024) + "TB" : sGb + "GB")}",
                IsMandatory = true
            });
        }

        // Trọng lượng
        var weightKgMatch = Regex.Match(q, @"(?:dưới|<=|tối đa)\s*(\d+(?:[.,]\d+)?)\s*kg", RegexOptions.IgnoreCase);
        if (weightKgMatch.Success && double.TryParse(weightKgMatch.Groups[1].Value.Replace(",", "."), NumberStyles.Any, CultureInfo.InvariantCulture, out var wKg))
        {
            profile.MaxWeightKg = wKg;
            profile.MandatoryConstraints.Add(new ConstraintRule
            {
                Type = "Weight",
                Label = "Trọng lượng tối đa",
                ExpectedValue = $"<= {wKg:0.##}kg",
                IsMandatory = true
            });
            profile.MustHaveConstraints.Add($"Bắt buộc trọng lượng <= {wKg:0.##}kg");
        }
        else if (q.Contains("siêu nhẹ") || q.Contains("bắt buộc nhẹ"))
        {
            profile.MaxWeightKg = 1.45;
            profile.MandatoryConstraints.Add(new ConstraintRule
            {
                Type = "Weight",
                Label = "Trọng lượng siêu nhẹ",
                ExpectedValue = "<= 1.45kg (cần có dữ liệu xác minh)",
                IsMandatory = true
            });
            profile.MustHaveConstraints.Add("Yêu cầu máy siêu nhẹ (<= 1.45kg)");
        }
        else if (profile.WeightRequirement == "Light")
        {
            profile.FlexiblePreferences.Add("Ưu tiên thiết kế gọn nhẹ");
        }

        // Khả năng nâng cấp
        if (profile.UpgradeabilityNeed == "Required")
        {
            profile.MandatoryConstraints.Add(new ConstraintRule
            {
                Type = "Upgradeability",
                Label = "Khả năng nâng cấp RAM/SSD",
                ExpectedValue = "Hỗ trợ nâng cấp (phải xác minh)",
                IsMandatory = true
            });
            profile.MustHaveConstraints.Add("Bắt buộc có khả năng nâng cấp RAM/SSD");
        }

        if (profile.BatteryRequirement == "High")
            profile.FlexiblePreferences.Add("Ưu tiên thời lượng pin dài");
    }

    public static void AnalyzeProfileIntegrity(ShoppingProfile profile)
    {
        profile.ConflictsDetected.Clear();
        profile.ClarificationQuestions.Clear();

        var budgetCheck = profile.OriginalMaxBudget ?? profile.MaxBudget;

        if (budgetCheck.HasValue && budgetCheck.Value < 16_000_000m &&
            (profile.PerformanceRequirement == "Extreme" || profile.RequiresDedicatedGpu || profile.PrimaryPurpose == "Gaming"))
        {
            profile.ConflictsDetected.Add($"Ngân sách tối đa {budgetCheck.Value:N0}đ khá hạn chế so với yêu cầu GPU rời / chơi game AAA (thường từ 17–25 triệu đồng trở lên).");
        }

        if (profile.WeightRequirement == "UltraLight" &&
            (profile.PrimaryPurpose == "Gaming" || profile.PerformanceRequirement == "Extreme" || profile.RequiresDedicatedGpu))
        {
            profile.ConflictsDetected.Add("Yêu cầu laptop chơi game/hiệu năng cực cao (GPU rời) mâu thuẫn với yêu cầu siêu nhẹ (<= 1.45kg) do giới hạn tản nhiệt.");
        }

        if (profile.PreferredBrands.Any(b => b.Equals("Apple", StringComparison.OrdinalIgnoreCase)) &&
            profile.UpgradeabilityNeed == "Required")
        {
            profile.ConflictsDetected.Add("Các dòng MacBook sử dụng RAM hàn chết (Unified Memory), không hỗ trợ nâng cấp RAM/SSD sau khi mua.");
        }

        if (profile.PreferredBrands.Any(b => b.Equals("Apple", StringComparison.OrdinalIgnoreCase)) &&
            budgetCheck.HasValue && budgetCheck.Value < 18_000_000m &&
            profile.ProductCategory == "Laptop")
        {
            profile.ConflictsDetected.Add($"Ngân sách {budgetCheck.Value:N0}đ hiện chưa có mẫu MacBook mới chính hãng trong tầm giá này.");
        }

        if (profile.ConflictsDetected.Count > 0)
            profile.ClarificationQuestions.Add("Trong các yêu cầu mâu thuẫn trên, bạn muốn giữ cứng điều kiện nào (ngân sách, thương hiệu, hiệu năng hay trọng lượng)?");

        if (profile.ProductCategory == "All" && profile.ClarificationQuestions.Count < 3)
            profile.ClarificationQuestions.Add("Bạn đang quan tâm nhóm sản phẩm nào (Laptop, Điện thoại, Tai nghe hay Phụ kiện)?");

        if (!budgetCheck.HasValue && !profile.MinBudget.HasValue && profile.ClarificationQuestions.Count < 3)
            profile.ClarificationQuestions.Add("Ngân sách dự kiến tối đa của bạn là khoảng bao nhiêu triệu đồng?");

        if (profile.PrimaryPurpose == "General" && profile.ClarificationQuestions.Count < 3)
            profile.ClarificationQuestions.Add("Mục đích sử dụng chính của bạn là gì (văn phòng, lập trình, đồ họa, gaming hay giải trí)?");
    }
}
