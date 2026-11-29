using EMua.Data;
using EMua.Models.Database;
using EMua.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace EMua.Areas.Admin.Controllers;

/// <summary>
/// Admin proxy cho Order: giữ Admin layout, dùng chung view của Staff.
/// Mọi action POST đều redirect về Admin/Order/Details (không nhảy sang Staff).
/// </summary>
[Area("Admin")]
[Authorize(Roles = "Admin,Quản trị viên,QuanTriVien")]
public class OrderController : Controller
{
    private readonly EMuaDbContext _db;
    private readonly IWebHostEnvironment _webHostEnvironment;
    private readonly OrderWorkflowService _workflow;
    private static readonly string[] Statuses = OrderRules.Statuses;

    public OrderController(EMuaDbContext db, IWebHostEnvironment webHostEnvironment, OrderWorkflowService workflow)
    {
        _db = db;
        _webHostEnvironment = webHostEnvironment;
        _workflow = workflow;
    }

    // =========================================================
    // DANH SÁCH ĐƠN HÀNG & ĐỔI TRẢ (ADMIN)
    // =========================================================
    [HttpGet]
    public async Task<IActionResult> Index(string? q, string? status, string? timeRange = "all", string? sort = "priority", int page = 1, int pageSize = 12)
    {
        pageSize = Math.Clamp(pageSize, 1, 100);
        var orders = _db.DonHangs.AsNoTracking()
            .Include(x => x.ThanhToans)
            .Include(x => x.MaNguoiDungNavigation)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(q))
        {
            var search = q.Trim();
            var searchUpper = search.ToUpperInvariant();

            int? exactOrderId = null;
            if (searchUpper.StartsWith("#DH-") || searchUpper.StartsWith("DH-"))
            {
                var numPart = searchUpper.Replace("#DH-", "").Replace("DH-", "").Trim();
                if (int.TryParse(numPart, out var parsed)) exactOrderId = parsed;
            }
            else if (int.TryParse(search, out var parsedNum))
            {
                exactOrderId = parsedNum;
            }

            var pattern = $"%{search}%";

            orders = orders.Where(x =>
                (exactOrderId.HasValue && x.MaDonHang == exactOrderId.Value)
                || (x.HoTenNhanHang != null && EF.Functions.ILike(x.HoTenNhanHang, pattern))
                || (x.SoDienThoaiNhanHang != null && EF.Functions.ILike(x.SoDienThoaiNhanHang, pattern))
                || (x.MaNguoiDungNavigation != null && x.MaNguoiDungNavigation.TenNguoiDung != null && EF.Functions.ILike(x.MaNguoiDungNavigation.TenNguoiDung, pattern))
                || (x.MaNguoiDungNavigation != null && x.MaNguoiDungNavigation.Email != null && EF.Functions.ILike(x.MaNguoiDungNavigation.Email, pattern)));
        }

        timeRange = string.IsNullOrWhiteSpace(timeRange) ? "all" : timeRange.Trim().ToLowerInvariant();
        var now = DateTime.Now;
        switch (timeRange)
        {
            case "today":
                var todayStart = now.Date;
                var todayEnd = todayStart.AddDays(1);
                orders = orders.Where(x => x.NgayDat >= todayStart && x.NgayDat < todayEnd);
                break;
            case "7days":
                var sevenDaysAgo = now.Date.AddDays(-7);
                orders = orders.Where(x => x.NgayDat >= sevenDaysAgo);
                break;
            case "30days":
                var thirtyDaysAgo = now.Date.AddDays(-30);
                orders = orders.Where(x => x.NgayDat >= thirtyDaysAgo);
                break;
        }

        var totalOrders = await orders.CountAsync();
        var pendingCount = await orders.CountAsync(o => OrderRules.PendingAliases.Contains(o.TrangThaiDonHang!) || string.IsNullOrWhiteSpace(o.TrangThaiDonHang));
        var returnCount = await orders.CountAsync(o => o.TrangThaiDonHang != null && (o.TrangThaiDonHang.Contains("đổi trả") || o.TrangThaiDonHang.Contains("Đổi trả") || o.TrangThaiDonHang == OrderRules.ReturnRequested || o.TrangThaiDonHang == OrderRules.Returning || o.TrangThaiDonHang == OrderRules.ReturnReceived || o.TrangThaiDonHang == OrderRules.Refunded));
        var processingCount = await orders.CountAsync(o => OrderRules.ProcessingAliases.Contains(o.TrangThaiDonHang!));
        var shippingCount = await orders.CountAsync(o => OrderRules.ShippingAliases.Contains(o.TrangThaiDonHang!));
        var failedCount = await orders.CountAsync(o => OrderRules.DeliveryFailedAliases.Contains(o.TrangThaiDonHang!));
        var completedCount = await orders.CountAsync(o => OrderRules.CompletedAliases.Contains(o.TrangThaiDonHang!));

