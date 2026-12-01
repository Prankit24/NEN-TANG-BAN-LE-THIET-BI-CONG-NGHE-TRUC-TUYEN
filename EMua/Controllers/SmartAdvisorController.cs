using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EMua.Data;
using EMua.Helpers;
using EMua.Models.AI;
using EMua.Services.AI;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace EMua.Controllers;

public class SmartAdvisorController : Controller
{
    private readonly EMuaDbContext _db;
    private readonly ShoppingProfileParser _profileParser;
    private readonly RecommendationScoringEngine _scoringEngine;
    private readonly SmartComparisonService _comparisonService;
    private readonly SmartBundleService _bundleService;
    private readonly ReviewIntelligenceService _reviewIntel;
    private readonly AdvisorBenchmarkService _benchmarkService;
    private readonly AIServiceOrchestrator _aiOrchestrator;
    private readonly ILogger<SmartAdvisorController> _logger;

    public SmartAdvisorController(
        EMuaDbContext db,
        ShoppingProfileParser profileParser,
        RecommendationScoringEngine scoringEngine,
        SmartComparisonService comparisonService,
        SmartBundleService bundleService,
        ReviewIntelligenceService reviewIntel,
        AdvisorBenchmarkService benchmarkService,
        AIServiceOrchestrator aiOrchestrator,
        ILogger<SmartAdvisorController> logger)
    {
        _db = db;
        _profileParser = profileParser;
        _scoringEngine = scoringEngine;
        _comparisonService = comparisonService;
        _bundleService = bundleService;
        _reviewIntel = reviewIntel;
        _benchmarkService = benchmarkService;
        _aiOrchestrator = aiOrchestrator;
        _logger = logger;
    }

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var brands = await _db.ThuongHieus
            .AsNoTracking()
            .Where(b => b.TrangThai)
            .OrderBy(b => b.TenThuongHieu)
            .Select(b => b.TenThuongHieu)
            .ToListAsync();

