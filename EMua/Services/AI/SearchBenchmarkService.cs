using System.Diagnostics;
using EMua.Data;
using EMua.Models.Database;
using Microsoft.EntityFrameworkCore;

namespace EMua.Services.AI;

public class SearchBenchmarkScenario
{
    public string Query { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty; // PureCategory, Combined, ExactModel, Spec, MultiBrand, NoResult
    public string? ExpectedCategoryKey { get; set; }
    public bool ExpectZeroResults { get; set; }
}

public class SearchBenchmarkCaseResult
{
    public string Query { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public bool Passed { get; set; }
    public int ResultCount { get; set; }
    public string? TopResult { get; set; }
    public long LatencyMs { get; set; }
    public string? Note { get; set; }
}

public class SearchBenchmarkReport
{
    public DateTime ExecutedAtUtc { get; set; } = DateTime.UtcNow;
    public int TotalScenarios { get; set; }
    public int PassedScenarios { get; set; }
    public double PassRatePercent { get; set; }
    public double AverageLatencyMs { get; set; }
    public int HiddenLeakageCount { get; set; }
    public List<SearchBenchmarkCaseResult> Cases { get; set; } = new();
}

public class SearchBenchmarkService
{
    private readonly EMuaDbContext _db;
    private readonly SearchQueryParser _parser;

    public SearchBenchmarkService(EMuaDbContext db, SearchQueryParser parser)
    {
        _db = db;
        _parser = parser;
    }

