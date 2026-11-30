using EMua.Services;
using EMua.Areas.Staff.Models;
using EMua.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace EMua.Areas.Staff.Controllers;

[Area("Staff")]
[Authorize(Roles = "NhanVien,Nhân viên,Staff,Admin,Quản trị viên,QuanTriVien")]
public class DashboardController : StaffControllerBase
{
    private readonly EMuaDbContext _db;

    public DashboardController(EMuaDbContext db)
    {
        _db = db;
    }

    private static DateTime GetVietnamNow()
    {
        try
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById("SE Asia Standard Time");
            return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz);
        }
        catch
        {
            return DateTime.UtcNow.AddHours(7);
        }
    }

    [HttpGet]
    public async Task<IActionResult> Index(int? month, int? year)
    {
        var vnNow = GetVietnamNow();

        var selectedMonth = month is >= 1 and <= 12
            ? month.Value
            : vnNow.Month;

        var selectedYear = year is >= 2000 and <= 2100
            ? year.Value
            : vnNow.Year;

        var monthStart = new DateTime(selectedYear, selectedMonth, 1);
        var nextMonthStart = monthStart.AddMonths(1);
        var previousMonthStart = monthStart.AddMonths(-1);

        var firstYearDay = new DateTime(selectedYear, 1, 1);
        var nextYearDay = firstYearDay.AddYears(1);

        var successfulStatuses = new[] { "Đã hoàn thành", "Đã giao" };

        var orders = _db.DonHangs.AsNoTracking();

        // 1. Số liệu việc cần xử lý ngay (toàn hệ thống)
        var pendingOrderCount = await orders.CountAsync(x => string.IsNullOrWhiteSpace(x.TrangThaiDonHang) || OrderRules.PendingAliases.Contains(x.TrangThaiDonHang!));
        var returnRequestCount = await orders.CountAsync(x => x.TrangThaiDonHang != null && (x.TrangThaiDonHang.Contains("đổi trả") || x.TrangThaiDonHang.Contains("Đổi trả") || x.TrangThaiDonHang.Contains("hoàn tiền")));
        // Đơn đang trong quá trình giao: đang xử lý + đang giao hàng + giao thất bại (chưa kết thúc).
        var inDeliveryStatuses = OrderRules.ProcessingAliases.Concat(OrderRules.ShippingAliases).Concat(OrderRules.DeliveryFailedAliases).ToArray();
        var processingOrderCount = await orders.CountAsync(x => inDeliveryStatuses.Contains(x.TrangThaiDonHang!));

        var successfulOrders = orders.Where(x =>
            x.NgayDat != null &&
            successfulStatuses.Contains(x.TrangThaiDonHang ?? string.Empty));

        var trackedOrders = orders.Where(x =>
            x.NgayDat != null &&
            x.TrangThaiDonHang != "Đã hủy" &&
            x.TrangThaiDonHang != "Đã huỷ");

        // Đơn hàng trong tháng đang chọn
        var thisMonthOrders = trackedOrders.Where(x => x.NgayDat >= monthStart && x.NgayDat < nextMonthStart);
        var previousMonthOrders = trackedOrders.Where(x => x.NgayDat >= previousMonthStart && x.NgayDat < monthStart);

        // Đơn thành công trong tháng đang chọn
        var thisMonthSuccessfulOrders = successfulOrders.Where(x => x.NgayDat >= monthStart && x.NgayDat < nextMonthStart);
        var previousMonthSuccessfulOrders = successfulOrders.Where(x => x.NgayDat >= previousMonthStart && x.NgayDat < monthStart);

        // Doanh thu
        var revenue = await thisMonthSuccessfulOrders.SumAsync(x => x.TongTien ?? 0);
        var previousRevenue = await previousMonthSuccessfulOrders.SumAsync(x => x.TongTien ?? 0);

        // Số đơn hàng
        var orderCount = await thisMonthOrders.CountAsync();
        var previousOrderCount = await previousMonthOrders.CountAsync();

        // Khách hàng mới (MaQuyen = 3)
        var newCustomers = await _db.NguoiDungs
            .AsNoTracking()
            .CountAsync(x =>
                x.MaQuyen == 3 &&
                x.NgayTao >= monthStart &&
                x.NgayTao < nextMonthStart);

        // Tổng số lượng sản phẩm đã bán
        var soldUnits = await (
            from detail in _db.ChiTietDonHangs.AsNoTracking()
            join order in thisMonthSuccessfulOrders
                on detail.MaDonHang equals order.MaDonHang
            select (int?)detail.SoLuong
        ).SumAsync() ?? 0;

        // Doanh thu 12 tháng trong năm
        var revenueByMonthRaw = await successfulOrders
            .Where(x => x.NgayDat >= firstYearDay && x.NgayDat < nextYearDay)
            .GroupBy(x => x.NgayDat!.Value.Month)
            .Select(group => new
            {
                Month = group.Key,
                Revenue = group.Sum(x => x.TongTien ?? 0)
            })
            .ToListAsync();

        var revenueByMonth = Enumerable.Range(1, 12)
            .Select(monthNumber =>
                revenueByMonthRaw.FirstOrDefault(x => x.Month == monthNumber)?.Revenue ?? 0)
            .ToList();

        // Cảnh báo tồn kho: Tối ưu dùng projection Select trực tiếp để không cần Include toàn bộ MaSanPhamNavigation
        var lowStockQuery = _db.BienTheSanPhams
            .AsNoTracking()
            .Where(x => x.SoLuong <= 10);

        var lowStockCount = await lowStockQuery.CountAsync();

        var lowStock = await lowStockQuery
            .OrderBy(x => x.SoLuong)
            .ThenBy(x => x.MaBienThe)
            .Take(5)
            .Select(item => new StockAlertItem
            {
                ProductName = item.MaSanPhamNavigation.TenSanPham ?? "Sản phẩm chưa đặt tên",
                VariantName = (item.MauSac != null && item.PhienBan != null) ? item.MauSac + " - " + item.PhienBan : (item.MauSac ?? item.PhienBan ?? ""),
                Quantity = item.SoLuong
            })
            .ToListAsync();

        // 5 đơn gần đây: Tối ưu projection trực tiếp, loại bỏ 3 tầng Include lồng nhau gây nặng bộ nhớ
        var recentOrders = await orders
            .OrderByDescending(x => x.NgayDat)
            .ThenByDescending(x => x.MaDonHang)
            .Take(5)
            .Select(order => new DashboardOrderItem
            {
                OrderId = order.MaDonHang,
                CustomerName = order.HoTenNhanHang ?? (order.MaNguoiDungNavigation != null ? (order.MaNguoiDungNavigation.TenNguoiDung ?? "Khách hàng") : "Khách hàng"),
                CustomerEmail = order.MaNguoiDungNavigation != null ? order.MaNguoiDungNavigation.Email : null,
                ProductSummary = string.Join(", ", order.ChiTietDonHangs.Take(2).Select(d => d.MaBienTheNavigation.MaSanPhamNavigation.TenSanPham ?? "Sản phẩm")),
                OrderedAt = order.NgayDat,
                Total = order.TongTien ?? 0,
                Status = order.TrangThaiDonHang ?? "Chờ xử lý"
            })
            .ToListAsync();

        var model = new StaffDashboardViewModel
        {
            SelectedMonth = selectedMonth,
            SelectedYear = selectedYear,
            Revenue = revenue,
            RevenueGrowth = CalculateGrowth(revenue, previousRevenue),
            OrderCount = orderCount,
            OrderGrowth = CalculateGrowth(orderCount, previousOrderCount),
            SoldUnits = soldUnits,
            NewCustomers = newCustomers,
            LowStockCount = lowStockCount,
            LowStockItems = lowStock,
            PendingOrderCount = pendingOrderCount,
            ReturnRequestCount = returnRequestCount,
            ProcessingOrderCount = processingOrderCount,
            RevenueByMonth = revenueByMonth,
            RecentOrders = recentOrders
        };

        return View(model);
    }

    private static decimal CalculateGrowth(decimal current, decimal previous)
    {
        if (previous <= 0)
        {
            return current > 0 ? 100 : 0;
        }

        return Math.Round((current - previous) / previous * 100, 1);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult ToggleContactChannels(
        bool showHotline,
        bool showZalo,
        bool showMessenger,
        [FromServices] EMua.Services.ContactSettingsService contactService)
    {
        var current = contactService.Get();
        current.ShowHotline = showHotline;
        current.ShowZalo = showZalo;
        current.ShowMessenger = showMessenger;
        contactService.Save(current);
        TempData["SuccessMessage"] = "Đã cập nhật trạng thái hiển thị các kênh liên hệ nhanh.";
        return RedirectToAction(nameof(Index));
    }
}
