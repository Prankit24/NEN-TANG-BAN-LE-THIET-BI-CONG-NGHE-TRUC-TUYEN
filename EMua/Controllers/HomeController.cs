
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EMua.Data;
using EMua.Models.Database;
using EMua.Models.ViewModels;
using EMua.Services;
using EMua.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace EMua.Controllers
{
    public class HomeController : Controller
    {
        private readonly ILogger<HomeController> _logger;
        private readonly EMuaDbContext _db;
        private readonly IMemoryCache _cache;
        private readonly HomeLayoutSettingsService _layoutService;

        public const string HomeCacheKey = AppCacheKeys.Home;
        public const string CategoriesCacheKey = AppCacheKeys.Categories;
        public const string FeaturedProductsCacheKey = AppCacheKeys.FeaturedProducts;

        private static readonly SemaphoreSlim HomeCacheLock =
            new SemaphoreSlim(1, 1);

        private static readonly TimeSpan CacheDuration =
            TimeSpan.FromMinutes(3);

        public HomeController(
            ILogger<HomeController> logger,
            EMuaDbContext db,
            IMemoryCache cache,
            HomeLayoutSettingsService layoutService)
        {
            _logger = logger;
            _db = db;
            _cache = cache;
            _layoutService = layoutService;
        }

        public async Task<IActionResult> Index()
        {
            var stopwatch = Stopwatch.StartNew();

            if (!_cache.TryGetValue(
                HomeCacheKey,
                out HomeViewModel? model) || model == null)
            {
                await HomeCacheLock.WaitAsync(
                    HttpContext.RequestAborted);

                try
                {
                    // Kiểm tra lần hai để tránh nhiều request
                    // cùng truy vấn Supabase khi cache hết hạn.
                    if (!_cache.TryGetValue(
                        HomeCacheKey,
                        out model) || model == null)
                    {
                        _logger.LogInformation(
                            "EMUA HOME: Cache MISS, loading data.");

                        model = await LoadHomeDataAsync();

                        _cache.Set(
                            HomeCacheKey,
                            model,
                            new MemoryCacheEntryOptions
                            {
                                AbsoluteExpirationRelativeToNow =
                                    CacheDuration
                            });
                    }
                }
                finally
                {
                    HomeCacheLock.Release();
                }
            }
            else
            {
                _logger.LogDebug("EMUA HOME: Cache HIT.");
            }

            stopwatch.Stop();

            _logger.LogInformation(
                "EMUA HOME: Data ready in {Elapsed}ms",
                stopwatch.ElapsedMilliseconds);

            return View(model!);
        }

        /// <summary>
        /// Cache danh mục sản phẩm trong IMemoryCache (thời gian lưu 30 phút, sliding 10 phút)
        /// </summary>
        public async Task<List<DanhMucSanPham>> GetCachedCategoriesAsync()
        {
            if (!_cache.TryGetValue(CategoriesCacheKey, out List<DanhMucSanPham>? categories) || categories == null)
            {
                categories = await _db.DanhMucSanPhams
                    .AsNoTracking()
                    .Where(x =>
                        x.TrangThaiDanhMuc == null ||
                        x.TrangThaiDanhMuc != "Ẩn")
                    .OrderBy(x => x.TenDanhMuc)
                    .ToListAsync();

                _cache.Set(
                    CategoriesCacheKey,
                    categories,
                    new MemoryCacheEntryOptions
                    {
                        AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(30),
                        SlidingExpiration = TimeSpan.FromMinutes(10)
                    });
            }

            return categories;
        }

        /// <summary>
        /// Cache danh sách Sản phẩm nổi bật trang chủ trong IMemoryCache (thời gian lưu 10 phút, sliding 5 phút)
        /// </summary>
        public async Task<List<SanPham>> GetCachedFeaturedProductsAsync()
        {
            if (!_cache.TryGetValue(FeaturedProductsCacheKey, out List<SanPham>? featuredProducts) || featuredProducts == null)
            {
                var baseQuery = _db.SanPhams
                    .AsNoTracking()
                    .Where(x =>
                        x.TrangThaiSanPham == null ||
                        x.TrangThaiSanPham != "Ẩn");

                var availableQuery = baseQuery
                    .Where(x =>
                        x.BienTheSanPhams.Any(v =>
                            v.SoLuong > 0 &&
                            v.TrangThai == "Còn hàng"));

                var sanPhamNoiBatIds = await availableQuery
                    .OrderByDescending(x =>
                        x.BienTheSanPhams.SelectMany(v => v.ChiTietDonHangs).Count() * 5 +
                        x.DanhGiaSanPhams.Count(r => r.TrangThai == true) * 3 +
                        x.BienTheSanPhams.Sum(v => v.SoLuong))
                    .ThenByDescending(x => x.MaSanPham)
                    .Select(x => x.MaSanPham)
                    .Take(12)
                    .ToListAsync();

                featuredProducts = await LoadProductsByIdsAsync(sanPhamNoiBatIds);

                _cache.Set(
                    FeaturedProductsCacheKey,
                    featuredProducts,
                    new MemoryCacheEntryOptions
                    {
                        AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10),
                        SlidingExpiration = TimeSpan.FromMinutes(5)
                    });
            }

            return featuredProducts;
        }

        private async Task<List<SanPham>> LoadProductsByIdsAsync(List<int> productIds)
        {
            if (productIds == null || productIds.Count == 0)
                return new List<SanPham>();

            var rawProducts = await _db.SanPhams
                .AsNoTracking()
                .AsSplitQuery()
                .Where(x => productIds.Contains(x.MaSanPham))
                .Select(x => new
                {
                    x.MaSanPham,
                    x.TenSanPham,
                    x.GiaGoc,
                    x.MaThuongHieu,
                    x.MaDanhMuc,
                    ThuongHieuTen = x.MaThuongHieuNavigation != null ? x.MaThuongHieuNavigation.TenThuongHieu : null,
                    DanhMucTen = x.MaDanhMucNavigation != null ? x.MaDanhMucNavigation.TenDanhMuc : null,
                    MainImage = x.SanPhamHinhAnhs
                        .Where(img => !string.IsNullOrEmpty(img.DuongDanAnh))
                        .OrderByDescending(img => img.LaAnhChinh)
                        .ThenBy(img => img.ThuTu)
                        .Select(img => img.DuongDanAnh)
                        .FirstOrDefault(),
                    Variants = x.BienTheSanPhams
                        .Select(v => new
                        {
                            v.MaBienThe,
                            v.Gia,
                            v.PhienBan,
                            v.MauSac,
                            v.HinhAnh,
                            v.SoLuong,
                            v.TrangThai
                        })
                        .ToList()
                })
                .ToListAsync();

            var productsDict = rawProducts.Select(item => new SanPham
            {
                MaSanPham = item.MaSanPham,
                TenSanPham = item.TenSanPham,
                GiaGoc = item.GiaGoc,
                MaThuongHieu = item.MaThuongHieu,
                MaDanhMuc = item.MaDanhMuc,
                MaThuongHieuNavigation = new ThuongHieu
                {
                    MaThuongHieu = item.MaThuongHieu,
                    TenThuongHieu = item.ThuongHieuTen ?? "EMUA"
                },
                MaDanhMucNavigation = item.MaDanhMuc.HasValue
                    ? new DanhMucSanPham
                    {
                        MaDanhMuc = item.MaDanhMuc.Value,
                        TenDanhMuc = item.DanhMucTen
                    }
                    : null,
                SanPhamHinhAnhs = string.IsNullOrEmpty(item.MainImage)
                    ? new List<SanPhamHinhAnh>()
                    : new List<SanPhamHinhAnh>
                    {
                        new() { DuongDanAnh = item.MainImage, LaAnhChinh = true, ThuTu = 1, MaSanPham = item.MaSanPham }
                    },
                BienTheSanPhams = item.Variants.Select(v => new BienTheSanPham
                {
                    MaBienThe = v.MaBienThe,
                    MaSanPham = item.MaSanPham,
                    Gia = v.Gia,
                    PhienBan = v.PhienBan,
                    MauSac = v.MauSac,
                    HinhAnh = v.HinhAnh,
                    SoLuong = v.SoLuong,
                    TrangThai = v.TrangThai
                }).ToList()
            }).ToDictionary(x => x.MaSanPham);

            return productIds
                .Where(id => productsDict.ContainsKey(id))
                .Select(id => productsDict[id])
                .ToList();
        }

        private async Task<HomeViewModel> LoadHomeDataAsync()
        {
            var totalTimer = Stopwatch.StartNew();
            var stepTimer = Stopwatch.StartNew();

            // Tối ưu hóa: Kiểm tra cấu hình bố cục trang chủ để không truy vấn các section bị tắt
            var layoutConfig = _layoutService.Get();
            var enabledSections = layoutConfig.Sections
                .Where(s => s.IsEnabled)
                .Select(s => s.SectionKey)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            bool needFlashSale = enabledSections.Contains("flash_sale");
            bool needFeatured = enabledSections.Contains("featured_products");
            bool needCategories = enabledSections.Contains("categories") || enabledSections.Contains("hero");
            bool needBrands = enabledSections.Contains("brands");

            var baseQuery = _db.SanPhams
                .AsNoTracking()
                .Where(x =>
                    x.TrangThaiSanPham == null ||
                    x.TrangThaiSanPham != "Ẩn");

            var availableQuery = baseQuery
                .Where(x =>
                    x.BienTheSanPhams.Any(v =>
                        v.SoLuong > 0 &&
                        v.TrangThai == "Còn hàng"));

            var flashSaleIds = new List<int>();
            long tFlashSale = 0;
            if (needFlashSale)
            {
                // 1. Flash Sale: Lấy tối đa 5 sản phẩm đang giảm giá sâu nhất (GiaGoc > GiaBan)
                stepTimer.Restart();
                flashSaleIds = await availableQuery
                    .Where(x => x.GiaGoc.HasValue && x.GiaGoc.Value > 0 &&
                                x.BienTheSanPhams.Any(v => v.SoLuong > 0 && v.TrangThai == "Còn hàng" && v.Gia < x.GiaGoc.Value))
                    .OrderByDescending(x => (x.GiaGoc!.Value - x.BienTheSanPhams.Where(v => v.SoLuong > 0 && v.TrangThai == "Còn hàng").Min(v => v.Gia)) / x.GiaGoc!.Value)
                    .ThenByDescending(x => x.MaSanPham)
                    .Select(x => x.MaSanPham)
                    .Take(5)
                    .ToListAsync();

                if (flashSaleIds.Count < 5)
                {
                    var extraFlash = await availableQuery
                        .Where(x => !flashSaleIds.Contains(x.MaSanPham))
                        .OrderBy(x => x.BienTheSanPhams.Where(v => v.SoLuong > 0 && v.TrangThai == "Còn hàng").Min(v => v.Gia))
                        .Select(x => x.MaSanPham)
                        .Take(5 - flashSaleIds.Count)
                        .ToListAsync();
                    flashSaleIds.AddRange(extraFlash);
                }
                tFlashSale = stepTimer.ElapsedMilliseconds;
            }

            var sanPhamNoiBatIds = new List<int>();
            long tFeatured = 0;
            if (needFeatured)
            {
                // 2. Sản phẩm nổi bật: 8 sản phẩm (2 hàng x 4 cột) có lượt bán / đánh giá cao, loại trừ các ID ở Flash Sale.
                stepTimer.Restart();
                var featuredQuery = availableQuery.Where(x => !flashSaleIds.Contains(x.MaSanPham));

                sanPhamNoiBatIds = await featuredQuery
                    .OrderByDescending(x =>
                        x.BienTheSanPhams.SelectMany(v => v.ChiTietDonHangs).Count() * 5 +
                        x.DanhGiaSanPhams.Count(r => r.TrangThai == true) * 3 +
                        x.BienTheSanPhams.Sum(v => v.SoLuong))
                    .ThenByDescending(x => x.MaSanPham)
                    .Select(x => x.MaSanPham)
                    .Take(8)
                    .ToListAsync();

                if (sanPhamNoiBatIds.Count < 8)
                {
                    var extraFeatured = await availableQuery
                        .Where(x => !sanPhamNoiBatIds.Contains(x.MaSanPham) && !flashSaleIds.Contains(x.MaSanPham))
                        .OrderByDescending(x => x.BienTheSanPhams.Sum(v => v.SoLuong))
                        .ThenByDescending(x => x.MaSanPham)
                        .Select(x => x.MaSanPham)
                        .Take(8 - sanPhamNoiBatIds.Count)
                        .ToListAsync();
                    sanPhamNoiBatIds.AddRange(extraFeatured);
                }
                tFeatured = stepTimer.ElapsedMilliseconds;
            }

            // 3. Best Choice & Sản phẩm mới chỉ tải khi cần thiết
            var bestChoiceIds = new List<int>();
            var sanPhamMoiIds = new List<int>();
            long tBestChoice = 0;
            long tNew = 0;

            // 5. Tải chi tiết sản phẩm theo ID (projection tối ưu)
            stepTimer.Restart();
            var allProductIds = flashSaleIds
                .Concat(sanPhamNoiBatIds)
                .Concat(bestChoiceIds)
                .Concat(sanPhamMoiIds)
                .Distinct()
                .ToList();

            var allProducts = await LoadProductsByIdsAsync(allProductIds);
            var productDictionary = allProducts.ToDictionary(x => x.MaSanPham);

            var flashSale = flashSaleIds
                .Where(id => productDictionary.ContainsKey(id))
                .Select(id => productDictionary[id])
                .ToList();

            var sanPhamNoiBat = sanPhamNoiBatIds
                .Where(id => productDictionary.ContainsKey(id))
                .Select(id => productDictionary[id])
                .ToList();

            var bestChoice = bestChoiceIds
                .Where(id => productDictionary.ContainsKey(id))
                .Select(id => productDictionary[id])
                .ToList();

            var sanPhamMoi = sanPhamMoiIds
                .Where(id => productDictionary.ContainsKey(id))
                .Select(id => productDictionary[id])
                .ToList();

            var tProducts = stepTimer.ElapsedMilliseconds;

            // 6. Danh mục (IMemoryCache) và thương hiệu
            stepTimer.Restart();
            var danhMucs = needCategories ? await GetCachedCategoriesAsync() : new List<DanhMucSanPham>();

            var thuongHieus = needBrands ? await _db.ThuongHieus
                .AsNoTracking()
                .Where(x => x.TrangThai)
                .ToListAsync() : new List<ThuongHieu>();
            var tMeta = stepTimer.ElapsedMilliseconds;

            totalTimer.Stop();

            _logger.LogInformation(
                "EMUA HOME: DB load finished in {Elapsed}ms (Feat: {TFeat}ms, New: {TNew}ms, Flash: {TFlash}ms, Best: {TBest}ms, Products: {TProd}ms, Meta: {TMeta}ms).",
                totalTimer.ElapsedMilliseconds,
                tFeatured,
                tNew,
                tFlashSale,
                tBestChoice,
                tProducts,
                tMeta);

            return new HomeViewModel
            {
                SanPhamMoi = sanPhamMoi,
                SanPhamNoiBat = sanPhamNoiBat,
                FlashSale = flashSale,
                BestChoice = bestChoice,
                DanhMucs = danhMucs,
                ThuongHieus = thuongHieus
            };
        }

        [HttpGet]
        [Route("chinh-sach-bao-mat")]
        public IActionResult Privacy()
        {
            return View();
        }

        [HttpGet]
        [Route("dieu-khoan-su-dung")]
        public IActionResult Terms()
        {
            return View();
        }

        [HttpGet]
        [Route("chinh-sach-cookie")]
        public IActionResult Cookies()
        {
            return View();
        }

        [ResponseCache(
            Duration = 0,
            Location = ResponseCacheLocation.None,
            NoStore = true)]
        public IActionResult Error()
        {
            return View(new ErrorViewModel
            {
                RequestId = Activity.Current?.Id
                            ?? HttpContext.TraceIdentifier
            });
        }

        public IActionResult StoreLocations()
        {
            return View();
        }

        public IActionResult Franchise()
        {
            return View();
        }
    }
}