        ViewBag.TotalOrders = totalOrders;
        ViewBag.ProcessingCount = processingCount;
        ViewBag.FailedCount = failedCount;
        ViewBag.CompletedCount = completedCount;
        ViewBag.PendingCount = pendingCount;
        ViewBag.ReturnCount = returnCount;
        ViewBag.ShippingCount = shippingCount;

        if (!string.IsNullOrWhiteSpace(status) && status != "all")
        {
            var canonical = OrderRules.Normalize(status);
            var aliases = canonical == OrderRules.Pending ? OrderRules.PendingAliases :
                canonical == OrderRules.Processing ? OrderRules.ProcessingAliases :
                canonical == OrderRules.Shipping ? OrderRules.ShippingAliases :
                canonical == OrderRules.DeliveryFailed ? OrderRules.DeliveryFailedAliases :
                canonical == OrderRules.Completed ? OrderRules.CompletedAliases :
                canonical == OrderRules.Cancelled ? OrderRules.CancelledAliases :
                canonical is OrderRules.ReturnRequested or "Đổi trả" ? new[] { OrderRules.ReturnRequested, OrderRules.Returning, OrderRules.ReturnReceived, OrderRules.Refunded, OrderRules.ReturnRejected } :
                new[] { canonical };
            orders = orders.Where(x => aliases.Contains(x.TrangThaiDonHang!) ||
                (canonical == OrderRules.Pending && string.IsNullOrWhiteSpace(x.TrangThaiDonHang)));
        }

        int filteredTotal = await orders.CountAsync();
        int totalPages = (int)Math.Ceiling(filteredTotal / (double)pageSize);
        page = Math.Max(1, Math.Min(page, totalPages == 0 ? 1 : totalPages));

        ViewBag.Search = q;
        ViewBag.Status = status ?? "all";
        ViewBag.Statuses = Statuses;
        ViewBag.TimeRange = timeRange;
        ViewBag.Sort = sort;
        ViewBag.CurrentPage = page;
        ViewBag.TotalPages = totalPages;
        ViewBag.TotalItems = filteredTotal;
        ViewBag.PageSize = pageSize;

        sort = string.IsNullOrWhiteSpace(sort) ? "priority" : sort.Trim();
        IQueryable<DonHang> orderedQuery;

        if (sort == "newest")
        {
            orderedQuery = orders.OrderByDescending(x => x.NgayDat).ThenByDescending(x => x.MaDonHang);
        }
        else if (sort == "oldest")
        {
            orderedQuery = orders.OrderBy(x => x.NgayDat).ThenBy(x => x.MaDonHang);
        }
        else if (sort == "total-desc")
        {
            orderedQuery = orders.OrderByDescending(x => x.TongTien ?? 0).ThenByDescending(x => x.NgayDat);
        }
        else if (sort == "total-asc")
        {
            orderedQuery = orders.OrderBy(x => x.TongTien ?? 0).ThenByDescending(x => x.NgayDat);
        }
        else
        {
            orderedQuery = orders
                .OrderBy(x =>
                    x.TrangThaiDonHang != null && x.TrangThaiDonHang.Contains("đổi trả") ? 1 :
                    (OrderRules.PendingAliases.Contains(x.TrangThaiDonHang!) || OrderRules.DeliveryFailedAliases.Contains(x.TrangThaiDonHang!) || string.IsNullOrWhiteSpace(x.TrangThaiDonHang)) ? 2 :
                    (OrderRules.ProcessingAliases.Contains(x.TrangThaiDonHang!) || OrderRules.ShippingAliases.Contains(x.TrangThaiDonHang!)) ? 3 :
                    4
                )
                .ThenByDescending(x => x.NgayDat).ThenByDescending(x => x.MaDonHang);
        }

