using System;
using System.Collections.Generic;
using System.Linq;
using EMua.Models.AI;

namespace EMua.Services.AI;

/// <summary>
/// Bộ trích xuất thực thể mua sắm tất định (không phụ thuộc API ngoài).
/// Sử dụng làm bộ phân tích dự phòng đáng tin cậy khi Gemini/Groq lỗi hoặc khi khách dùng chế độ offline.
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

        // 1. Ngân sách
        var budget = RecommendationService.ExtractBudget(query);
        if (budget != null)
        {
            profile.MinBudget = budget.MinPrice;
            profile.MaxBudget = budget.MaxPrice;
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

        // 4. Phần mềm, game, thương hiệu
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

        foreach (var br in KnownBrands)
        {
            var bLower = br.ToLowerInvariant();
            if (bLower == "hp")
            {
                if (TextMatch.HasWord(q, "hp"))
                    profile.PreferredBrands.Add("HP");
            }
            else if (q.Contains(bLower))
            {
                var normalized = bLower is "macbook" or "iphone" ? "Apple" : br;
                if (!profile.PreferredBrands.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                    profile.PreferredBrands.Add(normalized);
            }
        }

        // 5. Yêu cầu hiệu năng, pin, trọng lượng, nâng cấp, thời gian dùng
        profile.PerformanceRequirement = InferPerformanceRequirement(q, profile.PrimaryPurpose, profile.SoftwareNeeds, profile.GameNeeds);
        profile.BatteryRequirement = InferBatteryRequirement(q, profile.PrimaryPurpose);
        profile.WeightRequirement = InferWeightRequirement(q, profile.PrimaryPurpose);
        profile.UpgradeabilityNeed = InferUpgradeabilityNeed(q, profile.PrimaryPurpose);
        profile.ExpectedLifespanYears = ExtractLifespanYears(q);

        // 6. Ràng buộc cứng & ưu tiên linh hoạt
        BuildConstraintsAndPreferences(q, profile);

        // 7. Kiểm tra mâu thuẫn & câu hỏi bổ sung
        AnalyzeProfileIntegrity(profile);

        return profile;
    }

    private static string DetectCategory(string q)
    {
        if (q.Contains("tai nghe") || q.Contains("loa") || q.Contains("âm thanh") || q.Contains("airpods") || q.Contains("headphone"))
            return "AmThanh";

        if (q.Contains("chuột") || q.Contains("bàn phím") || q.Contains("cáp") || q.Contains("sạc") ||
            q.Contains("ốp lưng") || q.Contains("phụ kiện") || q.Contains("túi chống sốc"))
            return "PhuKien";

        if (q.Contains("màn hình rời") || (q.Contains("màn hình") && !q.Contains("laptop")))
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
        if (q.Contains("siêu nhẹ") || q.Contains("siêu mỏng") || q.Contains("dưới 1.3") || q.Contains("dưới 1.4"))
            return "UltraLight";

        if (q.Contains("mỏng nhẹ") || q.Contains("nhẹ") || q.Contains("mang đi") || q.Contains("gọn nhẹ") || purpose == "Office")
            return "Light";

        return "Any";
    }

    private static string InferUpgradeabilityNeed(string q, string purpose)
    {
        if (q.Contains("nâng cấp") || q.Contains("thêm ram") || q.Contains("thêm ssd"))
            return "Required";

        if (purpose is "ITStudent" or "Programming" or "Gaming" or "AI_Data")
            return "NiceToHave";

        return "None";
    }

    private static int? ExtractLifespanYears(string q)
    {
        var m = System.Text.RegularExpressions.Regex.Match(q, @"(\d+)\s*năm");
        if (m.Success && int.TryParse(m.Groups[1].Value, out var yrs) && yrs is >= 1 and <= 10)
            return yrs;
        return null;
    }

    private static void BuildConstraintsAndPreferences(string q, ShoppingProfile profile)
    {
        if (q.Contains("16gb") || q.Contains("16 gb") || profile.PrimaryPurpose is "AI_Data" or "Programming" or "GraphicDesign")
            profile.MustHaveConstraints.Add("Ưu tiên/yêu cầu RAM từ 16GB");

        if (q.Contains("card rời") || q.Contains("rtx") || profile.PrimaryPurpose == "Gaming" ||
            profile.GameNeeds.Any(g => g.Contains("AAA", StringComparison.OrdinalIgnoreCase) || g.Contains("Cyberpunk", StringComparison.OrdinalIgnoreCase)))
            profile.MustHaveConstraints.Add("Cần GPU rời (hoặc xử lý đồ họa mạnh)");

        if (q.Contains("pin trâu") || q.Contains("pin lâu"))
            profile.FlexiblePreferences.Add("Ưu tiên thời lượng pin dài");

        if (q.Contains("mỏng nhẹ") || q.Contains("nhẹ"))
            profile.FlexiblePreferences.Add("Ưu tiên thiết kế gọn nhẹ, dễ mang theo");

        if (q.Contains("giá rẻ") || q.Contains("tiết kiệm") || q.Contains("sinh viên"))
            profile.FlexiblePreferences.Add("Ưu tiên hiệu năng trên giá thành (P/P)");
    }

    public static void AnalyzeProfileIntegrity(ShoppingProfile profile)
    {
        profile.ConflictsDetected.Clear();
        profile.ClarificationQuestions.Clear();

        // Phát hiện mâu thuẫn phổ biến
        if (profile.MaxBudget.HasValue && profile.MaxBudget.Value < 16_000_000m &&
            (profile.PerformanceRequirement == "Extreme" || profile.PrimaryPurpose == "Gaming" ||
             profile.MustHaveConstraints.Any(c => c.Contains("GPU rời"))))
        {
            profile.ConflictsDetected.Add($"Ngân sách tối đa {profile.MaxBudget.Value:N0}đ khá hạn chế so với yêu cầu hiệu năng đồ họa/GPU rời cao (thường từ 17–25 triệu đồng trở lên).");
        }

        if (profile.WeightRequirement == "UltraLight" &&
            (profile.PrimaryPurpose == "Gaming" || profile.PerformanceRequirement == "Extreme"))
        {
            profile.ConflictsDetected.Add("Yêu cầu laptop chơi game/hiệu năng cực cao thường đi kèm hệ thống tản nhiệt lớn và trọng lượng nặng hơn dòng Ultrabook siêu nhẹ.");
        }

        if (profile.PreferredBrands.Any(b => b.Equals("Apple", StringComparison.OrdinalIgnoreCase)) &&
            profile.UpgradeabilityNeed == "Required")
        {
            profile.ConflictsDetected.Add("Các dòng MacBook sử dụng RAM hàn chết (Unified Memory), không hỗ trợ nâng cấp RAM/SSD sau khi mua.");
        }

        if (profile.PreferredBrands.Any(b => b.Equals("Apple", StringComparison.OrdinalIgnoreCase)) &&
            profile.MaxBudget.HasValue && profile.MaxBudget.Value < 18_000_000m &&
            profile.ProductCategory == "Laptop")
        {
            profile.ConflictsDetected.Add($"Ngân sách {profile.MaxBudget.Value:N0}đ hiện chưa có mẫu MacBook mới chính hãng trong tầm giá này.");
        }

        // Đặt câu hỏi bổ sung tối đa 3 câu thực sự cần thiết
        if (profile.ProductCategory == "All")
            profile.ClarificationQuestions.Add("Bạn đang quan tâm nhóm sản phẩm nào (Laptop, Điện thoại, Tai nghe hay Phụ kiện)?");

        if (!profile.MaxBudget.HasValue && !profile.MinBudget.HasValue)
            profile.ClarificationQuestions.Add("Ngân sách dự kiến tối đa của bạn là khoảng bao nhiêu triệu đồng?");

        if (profile.PrimaryPurpose == "General")
            profile.ClarificationQuestions.Add("Mục đích sử dụng chính của bạn là gì (văn phòng, lập trình, đồ họa, gaming hay giải trí)?");
    }
}
