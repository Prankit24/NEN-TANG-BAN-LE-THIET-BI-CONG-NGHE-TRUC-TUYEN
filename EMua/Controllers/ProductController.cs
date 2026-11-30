
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using EMua.Data;
using EMua.Helpers;
using EMua.Models.Database;
using EMua.Services;
using EMua.ViewModels;

namespace EMua.Controllers
{
    public class ProductController : Controller
    {
        private readonly EMuaDbContext _db;
        private readonly IMemoryCache _cache;

        public const string CategoriesCacheKey = AppCacheKeys.Categories;
        public const string BrandsCacheKey = AppCacheKeys.Brands;

        public ProductController(EMuaDbContext db, IMemoryCache cache)
        {
            _db = db;
            _cache = cache;
        }

        // =====================================================
        // YÊU THÍCH SẢN PHẨM
        // =====================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Favorite(int productId)
        {
            if (User.Identity?.IsAuthenticated != true ||
                !int.TryParse(
                    User.FindFirstValue(ClaimTypes.NameIdentifier),
                    out var userId))
            {
                var returnUrl = Url.Action(
                    nameof(Details),
                    "Product",
                    new { id = productId });

                return RedirectToAction(
                    "Login", "Auth", new { returnUrl });
            }

            bool productExists = await _db.SanPhams
                .AnyAsync(x =>
                    x.MaSanPham == productId &&
                    (x.TrangThaiSanPham == null ||
                     x.TrangThaiSanPham != "Ẩn"));

            if (!productExists)
                return NotFound();

            int exists = await _db.Database
                .SqlQuery<int>($@"
                    SELECT COUNT(*)::int AS ""Value""
                    FROM public.yeuthich
                    WHERE manguoidung = {userId}
                      AND masanpham = {productId}")
                .FirstOrDefaultAsync();

            if (exists > 0)
            {
                await _db.Database.ExecuteSqlInterpolatedAsync($@"
                    DELETE FROM public.yeuthich
                    WHERE manguoidung = {userId}
                      AND masanpham = {productId}");

                TempData["Success"] =
                    "Đã bỏ sản phẩm khỏi danh sách yêu thích.";
            }
            else
            {
                await _db.Database.ExecuteSqlInterpolatedAsync($@"
                    INSERT INTO public.yeuthich
                        (manguoidung, masanpham, ngaythem)
                    VALUES
                        ({userId}, {productId}, LOCALTIMESTAMP)
                    ON CONFLICT (manguoidung, masanpham)
                    DO NOTHING");

                TempData["Success"] =
                    "Đã lưu sản phẩm vào danh sách yêu thích.";
            }

            return RedirectToAction(
                nameof(Details), new { id = productId });
        }

        // =====================================================
        // DANH SÁCH - TÌM KIẾM - LỌC - SẮP XẾP
        // =====================================================
        [HttpGet]
        public async Task<IActionResult> Index(
            string? category,
            int? brandId,
            string? keyword,
            string? sort,
            int? categoryId,
            string? priceRange,
            decimal? minPrice,
            decimal? maxPrice,
            bool? sale = null,
            int page = 1,
            int pageSize = 20)
        {
            category = category?.Trim();
            keyword = keyword?.Trim();
            sort = sort?.Trim();
            priceRange = priceRange?.Trim();

            page = Math.Max(1, page);
            pageSize = pageSize <= 0 ? 20 : Math.Clamp(pageSize, 8, 100);

            var query = _db.SanPhams
                .AsNoTracking()
                .Where(x =>
                    x.TrangThaiSanPham == null ||
                    x.TrangThaiSanPham != "Ẩn")
                .AsQueryable();

            if (sale == true || sort == "sale")
            {
                query = query.Where(x =>
                    x.GiaGoc.HasValue && x.GiaGoc.Value > 0 &&
                    x.BienTheSanPhams.Any(v => v.SoLuong > 0 && v.Gia < x.GiaGoc.Value));
            }

            // Tìm kiếm không phân biệt chữ hoa/thường.
            if (!string.IsNullOrWhiteSpace(keyword))
            {
                query = query.Where(x =>
                    x.TenSanPham != null &&
                    EF.Functions.ILike(
                        x.TenSanPham,
                        "%" + keyword + "%"));
            }

            // Đọc danh mục từ IMemoryCache, đồng bộ liên kết Header với dropdown.
            if (!_cache.TryGetValue(CategoriesCacheKey, out List<DanhMucSanPham>? categories) || categories == null)
            {
                categories = await _db.DanhMucSanPhams
                    .AsNoTracking()
                    .Where(x => x.TrangThaiDanhMuc == null || x.TrangThaiDanhMuc != "Ẩn")
                    .OrderBy(x => x.TenDanhMuc)
                    .ToListAsync();

                _cache.Set(CategoriesCacheKey, categories, new MemoryCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(30),
                    SlidingExpiration = TimeSpan.FromMinutes(10)
                });
            }

            if (!categoryId.HasValue && !string.IsNullOrWhiteSpace(category))
            {
                var key = category.ToLowerInvariant();
                string[] aliases = key switch
                {
                    "laptop" => new[] { "laptop" },
                    "dienthoai" => new[] { "điện thoại", "smartphone", "phone" },
                    "tablet" => new[] { "máy tính bảng", "tablet", "ipad" },
                    "gaming" => new[] { "gaming", "game" },
                    "phukien" => new[] { "phụ kiện", "accessory" },
                    "amthanh" => new[] { "âm thanh", "tai nghe", "loa", "audio" },
                    "thietbithongminh" => new[] { "thiết bị thông minh", "smart", "đồng hồ" },
                    _ => new[] { category }
                };

                var matchedCategory = categories.FirstOrDefault(x =>
                    x.TenDanhMuc != null && aliases.Any(a =>
                        x.TenDanhMuc.Contains(a, StringComparison.OrdinalIgnoreCase)));

                if (matchedCategory != null)
                    categoryId = matchedCategory.MaDanhMuc;
                else
                    query = query.Where(x => false);
            }

            if (categoryId.HasValue)
                query = query.Where(x => x.MaDanhMuc == categoryId.Value);

            // Lọc thương hiệu.
            if (brandId.HasValue)
            {
                query = query.Where(x =>
                    x.MaThuongHieu == brandId.Value);
            }

            // Lọc theo khoảng giá linh hoạt
            if (!string.IsNullOrWhiteSpace(priceRange))
            {
                switch (priceRange.ToLowerInvariant())
                {
                    case "under-5m":
                        query = query.Where(x =>
                            x.BienTheSanPhams.Any(v => v.SoLuong > 0 && v.Gia < 5000000) ||
                            (x.GiaGoc.HasValue && x.GiaGoc.Value < 5000000));
                        break;
                    case "5m-15m":
                        query = query.Where(x =>
                            x.BienTheSanPhams.Any(v => v.SoLuong > 0 && v.Gia >= 5000000 && v.Gia <= 15000000) ||
                            (x.GiaGoc.HasValue && x.GiaGoc.Value >= 5000000 && x.GiaGoc.Value <= 15000000));
                        break;
                    case "15m-30m":
                        query = query.Where(x =>
                            x.BienTheSanPhams.Any(v => v.SoLuong > 0 && v.Gia > 15000000 && v.Gia <= 30000000) ||
                            (x.GiaGoc.HasValue && x.GiaGoc.Value > 15000000 && x.GiaGoc.Value <= 30000000));
                        break;
                    case "over-30m":
                        query = query.Where(x =>
                            x.BienTheSanPhams.Any(v => v.SoLuong > 0 && v.Gia > 30000000) ||
                            (x.GiaGoc.HasValue && x.GiaGoc.Value > 30000000));
                        break;
                }
            }
            else
            {
                if (minPrice.HasValue && minPrice.Value > 0)
                {
                    query = query.Where(x =>
                        x.BienTheSanPhams.Any(v => v.SoLuong > 0 && v.Gia >= minPrice.Value) ||
                        (x.GiaGoc.HasValue && x.GiaGoc.Value >= minPrice.Value));
                }
                if (maxPrice.HasValue && maxPrice.Value > 0)
                {
                    query = query.Where(x =>
                        x.BienTheSanPhams.Any(v => v.SoLuong > 0 && v.Gia <= maxPrice.Value) ||
                        (x.GiaGoc.HasValue && x.GiaGoc.Value <= maxPrice.Value));
                }
            }

            // Sắp xếp theo giá của biến thể còn hàng.
            switch (sort)
            {
                case "price-asc":
                    query = query.OrderBy(x =>
                        x.BienTheSanPhams
                            .Where(v => v.SoLuong > 0)
                            .Select(v => (decimal?)v.Gia)
                            .Min()
                        ?? x.GiaGoc
                        ?? 0);
                    break;

                case "price-desc":
                    query = query.OrderByDescending(x =>
                        x.BienTheSanPhams
                            .Where(v => v.SoLuong > 0)
                            .Select(v => (decimal?)v.Gia)
                            .Min()
                        ?? x.GiaGoc
                        ?? 0);
                    break;

                case "name-asc":
                    query = query.OrderBy(x => x.TenSanPham);
                    break;

                case "name-desc":
                    query = query.OrderByDescending(
                        x => x.TenSanPham);
                    break;

                case "sale":
                    query = query.OrderByDescending(x =>
                        x.GiaGoc.HasValue
                            ? (x.GiaGoc.Value - x.BienTheSanPhams.Where(v => v.SoLuong > 0).Min(v => v.Gia))
                            : 0);
                    break;

                case "popular":
                case "featured":
                    query = query.OrderByDescending(x =>
                        x.BienTheSanPhams.SelectMany(v => v.ChiTietDonHangs).Count() * 5 +
                        x.DanhGiaSanPhams.Count(r => r.TrangThai == true) * 3 +
                        x.BienTheSanPhams.Sum(v => v.SoLuong))
                        .ThenByDescending(x => x.MaSanPham);
                    break;

                case "newest":
                default:
                    query = query.OrderByDescending(
                        x => x.MaSanPham);
                    break;
            }

            var totalItems = await query.CountAsync();
            var totalPages = (int)Math.Ceiling((double)totalItems / pageSize);
            if (totalPages > 0 && page > totalPages) page = totalPages;

            ViewBag.Category = category;
            ViewBag.CategoryId = categoryId;
            ViewBag.BrandId = brandId;
            ViewBag.Keyword = keyword;
            ViewBag.Sort = sort;
            ViewBag.Sale = sale;
            ViewBag.PriceRange = priceRange;
            ViewBag.CurrentPage = page;
            ViewBag.TotalPages = totalPages;
            ViewBag.TotalItems = totalItems;
            ViewBag.PageSize = pageSize;

            ViewBag.Categories = categories;

            if (!_cache.TryGetValue(BrandsCacheKey, out List<ThuongHieu>? brands) || brands == null)
            {
                brands = await _db.ThuongHieus
                    .AsNoTracking()
                    .Where(x => x.TrangThai)
                    .OrderBy(x => x.TenThuongHieu)
                    .ToListAsync();

                _cache.Set(BrandsCacheKey, brands, new MemoryCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(30),
                    SlidingExpiration = TimeSpan.FromMinutes(10)
                });
            }

            ViewBag.Brands = brands;

            var products = await query
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Include(x => x.MaDanhMucNavigation)
                .Include(x => x.MaThuongHieuNavigation)
                .Include(x => x.BienTheSanPhams)
                .Include(x => x.SanPhamHinhAnhs)
                .AsSplitQuery()
                .ToListAsync();

            // AJAX chỉ trả HTML danh sách, không render Layout/Header/Footer.
            if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
                return PartialView("_ProductList", products);

            return View(products);
        }

        // =====================================================
        // TÌM KIẾM TỪ HEADER
        // =====================================================
        [HttpGet]
        public IActionResult Search(string? keyword)
        {
            return RedirectToAction(
                nameof(Index), new { keyword });
        }

        // =====================================================
        // GỢI Ý TÌM KIẾM NHANH (LIVE SEARCH SUGGESTIONS)
        // =====================================================
        [HttpGet]
        public async Task<IActionResult> SearchSuggestions(string? term)
        {
            if (string.IsNullOrWhiteSpace(term) || term.Trim().Length < 2)
            {
                return Json(Array.Empty<object>());
            }

            var cleanTerm = term.Trim();
            var pattern = $"%{cleanTerm}%";

            // Lấy top 8 sản phẩm đang kinh doanh khớp với từ khóa
            var matchedProducts = await _db.SanPhams
                .AsNoTracking()
                .Where(x => (x.TrangThaiSanPham == null || x.TrangThaiSanPham != "Ẩn")
                            && x.TenSanPham != null
                            && EF.Functions.ILike(x.TenSanPham, pattern))
                .Include(x => x.BienTheSanPhams)
                .Include(x => x.SanPhamHinhAnhs)
                .OrderByDescending(x => x.BienTheSanPhams.Sum(v => v.SoLuong))
                .ThenByDescending(x => x.MaSanPham)
                .Take(8)
                .ToListAsync();

            var results = matchedProducts.Select(p =>
            {
                var availableVariants = p.BienTheSanPhams
                    .Where(v => v.SoLuong > 0 && v.Gia > 0)
                    .OrderBy(v => v.Gia)
                    .ToList();

                var defaultVariant = availableVariants.FirstOrDefault() ?? p.BienTheSanPhams.FirstOrDefault();
                var price = defaultVariant?.Gia ?? p.GiaGoc ?? 0;
                var rawImage = ImageUrlHelper.ResolveProductImage(p, defaultVariant, checkPhysicalFile: true);
                var imageUrl = (string.IsNullOrWhiteSpace(rawImage) || rawImage.Contains("no-image", StringComparison.OrdinalIgnoreCase) || rawImage == ImageUrlHelper.DefaultPlaceholderSvg)
                    ? "/images/no-image.png"
                    : rawImage;

                return new
                {
                    id = p.MaSanPham,
                    tenSanPham = p.TenSanPham ?? "Sản phẩm",
                    gia = price,
                    giaFormat = price > 0 ? $"{price:N0} đ" : "Liên hệ",
                    hinhAnh = imageUrl,
                    url = Url.Action("Details", "Product", new { id = p.MaSanPham })
                };
            });

            return Json(results);
        }

        // =====================================================
        // CHI TIẾT SẢN PHẨM
        // =====================================================
        [HttpGet]
        public async Task<IActionResult> Details(int id)
        {
            try
            {
                var product = await _db.SanPhams
                    .AsNoTracking()
                    .Include(x => x.MaDanhMucNavigation)
                    .Include(x => x.MaThuongHieuNavigation)
                    .Include(x => x.BienTheSanPhams)
                    .Include(x => x.SanPhamHinhAnhs)
                    .AsSplitQuery()
                    .FirstOrDefaultAsync(x => x.MaSanPham == id);

                if (product == null ||
                    string.Equals(product.TrangThaiSanPham, "Ẩn", StringComparison.OrdinalIgnoreCase))
                {
                    return NotFound();
                }

                var productVariants = product.BienTheSanPhams ?? new List<BienTheSanPham>();

                var variants = productVariants
                    .OrderByDescending(v =>
                        v.SoLuong > 0 &&
                        v.Gia > 0 &&
                        (string.IsNullOrWhiteSpace(v.TrangThai) ||
                         string.Equals(v.TrangThai, "Còn hàng", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(v.TrangThai, "Active", StringComparison.OrdinalIgnoreCase)))
                    .ThenBy(v => v.Gia)
                    .ThenBy(v => v.MaBienThe)
                    .ToList();

                var defaultVariant = variants.FirstOrDefault() ?? productVariants.FirstOrDefault();

                // Lọc danh sách ảnh thật của sản phẩm, đưa ảnh chính (LaChinh == true) lên đầu
                var allImages = new List<string>();

                var productImages = (product.SanPhamHinhAnhs ?? new List<SanPhamHinhAnh>())
                    .OrderByDescending(x => x.LaAnhChinh == true)
                    .ThenBy(x => x.ThuTu)
                    .ToList();

                bool IsPlaceholder(string? s)
                {
                    if (string.IsNullOrWhiteSpace(s)) return true;
                    if (s == ImageUrlHelper.DefaultPlaceholderSvg) return true;
                    if (s.Contains("no-image", StringComparison.OrdinalIgnoreCase)) return true;
                    if (s.Contains("EMUA%20TECH%20STORE", StringComparison.OrdinalIgnoreCase)) return true;
                    if (s.Contains("EMUA TECH STORE", StringComparison.OrdinalIgnoreCase)) return true;
                    return false;
                }

                foreach (var image in productImages)
                {
                    if (string.IsNullOrWhiteSpace(image?.DuongDanAnh)) continue;
                    var raw = image.DuongDanAnh.Trim();
                    if (IsPlaceholder(raw)) continue;

                    var url = ImageUrlHelper.FixImageUrl(raw, checkPhysicalFile: true);
                    if (IsPlaceholder(url)) continue;

                    if (!allImages.Contains(url, StringComparer.OrdinalIgnoreCase))
                    {
                        allImages.Add(url);
                    }
                }

                // Bổ sung ảnh từ các biến thể (nếu có ảnh riêng và chưa có trong danh sách)
                foreach (var variant in variants)
                {
                    if (string.IsNullOrWhiteSpace(variant?.HinhAnh)) continue;
                    var raw = variant.HinhAnh.Trim();
                    if (IsPlaceholder(raw)) continue;

                    var url = ImageUrlHelper.FixImageUrl(raw, checkPhysicalFile: true);
                    if (IsPlaceholder(url)) continue;

                    if (!allImages.Contains(url, StringComparer.OrdinalIgnoreCase))
                    {
                        allImages.Add(url);
                    }
                }

                // Xác định ảnh chính: Nếu có ảnh thật, lấy luôn ảnh thật đầu tiên.
                // Nếu hoàn toàn không có ảnh thật nào, mới dùng fallback resolveImage hoặc /images/no-image.webp
                string resolvedMainImage;
                if (allImages.Count > 0)
                {
                    resolvedMainImage = allImages[0];
                }
                else
                {
                    resolvedMainImage = ImageUrlHelper.ResolveProductImage(product, defaultVariant, checkPhysicalFile: true);
                    if (IsPlaceholder(resolvedMainImage))
                    {
                        resolvedMainImage = "/images/no-image.webp";
                    }
                    allImages.Add(resolvedMainImage);
                }

                // Thống kê đánh giá trực tiếp tại database (không tải toàn bộ vào RAM)
                var starGroups = await _db.DanhGiaSanPhams
                    .AsNoTracking()
                    .Where(r => r.MaSanPham == id && r.TrangThai == true && r.SoLuongSao.HasValue)
                    .GroupBy(r => r.SoLuongSao!.Value)
                    .Select(g => new { Star = g.Key, Count = g.Count() })
                    .ToListAsync();

                var starCounts = new Dictionary<int, int> { { 5, 0 }, { 4, 0 }, { 3, 0 }, { 2, 0 }, { 1, 0 } };
                foreach (var g in starGroups)
                {
                    var clamped = Math.Clamp(g.Star, 1, 5);
                    starCounts[clamped] += g.Count;
                }

                var totalReviews = starCounts.Values.Sum();
                decimal averageRating = totalReviews > 0
                    ? Math.Round((decimal)starCounts.Sum(kv => kv.Key * kv.Value) / totalReviews, 1)
                    : 0m;
                int positiveRate = totalReviews > 0
                    ? (int)Math.Round((starCounts[5] + starCounts[4]) * 100.0 / totalReviews)
                    : 0;

                var reviewsWithImagesCount = 0;
                try
                {
                    reviewsWithImagesCount = await _db.DanhGiaSanPhams
                        .AsNoTracking()
                        .Where(r => r.MaSanPham == id && r.TrangThai == true && r.HinhAnhDanhGias.Any())
                        .CountAsync();
                }
                catch
                {
                    // Fallback an toàn khi database chưa chạy migration Phase 2 (chưa có bảng hinhanhdanhgia)
                    reviewsWithImagesCount = 0;
                }

                var initialReviews = await QueryProductReviewsAsync(id, rating: null, sort: "newest", page: 1, pageSize: 5, hasImages: null);

                var viewModel = new ProductDetailsViewModel
                {
                    ProductId = product.MaSanPham,
                    Name = product.TenSanPham ?? "Sản phẩm",
                    Category = product.MaDanhMucNavigation?.TenDanhMuc ?? "Công nghệ",
                    Brand = product.MaThuongHieuNavigation?.TenThuongHieu ?? "EMUA",

                    Price = defaultVariant?.Gia
                        ?? product.GiaGoc
                        ?? 0,

                    Stock = (defaultVariant != null &&
                            (string.IsNullOrWhiteSpace(defaultVariant.TrangThai) ||
                             string.Equals(defaultVariant.TrangThai, "Còn hàng", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(defaultVariant.TrangThai, "Active", StringComparison.OrdinalIgnoreCase)))
                        ? Math.Max(0, defaultVariant.SoLuong)
                        : 0,

                    ImageUrl = resolvedMainImage,
                    ImageUrls = allImages,
                    DefaultVariantId = defaultVariant?.MaBienThe ?? 0,

                    Description = product.MoTa,
                    Specifications = product.ThongSoKyThuat,
                    Warranty = product.BaoHanh,

                    Variants = variants.Select(v =>
                    {
                        var varImg = ImageUrlHelper.FixImageUrl(v.HinhAnh, checkPhysicalFile: true);
                        if (IsPlaceholder(varImg))
                        {
                            varImg = resolvedMainImage;
                        }
                        var labelParts = new[] { v.MauSac, v.PhienBan }
                            .Where(s => !string.IsNullOrWhiteSpace(s))
                            .ToList();
                        return new ProductVariantViewModel
                        {
                            VariantId = v.MaBienThe,
                            Label = labelParts.Count > 0 ? string.Join(" / ", labelParts) : "Mặc định",
                            Price = v.Gia,
                            Stock = (string.IsNullOrWhiteSpace(v.TrangThai) ||
                                     string.Equals(v.TrangThai, "Còn hàng", StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(v.TrangThai, "Active", StringComparison.OrdinalIgnoreCase))
                                ? Math.Max(0, v.SoLuong)
                                : 0,
                            ImageUrl = varImg
                        };
                    }).ToList(),

                    Reviews = initialReviews.Items,
                    AverageRating = averageRating,
                    TotalReviews = totalReviews,
                    ReviewsWithImagesCount = reviewsWithImagesCount,
                    PositiveRate = positiveRate,
                    StarCounts = starCounts
                };

                ViewBag.IsFavorited = false;

                if (User.Identity?.IsAuthenticated == true &&
                    int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var currentUserId))
                {
                    try
                    {
                        ViewBag.IsFavorited = await _db.Database
                            .SqlQuery<int>($@"
                                SELECT COUNT(*)::int AS ""Value""
                                FROM public.yeuthich
                                WHERE manguoidung = {currentUserId}
                                  AND masanpham = {id}")
                            .FirstOrDefaultAsync() > 0;
                    }
                    catch
                    {
                        ViewBag.IsFavorited = false;
                    }
                }

                return View("~/Views/Product/Details.cshtml", viewModel);
            }
            catch (Exception ex)
            {
                // Ghi log dự phòng nếu có lỗi phát sinh để không làm trắng trang
                return StatusCode(500, $"Đã xảy ra lỗi khi tải chi tiết sản phẩm #{id}: {ex.Message}");
            }
        }

        // =====================================================
        // AJAX LỌC / SẮP XẾP / PHÂN TRANG ĐÁNH GIÁ SẢN PHẨM
        // =====================================================
        [HttpGet]
        public async Task<IActionResult> GetReviews(
            int productId,
            int? rating = null,
            string? sort = "newest",
            int page = 1,
            int pageSize = 5,
            bool? hasImages = null)
        {
            if (productId <= 0)
                return BadRequest(new { success = false, message = "Mã sản phẩm không hợp lệ." });

            var result = await QueryProductReviewsAsync(productId, rating, sort, page, pageSize, hasImages);
            return Json(new
            {
                success = true,
                totalFiltered = result.TotalCount,
                page = result.Page,
                hasMore = result.HasMore,
                reviews = result.Items.Select(r => new
                {
                    reviewId = r.ReviewId,
                    customerName = r.CustomerName,
                    rating = r.Rating,
                    comment = r.Comment,
                    createdAt = r.CreatedAt?.ToString("dd/MM/yyyy") ?? "",
                    updatedAt = r.UpdatedAt?.ToString("dd/MM/yyyy"),
                    variantLabel = r.VariantLabel,
                    isVerifiedPurchase = r.IsVerifiedPurchase,
                    images = r.Images.Select(img => new
                    {
                        imageId = img.ImageId,
                        imageUrl = img.ImageUrl,
                        thumbnailUrl = img.ThumbnailUrl
                    })
                })
            });
        }

        private async Task<(List<ProductReviewViewModel> Items, int TotalCount, int Page, bool HasMore)> QueryProductReviewsAsync(
            int productId,
            int? rating,
            string? sort,
            int page,
            int pageSize,
            bool? hasImages = null)
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 20);

            var query = _db.DanhGiaSanPhams
                .AsNoTracking()
                .Where(r => r.MaSanPham == productId && r.TrangThai == true);

            if (rating.HasValue && rating.Value is >= 1 and <= 5)
            {
                query = query.Where(r => r.SoLuongSao == rating.Value);
            }

            if (hasImages == true)
            {
                query = query.Where(r => r.HinhAnhDanhGias.Any());
            }

            query = sort switch
            {
                "oldest" => query.OrderBy(r => r.NgayDanhGia ?? DateTime.MinValue).ThenBy(r => r.MaDanhGia),
                "highest" => query.OrderByDescending(r => r.SoLuongSao ?? 0).ThenByDescending(r => r.NgayDanhGia ?? DateTime.MinValue),
                "lowest" => query.OrderBy(r => r.SoLuongSao ?? 0).ThenByDescending(r => r.NgayDanhGia ?? DateTime.MinValue),
                _ => query.OrderByDescending(r => r.NgayDanhGia ?? DateTime.MinValue).ThenByDescending(r => r.MaDanhGia)
            };

            var totalCount = 0;
            var rawList = new List<(int MaDanhGia, string? CustomerName, int? SoLuongSao, string? BinhLuan, DateTime? NgayDanhGia, DateTime? NgayChinhSua, int? MaDonHang, List<ReviewImageItemViewModel> Images)>();

            try
            {
                totalCount = await query.CountAsync();

                var queryList = await query
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .Select(r => new
                    {
                        r.MaDanhGia,
                        CustomerName = r.MaNguoiDungNavigation != null ? r.MaNguoiDungNavigation.TenNguoiDung : null,
                        r.SoLuongSao,
                        r.BinhLuan,
                        r.NgayDanhGia,
                        r.NgayChinhSua,
                        r.MaDonHang,
                        Images = r.HinhAnhDanhGias
                            .OrderBy(h => h.ThuTu)
                            .Select(h => new ReviewImageItemViewModel
                            {
                                ImageId = h.MaHinhAnh,
                                ImageUrl = h.DuongDanAnh,
                                ThumbnailUrl = h.ThumbnailUrl ?? h.DuongDanAnh
                            })
                            .ToList()
                    })
                    .ToListAsync();

                foreach (var item in queryList)
                {
                    rawList.Add((item.MaDanhGia, item.CustomerName, item.SoLuongSao, item.BinhLuan, item.NgayDanhGia, item.NgayChinhSua, item.MaDonHang, item.Images));
                }
            }
            catch
            {
                // Fallback an toàn khi database chưa có bảng hinhanhdanhgia hoặc cột ngaychinhsua:
                // truy vấn chỉ các trường cơ bản vốn có trong schema cũ
                var baseQuery = _db.DanhGiaSanPhams
                    .AsNoTracking()
                    .Where(r => r.MaSanPham == productId && r.TrangThai == true);

                if (rating.HasValue && rating.Value is >= 1 and <= 5)
                {
                    baseQuery = baseQuery.Where(r => r.SoLuongSao == rating.Value);
                }

                baseQuery = sort switch
                {
                    "oldest" => baseQuery.OrderBy(r => r.NgayDanhGia ?? DateTime.MinValue).ThenBy(r => r.MaDanhGia),
                    "highest" => baseQuery.OrderByDescending(r => r.SoLuongSao ?? 0).ThenByDescending(r => r.NgayDanhGia ?? DateTime.MinValue),
                    "lowest" => baseQuery.OrderBy(r => r.SoLuongSao ?? 0).ThenByDescending(r => r.NgayDanhGia ?? DateTime.MinValue),
                    _ => baseQuery.OrderByDescending(r => r.NgayDanhGia ?? DateTime.MinValue).ThenByDescending(r => r.MaDanhGia)
                };

                totalCount = await baseQuery.CountAsync();
                var fallbackList = await baseQuery
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .Select(r => new
                    {
                        r.MaDanhGia,
                        CustomerName = r.MaNguoiDungNavigation != null ? r.MaNguoiDungNavigation.TenNguoiDung : null,
                        r.SoLuongSao,
                        r.BinhLuan,
                        r.NgayDanhGia,
                        r.MaDonHang
                    })
                    .ToListAsync();

                foreach (var item in fallbackList)
                {
                    rawList.Add((item.MaDanhGia, item.CustomerName, item.SoLuongSao, item.BinhLuan, item.NgayDanhGia, null, item.MaDonHang, new List<ReviewImageItemViewModel>()));
                }
            }

            // Lấy tên biến thể đã mua trong 1 truy vấn batch
            var orderIds = rawList
                .Where(x => x.MaDonHang.HasValue)
                .Select(x => x.MaDonHang!.Value)
                .Distinct()
                .ToList();

            var variantLabels = new Dictionary<int, string>();
            if (orderIds.Count > 0)
            {
                var orderVariants = await _db.ChiTietDonHangs
                    .AsNoTracking()
                    .Where(ct => orderIds.Contains(ct.MaDonHang) && ct.MaBienTheNavigation.MaSanPham == productId)
                    .Select(ct => new
                    {
                        ct.MaDonHang,
                        ct.MaBienTheNavigation.MauSac,
                        ct.MaBienTheNavigation.PhienBan
                    })
                    .ToListAsync();

                foreach (var ov in orderVariants)
                {
                    if (!variantLabels.ContainsKey(ov.MaDonHang))
                    {
                        var lbl = string.Join(" / ", new[] { ov.MauSac, ov.PhienBan }.Where(s => !string.IsNullOrWhiteSpace(s)));
                        if (!string.IsNullOrWhiteSpace(lbl))
                            variantLabels[ov.MaDonHang] = lbl;
                    }
                }
            }

            var items = rawList.Select(r => new ProductReviewViewModel
            {
                ReviewId = r.MaDanhGia,
                CustomerName = string.IsNullOrWhiteSpace(r.CustomerName) ? "Khách hàng EMUA" : r.CustomerName,
                Rating = Math.Clamp(r.SoLuongSao.GetValueOrDefault(5), 1, 5),
                Comment = r.BinhLuan,
                CreatedAt = r.NgayDanhGia,
                UpdatedAt = r.NgayChinhSua,
                VariantLabel = r.MaDonHang.HasValue && variantLabels.TryGetValue(r.MaDonHang.Value, out var lbl) ? lbl : null,
                IsVerifiedPurchase = r.MaDonHang.HasValue,
                Images = r.Images
            }).ToList();

            bool hasMore = page * pageSize < totalCount;
            return (items, totalCount, page, hasMore);
        }

        // =====================================================
        // DANH MỤC THEO ID
        // =====================================================
        [HttpGet]
        public async Task<IActionResult> Category(int id)
        {
            bool exists = await _db.DanhMucSanPhams
                .AsNoTracking()
                .AnyAsync(x => x.MaDanhMuc == id);

            if (!exists)
                return NotFound();

            return RedirectToAction(
                nameof(Index), new { categoryId = id });
        }

        // =====================================================
        // THƯƠNG HIỆU THEO ID
        // =====================================================
        [HttpGet]
        public async Task<IActionResult> Brand(int id)
        {
            bool exists = await _db.ThuongHieus
                .AsNoTracking()
                .AnyAsync(x => x.MaThuongHieu == id);

            if (!exists)
                return NotFound();

            return RedirectToAction(
                nameof(Index), new { brandId = id });
        }
    }
}