    public async Task<SearchBenchmarkReport> RunAsync(CancellationToken ct = default)
    {
        var scenarios = new List<SearchBenchmarkScenario>
        {
            new() { Query = "điện thoại", Type = "PureCategory", ExpectedCategoryKey = "DienThoai" },
            new() { Query = "dien thoai", Type = "PureCategory", ExpectedCategoryKey = "DienThoai" },
            new() { Query = "smartphone", Type = "PureCategory", ExpectedCategoryKey = "DienThoai" },
            new() { Query = "laptop", Type = "PureCategory", ExpectedCategoryKey = "Laptop" },
            new() { Query = "tai nghe", Type = "PureCategory", ExpectedCategoryKey = "AmThanh" },
            new() { Query = "màn hình", Type = "PureCategory", ExpectedCategoryKey = "ManHinh" },
            new() { Query = "man hinh", Type = "PureCategory", ExpectedCategoryKey = "ManHinh" },
            new() { Query = "phụ kiện", Type = "PureCategory", ExpectedCategoryKey = "PhuKien" },
            new() { Query = "phu kien", Type = "PureCategory", ExpectedCategoryKey = "PhuKien" },
            new() { Query = "tablet", Type = "PureCategory", ExpectedCategoryKey = "Tablet" },
            new() { Query = "may tinh bang", Type = "PureCategory", ExpectedCategoryKey = "Tablet" },
            new() { Query = "laptop asus", Type = "Combined", ExpectedCategoryKey = "Laptop" },
            new() { Query = "laptop asus dưới 20 triệu", Type = "Combined", ExpectedCategoryKey = "Laptop" },
            new() { Query = "laptop asus duoi 20 trieu", Type = "Combined", ExpectedCategoryKey = "Laptop" },
            new() { Query = "điện thoại samsung", Type = "Combined", ExpectedCategoryKey = "DienThoai" },
            new() { Query = "điện thoại samsung hoặc xiaomi", Type = "MultiBrand", ExpectedCategoryKey = "DienThoai" },
            new() { Query = "iphone 16", Type = "ExactModel" },
            new() { Query = "iphone16", Type = "ExactModel" },
            new() { Query = "iphone 16 pro max", Type = "ExactModel" },
            new() { Query = "samsung galaxy", Type = "ExactModel" },
            new() { Query = "macbook", Type = "ExactModel" },
            new() { Query = "laptop asus ram 16gb", Type = "Spec", ExpectedCategoryKey = "Laptop" },
            new() { Query = "laptop rtx 4060 dưới 25 triệu", Type = "Spec", ExpectedCategoryKey = "Laptop" },
            new() { Query = "laptop ssd 512gb", Type = "Spec", ExpectedCategoryKey = "Laptop" },
            new() { Query = "chuột gaming", Type = "Combined" },
            new() { Query = "bàn phím cơ", Type = "Combined" },
            new() { Query = "loa bluetooth", Type = "Combined" },
            new() { Query = "điện thoại dưới 10 triệu", Type = "Combined", ExpectedCategoryKey = "DienThoai" },
            new() { Query = "laptop trên 30 triệu", Type = "Combined", ExpectedCategoryKey = "Laptop" },
            new() { Query = "may bay phan luc xyz999", Type = "NoResult", ExpectZeroResults = true }
        };

        var report = new SearchBenchmarkReport { TotalScenarios = scenarios.Count };

        foreach (var s in scenarios)
        {
            var sw = Stopwatch.StartNew();
            var parsed = await _parser.ParseAsync(s.Query, ct);

            var query = _db.SanPhams
                .AsNoTracking()
                .Where(x => x.TrangThaiSanPham == null || x.TrangThaiSanPham != "Ẩn");

            if (parsed.CategoryIds.Count > 0)
                query = query.Where(x => x.MaDanhMuc.HasValue && parsed.CategoryIds.Contains(x.MaDanhMuc.Value));
            if (parsed.BrandIds.Count > 0)
                query = query.Where(x => parsed.BrandIds.Contains(x.MaThuongHieu));
            if (parsed.MinPrice.HasValue)
                query = query.Where(x => x.BienTheSanPhams.Any(v => v.SoLuong > 0 && v.Gia >= parsed.MinPrice.Value) || (x.GiaGoc.HasValue && x.GiaGoc.Value >= parsed.MinPrice.Value));
            if (parsed.MaxPrice.HasValue)
                query = query.Where(x => x.BienTheSanPhams.Any(v => v.SoLuong > 0 && v.Gia <= parsed.MaxPrice.Value) || (x.GiaGoc.HasValue && x.GiaGoc.Value <= parsed.MaxPrice.Value));

            var candidates = await query
                .Include(x => x.MaDanhMucNavigation)
                .Include(x => x.MaThuongHieuNavigation)
                .Include(x => x.BienTheSanPhams)
                .AsSplitQuery()
                .ToListAsync(ct);

            List<SanPham> results;
            if (parsed.IsPureCategoryQuery && parsed.CategoryIds.Count > 0)
            {
                results = candidates;
            }
            else
            {
                results = candidates
                    .Select(p => new { Product = p, Score = SearchQueryParser.ScoreProduct(p, parsed) })
                    .Where(x => x.Score > 0)
                    .OrderByDescending(x => x.Score)
                    .Select(x => x.Product)
                    .ToList();
            }

            sw.Stop();
            report.HiddenLeakageCount += results.Count(r => r.TrangThaiSanPham == "Ẩn");

            bool passed = s.ExpectZeroResults
                ? results.Count == 0
                : (s.Type == "PureCategory"
                    ? parsed.IsPureCategoryQuery && parsed.CanonicalCategoryKey == s.ExpectedCategoryKey && results.Count > 0
                    : (s.ExpectedCategoryKey == null || parsed.CanonicalCategoryKey == s.ExpectedCategoryKey));

            if (passed) report.PassedScenarios++;

            report.Cases.Add(new SearchBenchmarkCaseResult
            {
                Query = s.Query,
                Type = s.Type,
                Passed = passed,
                ResultCount = results.Count,
                TopResult = results.FirstOrDefault()?.TenSanPham,
                LatencyMs = sw.ElapsedMilliseconds,
                Note = $"Cat={parsed.CanonicalCategoryKey ?? "-"}, Brands={parsed.BrandIds.Count}, MaxP={parsed.MaxPrice?.ToString("N0") ?? "-"}"
            });
        }

        report.PassRatePercent = report.TotalScenarios > 0
            ? Math.Round((double)report.PassedScenarios * 100 / report.TotalScenarios, 2)
            : 0;
        report.AverageLatencyMs = report.Cases.Count > 0
            ? Math.Round(report.Cases.Average(c => c.LatencyMs), 2)
            : 0;

        return report;
    }
}
