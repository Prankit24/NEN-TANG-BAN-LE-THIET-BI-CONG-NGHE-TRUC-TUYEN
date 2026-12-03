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
        var aiSvc = HttpContext.RequestServices.GetRequiredService<EMua.Services.AI.AiProviderSettingsService>();
        ViewBag.AiSettings = aiSvc.GetEffectiveSettings();
        ViewBag.GeminiHealth = aiSvc.GetHealth("gemini");
        ViewBag.GroqHealth = aiSvc.GetHealth("groq");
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

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult SaveAiSettings(
        bool geminiEnabled,
        string? geminiApiKey,
        string? geminiModel,
        bool groqEnabled,
        string? groqApiKey,
        string? groqModel,
        [FromServices] EMua.Services.AI.AiProviderSettingsService aiSettingsService)
    {
        try
        {
            aiSettingsService.Save(geminiEnabled, geminiApiKey, geminiModel, groqEnabled, groqApiKey, groqModel);
            TempData["SuccessMessage"] = "Đã lưu cấu hình AI Provider (được mã hóa bảo mật).";
        }
        catch (Exception ex)
        {
            HttpContext.RequestServices.GetService<ILogger<SystemController>>()?.LogError(ex, "Lỗi lưu cấu hình AI.");
            TempData["ErrorMessage"] = "Không thể lưu cấu hình AI. Vui lòng kiểm tra quyền ghi App_Data.";
        }
        return RedirectToAction(nameof(Index), null, "aiSettingsCard");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TestAiConnection(
        string provider,
        string? apiKey,
        string? model,
        string mode,
        [FromServices] EMua.Services.AI.AiProviderSettingsService aiSettingsService,
        [FromServices] IHttpClientFactory httpClientFactory)
    {
        var effective = aiSettingsService.GetEffectiveSettings();
        var client = httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(15);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var checkedAt = EMua.Helpers.TimeZoneHelper.NowVietnam().ToString("HH:mm:ss dd/MM/yyyy");
        bool isGenerateMode = string.Equals(mode, "generate", StringComparison.OrdinalIgnoreCase);

        static string MapStatusHint(int code) => code switch
        {
            401 => "API Key không hợp lệ — Kiểm tra hoặc thay API Key.",
            403 => "Không có quyền truy cập — Kiểm tra quyền truy cập API Key.",
            404 => "Model không khả dụng — Lấy lại danh sách model và chọn model khác.",
            429 => "Vượt giới hạn sử dụng — Kiểm tra quota/rate limit và chờ reset.",
            >= 500 => "Provider quá tải — Hệ thống sẽ tự động fallback.",
            _ => $"Lỗi HTTP {code}."
        };

        try
        {
            if (string.Equals(provider, "gemini", StringComparison.OrdinalIgnoreCase))
            {
                var key = !string.IsNullOrWhiteSpace(apiKey) ? apiKey.Trim() : effective.GeminiApiKey;
                if (string.IsNullOrWhiteSpace(key))
                    return Json(new { success = false, status = 0, latencyMs = 0, checkedAt, message = "Chưa cấu hình Gemini API Key." });

                if (!isGenerateMode)
                {
                    var res = await client.GetAsync($"https://generativelanguage.googleapis.com/v1beta/models?key={Uri.EscapeDataString(key)}");
                    sw.Stop();
                    var body = await res.Content.ReadAsStringAsync();
                    if (!res.IsSuccessStatusCode)
                        return Json(new { success = false, status = (int)res.StatusCode, latencyMs = sw.ElapsedMilliseconds, checkedAt, message = MapStatusHint((int)res.StatusCode) });

                    using var doc = System.Text.Json.JsonDocument.Parse(body);
                    var models = doc.RootElement.TryGetProperty("models", out var arr)
                        ? arr.EnumerateArray()
                            .Where(m => m.TryGetProperty("supportedGenerationMethods", out var gm) && gm.EnumerateArray().Any(x => x.GetString() == "generateContent"))
                            .Select(m => m.GetProperty("name").GetString()?.Replace("models/", "") ?? "")
                            .Where(n => !string.IsNullOrEmpty(n) && !n.Contains("tts", StringComparison.OrdinalIgnoreCase) && !n.Contains("embedding", StringComparison.OrdinalIgnoreCase) && !n.Contains("imagen", StringComparison.OrdinalIgnoreCase))
                            .Take(20).ToList()
                        : new List<string>();
                    return Json(new { success = true, status = (int)res.StatusCode, latencyMs = sw.ElapsedMilliseconds, checkedAt, models, message = $"List Models OK ({models.Count} model chat/generateContent)." });
                }
                else
                {
                    var targetModel = (!string.IsNullOrWhiteSpace(model) ? model.Trim() : effective.GeminiModel).Replace("models/", "");
                    var payload = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        contents = new[] { new { parts = new[] { new { text = "Trả về đúng JSON: {\"ok\":true}" } } } }
                    });
                    var res = await client.PostAsync(
                        $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(targetModel)}:generateContent?key={Uri.EscapeDataString(key)}",
                        new StringContent(payload, System.Text.Encoding.UTF8, "application/json"));
                    sw.Stop();
                    if (!res.IsSuccessStatusCode)
                        return Json(new { success = false, status = (int)res.StatusCode, latencyMs = sw.ElapsedMilliseconds, checkedAt, message = MapStatusHint((int)res.StatusCode) });

                    return Json(new { success = true, status = (int)res.StatusCode, latencyMs = sw.ElapsedMilliseconds, checkedAt, message = $"Hoạt động bình thường (Model {targetModel} sinh nội dung OK)." });
                }
            }
            else
            {
                var key = !string.IsNullOrWhiteSpace(apiKey) ? apiKey.Trim() : effective.GroqApiKey;
                if (string.IsNullOrWhiteSpace(key))
                    return Json(new { success = false, status = 0, latencyMs = 0, checkedAt, message = "Chưa cấu hình Groq API Key." });

                if (!isGenerateMode)
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.groq.com/openai/v1/models");
                    req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
                    var res = await client.SendAsync(req);
                    sw.Stop();
                    var body = await res.Content.ReadAsStringAsync();
                    if (!res.IsSuccessStatusCode)
                        return Json(new { success = false, status = (int)res.StatusCode, latencyMs = sw.ElapsedMilliseconds, checkedAt, message = MapStatusHint((int)res.StatusCode) });

                    using var doc = System.Text.Json.JsonDocument.Parse(body);
                    var models = doc.RootElement.TryGetProperty("data", out var arr)
                        ? arr.EnumerateArray()
                            .Select(m => m.GetProperty("id").GetString() ?? "")
                            .Where(n => !string.IsNullOrEmpty(n) && !n.Contains("whisper", StringComparison.OrdinalIgnoreCase) && !n.Contains("guard", StringComparison.OrdinalIgnoreCase) && !n.Contains("tts", StringComparison.OrdinalIgnoreCase))
                            .Take(20).ToList()
                        : new List<string>();
                    return Json(new { success = true, status = (int)res.StatusCode, latencyMs = sw.ElapsedMilliseconds, checkedAt, models, message = $"List Models OK ({models.Count} model chat)." });
                }
                else
                {
                    var targetModel = !string.IsNullOrWhiteSpace(model) ? model.Trim() : effective.GroqModel;
                    var payload = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        model = targetModel,
                        messages = new[] { new { role = "user", content = "Reply only JSON: {\"ok\":true}" } },
                        temperature = 0
                    });
                    using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.groq.com/openai/v1/chat/completions")
                    {
                        Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json")
                    };
                    req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
                    var res = await client.SendAsync(req);
                    sw.Stop();
                    if (!res.IsSuccessStatusCode)
                        return Json(new { success = false, status = (int)res.StatusCode, latencyMs = sw.ElapsedMilliseconds, checkedAt, message = MapStatusHint((int)res.StatusCode) });

                    return Json(new { success = true, status = (int)res.StatusCode, latencyMs = sw.ElapsedMilliseconds, checkedAt, message = $"Hoạt động bình thường (Model {targetModel} sinh nội dung OK)." });
                }
            }
        }
        catch (TaskCanceledException)
        {
            sw.Stop();
            return Json(new { success = false, status = 408, latencyMs = sw.ElapsedMilliseconds, checkedAt, message = "Mất kết nối/Timeout — Kiểm tra kết nối và chuyển Provider." });
        }
        catch (Exception ex)
        {
            sw.Stop();
            return Json(new { success = false, status = 0, latencyMs = sw.ElapsedMilliseconds, checkedAt, message = $"Lỗi kết nối: {ex.Message}" });
        }
    }
}
