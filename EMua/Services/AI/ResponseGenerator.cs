using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using EMua.Models.AI;

namespace EMua.Services.AI;

/// <summary>
/// Tạo giải thích minh bạch, tự nhiên và cấu hình khuyến nghị từ kết quả chấm điểm thật.
/// Hoạt động 100% nội bộ, không phụ thuộc Gemini/Groq.
/// </summary>
public class ResponseGenerator
{
    public static RecommendedConfigDto BuildRecommendedConfig(ShoppingProfile profile)
    {
        var cfg = new RecommendedConfigDto();

        if (profile.ProductCategory is "DienThoai")
        {
            cfg.SummaryTitle = "Cấu hình Điện thoại khuyến nghị";
            cfg.CpuTarget = profile.PerformanceRequirement is "Extreme" or "High"
                ? "Chip cận cao cấp / Flagship (Snapdragon 8 series, Apple A16/A17 Pro)"
                : "Chip tầm trung ổn định (Exynos 1480 / Snapdragon 6–7 series)";
            cfg.RamTarget = profile.PerformanceRequirement == "Basic" ? "Tối thiểu 6GB RAM" : "8GB – 12GB RAM";
            cfg.StorageTarget = "128GB – 256GB";
            cfg.GpuTarget = "GPU tích hợp theo SoC";
            cfg.DisplayBatteryTarget = profile.BatteryRequirement == "High" ? "Pin >= 4.500 mAh, màn AMOLED/OLED" : "Màn OLED/AMOLED 6.1–6.8 inch";
            return cfg;
        }

        if (profile.ProductCategory is "AmThanh" or "PhuKien")
        {
            cfg.SummaryTitle = "Tiêu chí Phụ kiện / Âm thanh khuyến nghị";
            cfg.CpuTarget = "Tùy thiết bị (Chip âm thanh H2/LDAC nếu là tai nghe cao cấp)";
            cfg.RamTarget = "Không áp dụng";
            cfg.StorageTarget = "Không áp dụng";
            cfg.GpuTarget = "Không áp dụng";
            cfg.DisplayBatteryTarget = profile.BatteryRequirement == "High" ? "Pin lâu (12–30 giờ), sạc USB-C" : "Kết nối ổn định Bluetooth 5.1+ / USB-C";
            return cfg;
        }

        cfg.SummaryTitle = $"Cấu hình khuyến nghị cho nhu cầu {FormatPurposeLabel(profile.PrimaryPurpose)}";
        switch (profile.PrimaryPurpose)
        {
            case "Gaming":
                cfg.CpuTarget = "Intel Core i5/i7 dòng H/HX hoặc AMD Ryzen 5/7 dòng HS";
                cfg.RamTarget = "Tối thiểu 16GB RAM (khuyến nghị 16GB–32GB)";
                cfg.StorageTarget = "SSD NVMe 512GB trở lên";
                cfg.GpuTarget = "GPU rời NVIDIA RTX 3050 / 4050 / 4060 trở lên";
                cfg.DisplayBatteryTarget = "Màn hình 144Hz–165Hz, ưu tiên tản nhiệt tốt";
                break;

            case "GraphicDesign":
            case "AI_Data":
                cfg.CpuTarget = "Core i7/Core Ultra 7, Ryzen 7 hoặc Apple M2/M3 trở lên";
                cfg.RamTarget = "Bắt buộc ưu tiên 16GB RAM trở lên (32GB nếu render/dataset lớn)";
                cfg.StorageTarget = "SSD 512GB – 1TB tốc độ cao";
                cfg.GpuTarget = profile.PrimaryPurpose == "AI_Data"
                    ? "Có GPU rời RTX (hỗ trợ CUDA) hoặc kết hợp Cloud Colab nếu dùng ultrabook"
                    : "GPU rời RTX 4050/4060 cho 3D/Premiere, hoặc iGPU mạnh/Apple M cho 2D";
                cfg.DisplayBatteryTarget = "Màn hình độ phân giải FHD+/2.2K/WQXGA chuẩn màu tốt";
                break;

            case "Programming":
            case "ITStudent":
                cfg.CpuTarget = "Intel Core i5/i7 (Gen 12+), Core Ultra 5/7, Ryzen 5/7 hoặc Apple M2/M3";
                cfg.RamTarget = "Khuyến nghị 16GB RAM (chạy IDE, Docker, đa nhiệm mượt trong 3–5 năm)";
                cfg.StorageTarget = "SSD 512GB trở lên";
                cfg.GpuTarget = "iGPU (Iris Xe/Apple M) đủ cho code; RTX nếu học AI/Game Dev";
                cfg.DisplayBatteryTarget = "Pin >= 50Wh để học tại giảng đường, màn 14–15.6 inch";
                break;

            case "Office":
            default:
                cfg.CpuTarget = "Intel Core i5 / Core Ultra / Ryzen 5 hoặc Apple M2 trở lên";
                cfg.RamTarget = "8GB (cơ bản) hoặc 16GB (dùng ổn định 3–4 năm)";
                cfg.StorageTarget = "SSD 256GB – 512GB";
                cfg.GpuTarget = "GPU tích hợp tiết kiệm pin";
                cfg.DisplayBatteryTarget = "Ưu tiên máy mỏng nhẹ, màn chống chói/IPS, pin 50Wh+";
                break;
        }

        if (profile.ExpectedLifespanYears >= 4)
            cfg.PriorityNotes.Add($"Dự kiến sử dụng {profile.ExpectedLifespanYears} năm: nên ưu tiên tối thiểu 16GB RAM và SSD 512GB.");
        if (profile.UpgradeabilityNeed == "Required")
            cfg.PriorityNotes.Add("Yêu cầu khả năng nâng cấp: tránh các dòng RAM hàn liền nếu muốn tự nâng RAM sau này.");

        return cfg;
    }

