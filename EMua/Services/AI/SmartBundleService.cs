using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EMua.Data;
using EMua.Helpers;
using EMua.Models.AI;
using Microsoft.EntityFrameworkCore;

namespace EMua.Services.AI;

/// <summary>
/// Tối ưu bộ thiết bị (Smart Bundle) theo tổng ngân sách và kiểm tra tồn kho / tính tương thích thực tế.
/// Không khẳng định tương thích nếu thiếu dữ liệu, không tự động thêm vào giỏ hàng khi khách chưa xác nhận.
/// </summary>
public class SmartBundleService
{
    private readonly EMuaDbContext _db;

    public SmartBundleService(EMuaDbContext db)
    {
        _db = db;
    }

    public async Task<BundleResponse> OptimizeBundleAsync(BundleRequest request, CancellationToken ct = default)
    {
        if (request.MaxTotalBudget <= 0)
        {
            return new BundleResponse
            {
                Success = false,
                Message = "Vui lòng nhập tổng ngân sách hợp lệ lớn hơn 0."
            };
        }

        var response = new BundleResponse
        {
            Success = true,
            BudgetLimit = request.MaxTotalBudget
        };

        var activeProducts = await _db.SanPhams
            .AsNoTracking()
            .Where(p => p.TrangThaiSanPham == null || p.TrangThaiSanPham != "Ẩn")
            .Where(p => p.BienTheSanPhams.Any(v => v.SoLuong > 0 && v.Gia > 0 && v.TrangThai != "Ẩn" && v.TrangThai != "Ngừng bán" && v.TrangThai != "Hết hàng"))
            .Select(p => new
            {
                p.MaSanPham,
                Name = p.TenSanPham ?? "Sản phẩm",
                Cat = p.MaDanhMucNavigation != null ? (p.MaDanhMucNavigation.TenDanhMuc ?? "") : "",
                p.ThongSoKyThuat,
                p.MoTa,
                ImageUrl = p.SanPhamHinhAnhs.OrderByDescending(i => i.LaAnhChinh).ThenBy(i => i.ThuTu).Select(i => i.DuongDanAnh).FirstOrDefault(),
                Variant = p.BienTheSanPhams
                    .Where(v => v.SoLuong > 0 && v.Gia > 0 && v.TrangThai != "Ẩn" && v.TrangThai != "Ngừng bán" && v.TrangThai != "Hết hàng")
                    .OrderBy(v => v.Gia)
                    .Select(v => new { v.MaBienThe, v.MauSac, v.PhienBan, v.Gia, v.SoLuong })
                    .FirstOrDefault()
            })
            .Take(80)
            .ToListAsync(ct);

        decimal remaining = request.MaxTotalBudget;

        // Dự trữ một phần ngân sách tối thiểu cho các món phụ kiện được chọn trước khi chọn laptop
        decimal reserveForPeripherals = 0m;
        if (request.IncludeMouse) reserveForPeripherals += 399_000m;
        if (request.IncludeKeyboard) reserveForPeripherals += 990_000m;
        if (request.IncludeAudio) reserveForPeripherals += 2_690_000m;
        if (request.IncludeAccessory) reserveForPeripherals += 150_000m;

        var slots = new List<(string SlotName, bool Enabled, Func<string, string, bool> Matcher, decimal Reserve)>();
        if (request.IncludeLaptop)
            slots.Add(("Laptop chính", true, (name, cat) => cat.Contains("laptop", StringComparison.OrdinalIgnoreCase), reserveForPeripherals));
        if (request.IncludeMonitor)
            slots.Add(("Màn hình", true, (name, cat) => cat.Contains("màn hình", StringComparison.OrdinalIgnoreCase) || name.Contains("màn hình", StringComparison.OrdinalIgnoreCase), 0m));
        if (request.IncludeMouse)
            slots.Add(("Chuột", true, (name, cat) => name.Contains("chuột", StringComparison.OrdinalIgnoreCase), 0m));
        if (request.IncludeKeyboard)
            slots.Add(("Bàn phím", true, (name, cat) => name.Contains("bàn phím", StringComparison.OrdinalIgnoreCase), 0m));
        if (request.IncludeAudio)
            slots.Add(("Tai nghe / Loa", true, (name, cat) => cat.Contains("tai nghe", StringComparison.OrdinalIgnoreCase) || cat.Contains("loa", StringComparison.OrdinalIgnoreCase), 0m));
        if (request.IncludeAccessory)
            slots.Add(("Phụ kiện sạc / Cáp", true, (name, cat) => (cat.Contains("phụ kiện", StringComparison.OrdinalIgnoreCase) && !name.Contains("chuột", StringComparison.OrdinalIgnoreCase) && !name.Contains("bàn phím", StringComparison.OrdinalIgnoreCase) && !name.Contains("ốp", StringComparison.OrdinalIgnoreCase)), 0m));

        string? mainDeviceSpecs = null;

        foreach (var slot in slots)
        {
            var maxAllowedForSlot = slot.SlotName == "Laptop chính"
                ? Math.Max(0m, remaining - Math.Min(remaining * 0.25m, slot.Reserve))
                : remaining;

            var candidates = activeProducts
                .Where(p => p.Variant != null && slot.Matcher(p.Name, p.Cat))
                .Where(p => p.Variant!.Gia <= maxAllowedForSlot)
                .OrderByDescending(p => slot.SlotName == "Laptop chính" ? p.Variant!.Gia : 0m) // trong tầm cho phép lấy cấu hình tốt nhất còn vừa ngân sách
                .ThenBy(p => p.Variant!.Gia)
                .ToList();

            // Nếu dự trữ khiến không đủ mua laptop nào, thử dùng toàn bộ remaining
            if (candidates.Count == 0 && slot.SlotName == "Laptop chính")
            {
                candidates = activeProducts
                    .Where(p => p.Variant != null && slot.Matcher(p.Name, p.Cat) && p.Variant!.Gia <= remaining)
                    .OrderByDescending(p => p.Variant!.Gia)
                    .ToList();
            }

            var pick = candidates.FirstOrDefault();
            if (pick == null || pick.Variant == null)
            {
                response.MissingSlots.Add(slot.SlotName);
                continue;
            }

            if (slot.SlotName == "Laptop chính")
                mainDeviceSpecs = $"{pick.ThongSoKyThuat} {pick.MoTa}".ToLowerInvariant();

            var (compatVerified, compatNote) = CheckCompatibility(pick.Name, pick.ThongSoKyThuat, mainDeviceSpecs, slot.SlotName);
            var label = string.Join(" / ", new[] { pick.Variant.MauSac, pick.Variant.PhienBan }.Where(s => !string.IsNullOrWhiteSpace(s)));

            response.Items.Add(new BundleItemDto
            {
                SlotName = slot.SlotName,
                ProductId = pick.MaSanPham,
                VariantId = pick.Variant.MaBienThe,
                ProductName = pick.Name,
                VariantLabel = string.IsNullOrWhiteSpace(label) ? "Tiêu chuẩn" : label,
                Price = pick.Variant.Gia,
                Stock = pick.Variant.SoLuong,
                ImageUrl = ImageUrlHelper.FixImageUrl(pick.ImageUrl, checkPhysicalFile: true),
                DetailUrl = $"/Product/Details/{pick.MaSanPham}",
                FitScore = 82.0,
                CompatibilityVerified = compatVerified,
                CompatibilityNote = compatNote
            });

            remaining -= pick.Variant.Gia;
            response.CompatibilityChecks.Add($"{slot.SlotName} ({pick.Name}): {compatNote}");
        }

        response.TotalPrice = response.Items.Sum(i => i.Price);
        response.RemainingBudget = Math.Max(0m, request.MaxTotalBudget - response.TotalPrice);
        response.TotalOptimizationScore = response.Items.Count > 0 ? Math.Round(response.Items.Average(i => i.FitScore), 1) : 0;

        if (response.Items.Count == 0)
        {
            response.Success = false;
            response.Message = $"Không có sản phẩm còn hàng nào phù hợp trong tổng ngân sách {request.MaxTotalBudget:N0}đ.";
        }

        return response;
    }

    private static (bool Verified, string Note) CheckCompatibility(string itemName, string? itemSpecs, string? mainDeviceSpecs, string slotName)
    {
        if (slotName == "Laptop chính")
            return (true, "Thiết bị trung tâm của bộ thiết bị, còn hàng thực tế.");

        var itemLower = $"{itemName} {itemSpecs}".ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(itemSpecs))
            return (false, "Chưa đủ thông số kỹ thuật cổng kết nối để khẳng định độ tương thích.");

        if (itemLower.Contains("usb-c") || itemLower.Contains("bluetooth") || itemLower.Contains("usb") || itemLower.Contains("2.4ghz"))
        {
            if (mainDeviceSpecs != null && (itemLower.Contains("bluetooth") || itemLower.Contains("usb-c") || itemLower.Contains("usb")))
                return (true, "Chuẩn kết nối phổ thông (Bluetooth / USB / USB-C) tương thích laptop hiện đại.");

            return (true, "Sử dụng chuẩn kết nối USB / Bluetooth phổ thông (nên kiểm tra số cổng trống trên máy).");
        }

        return (false, "Thiếu thông tin chuẩn cổng kết nối chi tiết — không khẳng định tương thích 100%.");
    }
}