        var resultList = await orderedQuery
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        ViewData["Layout"] = "~/Areas/Admin/Views/Shared/_Layout.cshtml";
        return View("~/Areas/Staff/Views/Order/Index.cshtml", resultList);
    }

    // =========================================================
    // CHI TIẾT ĐƠN HÀNG (dùng chung view Staff nhưng Admin layout)
    // =========================================================
    [HttpGet]
    public async Task<IActionResult> Details(int id)
    {
        var order = await _db.DonHangs.AsNoTracking()
            .Include(x => x.MaNguoiDungNavigation)
            .Include(x => x.ChiTietDonHangs).ThenInclude(x => x.MaBienTheNavigation).ThenInclude(x => x.MaSanPhamNavigation)
            .Include(x => x.ThanhToans)
            .Include(x => x.LichSuVanChuyens)
            .Include(x => x.HoaDon).ThenInclude(x => x!.ChiTietHoaDons)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.MaDonHang == id);

        if (order == null) return NotFound();

        var payment = order.ThanhToans.Count == 1 ? order.ThanhToans.Single() : null;
        ViewBag.Statuses = OrderRules.DetailTargets(order.TrangThaiDonHang, OrderRules.IsCod(payment?.PhuongThuc), OrderRules.IsPaid(payment?.TrangThai));

        // Dùng layout Admin để không nhảy sang Staff
        ViewData["Layout"] = "~/Areas/Admin/Views/Shared/_Layout.cshtml";

        // Trỏ thẳng vào view của Staff (tái sử dụng, không cần tạo view riêng)
        return View("~/Areas/Staff/Views/Order/Details.cshtml", order);
    }

    // =========================================================
    // CẬP NHẬT TRẠNG THÁI GIAO VẬN (Phát chuyển, Đang giao...)
    // =========================================================
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateDeliveryStatus(int id, string status, DateTime? ngayDuKienGiao,
        IFormFile? anhXacNhanGiao, string? ghiChuGiaoHang, bool daThuTienCod = false, bool daNhanHangTra = false)
    {
        string? path = null;
        try
        {
            if (!ModelState.IsValid) throw new ArgumentException("Dữ liệu giao nhận không hợp lệ.");
            if (anhXacNhanGiao is { Length: > 0 })
                path = await OrderEvidenceStorage.SaveAsync(_webHostEnvironment.WebRootPath, anhXacNhanGiao, "delivery-proof");
            DateTime? utc = ngayDuKienGiao.HasValue ? DateTime.SpecifyKind(ngayDuKienGiao.Value.AddHours(-7), DateTimeKind.Utc) : null;
            var result = await _workflow.ChangeStateAsync(id, CurrentUserId(), status, path, daThuTienCod, daNhanHangTra, utc, ghiChuGiaoHang);
            if (path != null && !result.ProofUsed && !result.Uncertain) OrderEvidenceStorage.Delete(_webHostEnvironment.WebRootPath, path);
            TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
        }
        catch (ArgumentException ex) { if (path != null) OrderEvidenceStorage.Delete(_webHostEnvironment.WebRootPath, path); TempData["ErrorMessage"] = ex.Message; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { TempData["ErrorMessage"] = $"Không lưu được ảnh giao hàng: {ex.Message}. Kiểm tra thư mục tải ảnh rồi thử lại."; }

        return RedirectToAction(nameof(Details), new { id });
    }

    // =========================================================
    // CẬP NHẬT TRẠNG THÁI NHANH (từ danh sách, không cần chứng từ)
    // =========================================================
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateStatus(int id, string status)
    {
        if (OrderRules.Normalize(status) == OrderRules.Completed || OrderRules.Normalize(status) == OrderRules.ReturnReceived)
        {
            TempData["ErrorMessage"] = "Mở chi tiết đơn để xác nhận hoàn thành/giao nhận kèm bằng chứng.";
        }
        else
        {
            var result = await _workflow.ChangeStateAsync(id, CurrentUserId(), status);
            TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
        }
        return RedirectToAction(nameof(Details), new { id });
    }

    // =========================================================
    // XÁC NHẬN THANH TOÁN
    // =========================================================
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmPayment(int id, decimal amount, string? reference, bool verified)
    {
        if (!ModelState.IsValid) { TempData["ErrorMessage"] = "Số tiền không hợp lệ."; return RedirectToAction(nameof(Details), new { id }); }
        var result = await _workflow.ConfirmPaymentAsync(id, CurrentUserId(), amount, reference, verified);
        TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
        return RedirectToAction(nameof(Details), new { id });
    }

    // =========================================================
    // XỬ LÝ ĐỔI TRẢ
    // =========================================================
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ProcessReturnAction(int id, string actionType, string? rejectReason)
    {
        var result = await _workflow.DecideReturnAsync(id, CurrentUserId(), actionType, rejectReason);
        TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CompleteReturn(int id, bool restock = false, bool refund = false, string? refundReference = null, string? note = null)
    {
        var result = await _workflow.CompleteReturnAsync(id, CurrentUserId(), restock, refund, refundReference, note);
        TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
        return RedirectToAction(nameof(Details), new { id });
    }

    private int CurrentUserId() => int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : 0;
}
