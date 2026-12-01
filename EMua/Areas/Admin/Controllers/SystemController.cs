using System.Reflection;
using System.Security.Claims;
using System.Threading.Tasks;
using EMua.Data;
using EMua.Models.Database;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EMua.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize(Roles = "Admin,Quản trị viên,QuanTriVien")]
public class SystemController : Controller
{
    private readonly EMuaDbContext _db;
    private readonly IPasswordHasher<NguoiDung> _passwordHasher;

    public SystemController(EMuaDbContext db, IPasswordHasher<NguoiDung> passwordHasher)
    {
        _db = db;
        _passwordHasher = passwordHasher;
    }

    [HttpGet]
    public IActionResult Index(
        [FromServices] EMua.Services.ContactSettingsService contactService,
        [FromServices] EMua.Services.HomeLayoutSettingsService layoutService)
    {
        ViewBag.ContactSettings = contactService.Get();
        ViewBag.HomeLayout = layoutService.Get();
        var assembly = typeof(SystemController).Assembly;

        var informationalVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;

        // Không hiển thị mã commit dài trong giao diện.
        var version = informationalVersion?
            .Split('+')[0];

        if (string.IsNullOrWhiteSpace(version))
        {
            version = assembly.GetName().Version?.ToString(3)
                ?? "1.0.0";
        }

        ViewData["ApplicationVersion"] = version;

        return View();
    }

    // =========================================================
    // XÁC THỰC MẬT KHẨU & CHUYỂN SANG GIAO DIỆN NHÂN VIÊN
    // =========================================================
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SwitchToStaffMode(string? password)
    {
        var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdStr, out var userId))
        {
            return Forbid();
        }

        if (string.IsNullOrWhiteSpace(password))
        {
            TempData["ErrorMessage"] = "Vui lòng nhập mật khẩu để xác thực chuyển đổi giao diện.";
            return Redirect(Request.Headers.Referer.ToString() ?? Url.Action("Index", "Dashboard", new { area = "Admin" })!);
        }

        var user = await _db.NguoiDungs.AsNoTracking().FirstOrDefaultAsync(u => u.MaNguoiDung == userId);
        if (user == null || string.IsNullOrWhiteSpace(user.MatKhau))
        {
            TempData["ErrorMessage"] = "Không tìm thấy thông tin tài khoản hoặc tài khoản chưa thiết lập mật khẩu.";
            return Redirect(Request.Headers.Referer.ToString() ?? Url.Action("Index", "Dashboard", new { area = "Admin" })!);
        }

        var verifyResult = _passwordHasher.VerifyHashedPassword(user, user.MatKhau, password);
        if (verifyResult == PasswordVerificationResult.Failed)
        {
            TempData["ErrorMessage"] = "Mật khẩu xác thực không chính xác. Chuyển đổi giao diện bị từ chối.";
            return Redirect(Request.Headers.Referer.ToString() ?? Url.Action("Index", "Dashboard", new { area = "Admin" })!);
        }

        // Lưu trạng thái xem giao diện Nhân viên vào Session máy chủ
        HttpContext.Session.SetString("Admin_ViewMode", "Staff");
        TempData["SuccessMessage"] = "Xác thực thành công. Bạn đang ở chế độ xem giao diện Nhân viên.";

        return RedirectToAction("Index", "Dashboard", new { area = "Staff" });
    }

    // =========================================================
    // QUAY LẠI GIAO DIỆN QUẢN TRỊ VIÊN (ADMIN)
    // =========================================================
    [HttpGet]
    [HttpPost]
    public IActionResult SwitchToAdminMode()
    {
        HttpContext.Session.Remove("Admin_ViewMode");
        TempData["SuccessMessage"] = "Đã quay trở lại giao diện Quản trị viên.";
        return RedirectToAction("Index", "Dashboard", new { area = "Admin" });
    }

    // =========================================================
    // CẤU HÌNH LIÊN HỆ NHANH (HOTLINE, ZALO, MESSENGER)
    // =========================================================
    [HttpGet]
    public IActionResult ContactSettings([FromServices] EMua.Services.ContactSettingsService contactService)
    {
        return RedirectToAction(nameof(Index), null, "contactSettingsCard");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult ContactSettings(
        EMua.Models.ContactSettings model,
        [FromServices] EMua.Services.ContactSettingsService contactService)
    {
        if (!ModelState.IsValid)
        {
            TempData["ErrorMessage"] = "Dữ liệu cấu hình liên hệ không hợp lệ. Vui lòng kiểm tra lại.";
            return RedirectToAction(nameof(Index), null, "contactSettingsCard");
        }

        try
        {
            model.Hotline = model.Hotline?.Trim() ?? string.Empty;
            model.ZaloUrl = model.ZaloUrl?.Trim() ?? string.Empty;
            model.MessengerUrl = model.MessengerUrl?.Trim() ?? string.Empty;
            contactService.Save(model);
            TempData["SuccessMessage"] = "Đã lưu cấu hình liên hệ nhanh (Hotline, Zalo, Messenger).";
        }
        catch (Exception ex)
        {
            HttpContext.RequestServices.GetService<ILogger<SystemController>>()?.LogError(ex, "Lỗi khi lưu cấu hình liên hệ nhanh.");
            TempData["ErrorMessage"] = "Không thể lưu cấu hình liên hệ. Vui lòng kiểm tra quyền ghi App_Data và thử lại.";
        }
        return RedirectToAction(nameof(Index), null, "contactSettingsCard");
    }

    // =========================================================
    // QUẢN LÝ BỐ CỤC TRANG CHỦ CUSTOMER
    // =========================================================
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult SaveHomeLayout(
        List<EMua.Models.HomeLayoutSection> sections,
        [FromServices] EMua.Services.HomeLayoutSettingsService layoutService)
    {
        if (!ModelState.IsValid)
        {
            TempData["ErrorMessage"] = "Dữ liệu bố cục không hợp lệ. Vui lòng thử lại.";
            return RedirectToAction(nameof(Index), null, "homeLayoutCard");
        }

        if (sections == null || sections.Count == 0)
        {
            TempData["ErrorMessage"] = "Không nhận được danh sách khu vực bố cục cần lưu.";
            return RedirectToAction(nameof(Index), null, "homeLayoutCard");
        }

        try
        {
            var result = layoutService.Save(sections);
            TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Message;
        }
        catch (Exception ex)
        {
            HttpContext.RequestServices.GetService<ILogger<SystemController>>()?.LogError(ex, "Lỗi khi lưu bố cục trang chủ.");
            TempData["ErrorMessage"] = "Không thể lưu bố cục trang chủ. Vui lòng kiểm tra quyền ghi App_Data và thử lại.";
        }
        return RedirectToAction(nameof(Index), null, "homeLayoutCard");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult ResetHomeLayout([FromServices] EMua.Services.HomeLayoutSettingsService layoutService)
    {
        try
        {
            layoutService.ResetToDefault();
            TempData["SuccessMessage"] = "Đã khôi phục bố cục trang chủ về mặc định.";
        }
        catch (Exception ex)
        {
            HttpContext.RequestServices.GetService<ILogger<SystemController>>()?.LogError(ex, "Lỗi khi khôi phục bố cục trang chủ.");
            TempData["ErrorMessage"] = "Không thể khôi phục bố cục trang chủ. Vui lòng thử lại.";
        }
        return RedirectToAction(nameof(Index), null, "homeLayoutCard");
    }
}