        ViewBag.Brands = brands.Where(b => !string.IsNullOrWhiteSpace(b)).ToList();
        return View();
    }

    [HttpPost]
    public async Task<IActionResult> Analyze(
        [FromBody] AdvisorAnalyzeRequest? request,
        CancellationToken cancellationToken)
    {
        request ??= new AdvisorAnalyzeRequest();
        var sw = Stopwatch.StartNew();

        var (profile, isBlocked, securityWarning) = await _profileParser.ParseAsync(request, cancellationToken);
        if (isBlocked)
        {
            return BadRequest(new SmartAdvisorResponse
            {
                Success = false,
                IsBlockedBySecurity = true,
                SecurityWarning = securityWarning,
                ElapsedMs = sw.ElapsedMilliseconds
            });
        }

        var result = await _scoringEngine.EvaluateAsync(
            profile,
            allowNearBudgetFallback: true,
            cancellationToken);

        // Tùy chọn: dùng Gemini/Groq tóm tắt tự nhiên CHỈ dựa trên dữ liệu đã chấm điểm (nếu lỗi → giữ ExecutiveSummary nội bộ)
        if (request.UseAiProvider && result.TopProducts.Count > 0)
        {
            try
            {
                var summaryPayload = BuildAnonymizedNarrationPrompt(result);
                var narration = await _aiOrchestrator.AskWithSystemPromptAsync(
                    AIPrompts.AdvisorNarrator,
                    summaryPayload,
                    expectJson: false,
                    cancellationToken);

                if (!string.IsNullOrWhiteSpace(narration))
                {
                    result.ExecutiveSummary = narration.Trim();
                    result.AiNarrationProvider = _aiOrchestrator.LastUsedProvider;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new EmptyResult();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "SmartAdvisor: AI narration unavailable, using deterministic summary.");
                result.AiNarrationProvider = "DeterministicEngine";
            }
        }

        sw.Stop();
        result.ElapsedMs = sw.ElapsedMilliseconds;
        return Json(result);
    }

    [HttpPost]
    public async Task<IActionResult> Compare(
        [FromBody] CompareRequest? request,
        CancellationToken cancellationToken)
    {
        if (request == null || request.ProductIds == null || request.ProductIds.Count < 2)
        {
            return BadRequest(new ComparisonResult
            {
                Success = false,
                Message = "Vui lòng chọn từ 2 đến 3 sản phẩm để so sánh."
            });
        }

        ShoppingProfile? profile = null;
        if (request.ProfileContext != null)
        {
            request.ProfileContext.UseAiProvider = false;
            var (parsed, isBlocked, secMsg) = await _profileParser.ParseAsync(request.ProfileContext, cancellationToken);
            if (isBlocked)
                return BadRequest(new ComparisonResult { Success = false, Message = secMsg });
            profile = parsed;
        }

        var result = await _comparisonService.CompareAsync(request.ProductIds, profile, cancellationToken);
        return Json(result);
    }

    [HttpPost]
    public async Task<IActionResult> OptimizeBundle(
        [FromBody] BundleRequest? request,
        CancellationToken cancellationToken)
    {
        if (request == null || request.MaxTotalBudget <= 0)
        {
            return BadRequest(new BundleResponse
            {
                Success = false,
                Message = "Vui lòng nhập ngân sách hợp lệ cho bộ thiết bị."
            });
        }

        var result = await _bundleService.OptimizeBundleAsync(request, cancellationToken);
        return Json(result);
    }

    [HttpGet]
    public async Task<IActionResult> ReviewInsights(int productId, CancellationToken cancellationToken)
    {
        if (productId <= 0)
            return BadRequest(new { success = false, message = "Mã sản phẩm không hợp lệ." });

        var summary = await _reviewIntel.GetProductInsightsAsync(productId, cancellationToken);
        return Json(summary);
    }

    [HttpGet]
    public async Task<IActionResult> SearchProducts(string? q, string? category, CancellationToken cancellationToken)
    {
        var query = _db.SanPhams
            .AsNoTracking()
            .Where(p => p.TrangThaiSanPham == null || p.TrangThaiSanPham != "Ẩn")
            .Where(p => p.BienTheSanPhams.Any(v => v.SoLuong > 0 && v.Gia > 0));

        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = $"%{q.Trim()}%";
            query = query.Where(p => p.TenSanPham != null && EF.Functions.ILike(p.TenSanPham, term));
        }

        if (!string.IsNullOrWhiteSpace(category) && !category.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            var catPattern = category switch
            {
                "Laptop" => "laptop",
                "DienThoai" => "điện thoại",
                "AmThanh" => "tai nghe",
                _ => category.ToLowerInvariant()
            };
            query = query.Where(p => p.MaDanhMucNavigation != null && p.MaDanhMucNavigation.TenDanhMuc != null &&
                                     p.MaDanhMucNavigation.TenDanhMuc.ToLower().Contains(catPattern));
        }

        var items = await query
            .OrderBy(p => p.TenSanPham)
            .Take(12)
            .Select(p => new
            {
                productId = p.MaSanPham,
                name = p.TenSanPham ?? "Sản phẩm",
                category = p.MaDanhMucNavigation != null ? p.MaDanhMucNavigation.TenDanhMuc : "",
                minPrice = p.BienTheSanPhams.Where(v => v.SoLuong > 0).Min(v => (decimal?)v.Gia) ?? p.GiaGoc ?? 0m,
                imageUrl = p.SanPhamHinhAnhs.OrderByDescending(i => i.LaAnhChinh).ThenBy(i => i.ThuTu).Select(i => i.DuongDanAnh).FirstOrDefault()
            })
            .ToListAsync(cancellationToken);

        return Json(items.Select(x => new
        {
            x.productId,
            x.name,
            x.category,
            x.minPrice,
            imageUrl = ImageUrlHelper.FixImageUrl(x.imageUrl, checkPhysicalFile: true)
        }));
    }

    [HttpGet]
    public async Task<IActionResult> Benchmark(bool includeProviders = false, CancellationToken cancellationToken = default)
    {
        var summary = await _benchmarkService.RunAllAsync(includeProviders, cancellationToken);
        return Json(summary);
    }

    private static string BuildAnonymizedNarrationPrompt(SmartAdvisorResponse result)
    {
        var culture = CultureInfo.GetCultureInfo("vi-VN");
        var sb = new StringBuilder();
        sb.AppendLine($"Nhu cầu: {ResponseGenerator.FormatPurposeLabel(result.Profile.PrimaryPurpose)} | Danh mục: {ResponseGenerator.FormatCategoryLabel(result.Profile.ProductCategory)}");
        if (result.Profile.MaxBudget.HasValue)
            sb.AppendLine($"Ngân sách tối đa: {result.Profile.MaxBudget.Value.ToString("N0", culture)}đ");

        sb.AppendLine("Top sản phẩm đã được thuật toán chấm điểm từ kho thật:");
        foreach (var p in result.TopProducts)
        {
            sb.AppendLine($"#{p.Rank}: {p.ProductName} ({p.RecommendedVariant.Label}) - Giá {p.RecommendedVariant.Price.ToString("N0", culture)}đ - Điểm {p.Score.TotalScore:0.0}/100");
            sb.AppendLine($"   Điểm mạnh: {string.Join("; ", p.Strengths.Take(2))}");
            if (p.Warnings.Count > 0) sb.AppendLine($"   Cảnh báo: {p.Warnings[0]}");
        }
        return sb.ToString();
    }
}