    public static string BuildDeterministicExecutiveSummary(SmartAdvisorResponse response)
    {
        var culture = CultureInfo.GetCultureInfo("vi-VN");
        var p = response.Profile;
        var origMax = p.OriginalMaxBudget ?? p.MaxBudget;
        var sb = new StringBuilder();

        if (response.ExactMatches.Count == 0)
        {
            sb.Append($"[NoExactMatch] Trong {response.CandidateEvaluatedCount} sản phẩm đang hiển thị & còn hàng thuộc nhóm {FormatCategoryLabel(p.ProductCategory)}, không có mẫu nào đáp ứng 100% các điều kiện bắt buộc");
            if (origMax.HasValue) sb.Append($" (ngân sách gốc <= {origMax.Value.ToString("N0", culture)}đ)");
            if (p.BrandConstraintMode == "Mandatory" && p.PreferredBrands.Count > 0)
                sb.Append($" và thương hiệu {string.Join("/", p.PreferredBrands)}");
            sb.Append(".");

            if (response.AlternativeMatches.Count > 0)
                sb.Append($" Hệ thống đề xuất riêng {response.AlternativeMatches.Count} phương án thay thế gần nhất bên dưới kèm chi tiết tiêu chí chưa đạt/chưa xác minh.");
            else if (response.LowestCategoryPrice.HasValue)
                sb.Append($" Hiện mức giá thấp nhất còn hàng trong danh mục này là {response.LowestCategoryPrice.Value.ToString("N0", culture)}đ.");
            return sb.ToString();
        }

        var top1 = response.ExactMatches[0];
        sb.Append($"Đã đối chiếu {response.CandidateEvaluatedCount} ứng viên kho thực tế cho nhu cầu {FormatPurposeLabel(p.PrimaryPurpose)}");
        if (origMax.HasValue) sb.Append($" (ngân sách gốc <= {origMax.Value.ToString("N0", culture)}đ)");
        sb.Append($". **{top1.ProductName}** ({top1.RecommendedVariant.Price.ToString("N0", culture)}đ) đạt điểm phù hợp tiêu chí cao nhất **{top1.Score.TotalScore:0.0}/100** (độ đầy đủ dữ liệu {top1.DataCompletenessPercent:0}%). ");

        if (top1.UnverifiedSpecs.Count > 0)
            sb.Append($"Thông số chưa xác minh: {top1.UnverifiedSpecs[0]}.");

        return sb.ToString().Trim();
    }

    public static string FormatPurposeLabel(string? purpose) => purpose switch
    {
        "Office" => "Văn phòng & Học tập",
        "ITStudent" => "Sinh viên CNTT",
        "Programming" => "Lập trình / Phát triển phần mềm",
        "Gaming" => "Chơi game (Gaming)",
        "GraphicDesign" => "Thiết kế đồ họa / Dựng phim",
        "AI_Data" => "Trí tuệ nhân tạo & Dữ liệu",
        "Photography" => "Chụp ảnh & Sáng tạo nội dung",
        "AudioEntertainment" => "Âm thanh & Giải trí",
        _ => "Sử dụng đa năng"
    };

    public static string FormatCategoryLabel(string? cat) => cat switch
    {
        "Laptop" => "Laptop",
        "DienThoai" => "Điện thoại",
        "Tablet" => "Máy tính bảng",
        "AmThanh" => "Âm thanh & Tai nghe",
        "Gaming" => "Gaming Gear",
        "PhuKien" => "Phụ kiện",
        "ManHinh" => "Màn hình",
        _ => "Tất cả thiết bị"
    };
}
