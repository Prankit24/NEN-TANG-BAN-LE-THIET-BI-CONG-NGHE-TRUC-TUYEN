using EMua.Data;
using EMua.Models.Database;
using EMua.Services;
using EMua.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using EMua.Areas.Staff.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace EMua.Areas.Staff.Controllers;

public class ProductController : StaffControllerBase
{
    private readonly EMuaDbContext _db;
    private readonly IWebHostEnvironment _environment;
    private readonly IMemoryCache _cache;
    private readonly IUndoDeletionManager _undoManager;
    private readonly IProductImageStorageService _storageService;
    private readonly TelegramNotificationService _telegramService;

    public ProductController(
        EMuaDbContext db,
        IWebHostEnvironment environment,
        IMemoryCache cache,
        IUndoDeletionManager undoManager,
        IProductImageStorageService storageService,
        TelegramNotificationService telegramService)
    {
        _db = db;
        _environment = environment;
        _cache = cache;
        _undoManager = undoManager;
        _storageService = storageService;
        _telegramService = telegramService;
    }

    private void InvalidateProductCache()
    {
        _cache.Remove(AppCacheKeys.Home);
        _cache.Remove(AppCacheKeys.FeaturedProducts);
    }

    public async Task<IActionResult> Index(
        string? q,
        string? status,
        int? brandId,
        int? categoryId,
        string? stockFilter,
        string? sort = "id-asc",
        int page = 1,
        int pageSize = 12,
        string? imageFilter = null,
        string? specsFilter = null)
    {
        var query = _db.SanPhams.AsNoTracking()
            .Include(x => x.MaDanhMucNavigation)
            .Include(x => x.MaThuongHieuNavigation)
            .Include(x => x.BienTheSanPhams)
            .Include(x => x.SanPhamHinhAnhs)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(q))
        {
            var search = q.Trim();
            var searchUpper = search.ToUpperInvariant();

            int? exactProductId = null;
            if (searchUpper.StartsWith("#SP-") || searchUpper.StartsWith("SP-"))
            {
                var numPart = searchUpper.Replace("#SP-", "").Replace("SP-", "").Trim();
                if (int.TryParse(numPart, out var parsed)) exactProductId = parsed;
            }
            else if (int.TryParse(search, out var parsedNum))
            {
                exactProductId = parsedNum;
            }

            var pattern = $"%{search}%";

            query = query.Where(x =>
                (exactProductId.HasValue && x.MaSanPham == exactProductId.Value)
                || (x.TenSanPham != null && EF.Functions.ILike(x.TenSanPham, pattern))
                || (x.MoTa != null && EF.Functions.ILike(x.MoTa, pattern))
                || (x.ThongSoKyThuat != null && EF.Functions.ILike(x.ThongSoKyThuat, pattern)));
        }

        if (!string.IsNullOrWhiteSpace(status) && status != "all")
        {
            query = query.Where(x => x.TrangThaiSanPham == status);
        }

        if (brandId.HasValue && brandId.Value > 0)
        {
            query = query.Where(x => x.MaThuongHieu == brandId.Value);
        }

        if (categoryId.HasValue && categoryId.Value > 0)
        {
            query = query.Where(x => x.MaDanhMuc == categoryId.Value);
        }

        // Lọc tồn kho trực tiếp tại Database bằng sub-query EF Core
        if (!string.IsNullOrWhiteSpace(stockFilter) && stockFilter != "all")
        {
            query = stockFilter switch
            {
                "out" => query.Where(p => !p.BienTheSanPhams.Any() || p.BienTheSanPhams.Sum(b => b.SoLuong) == 0),
                "low" => query.Where(p => p.BienTheSanPhams.Any() && p.BienTheSanPhams.Sum(b => b.SoLuong) > 0 && p.BienTheSanPhams.Sum(b => b.SoLuong) <= 10),
                "in" => query.Where(p => p.BienTheSanPhams.Sum(b => b.SoLuong) > 10),
                _ => query
            };
        }

        // Lọc theo trạng thái hình ảnh tại Database
        if (string.Equals(imageFilter, "missing", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(p => !p.SanPhamHinhAnhs.Any(img => img.DuongDanAnh != null && !img.DuongDanAnh.Contains("no-image"))
                                  && !p.BienTheSanPhams.Any(v => v.HinhAnh != null && !v.HinhAnh.Contains("no-image")));
        }
        else if (string.Equals(imageFilter, "has-image", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(p => p.SanPhamHinhAnhs.Any(img => img.DuongDanAnh != null && !img.DuongDanAnh.Contains("no-image"))
                                  || p.BienTheSanPhams.Any(v => v.HinhAnh != null && !v.HinhAnh.Contains("no-image")));
        }

        // Lọc sản phẩm thiếu thông số kỹ thuật quan trọng (phục vụ Smart Advisor & Knowledge Base)
        if (string.Equals(specsFilter, "missing", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(p =>
                string.IsNullOrWhiteSpace(p.ThongSoKyThuat) ||
                (p.MaDanhMucNavigation != null && p.MaDanhMucNavigation.TenDanhMuc != null &&
                 p.MaDanhMucNavigation.TenDanhMuc.ToLower().Contains("laptop") &&
                 (!p.ThongSoKyThuat.ToLower().Contains("pin") && !p.ThongSoKyThuat.ToLower().Contains("wh") ||
                  !p.ThongSoKyThuat.ToLower().Contains("kg"))));
        }

        // Sắp xếp trực tiếp tại Database (Server-side OrderBy)
        sort = string.IsNullOrWhiteSpace(sort) ? "id-asc" : sort.Trim();
        query = sort switch
        {
            "newest" => query.OrderByDescending(x => x.MaSanPham),
            "name-asc" => query.OrderBy(x => x.TenSanPham).ThenBy(x => x.MaSanPham),
            "name-desc" => query.OrderByDescending(x => x.TenSanPham).ThenBy(x => x.MaSanPham),
            "price-asc" => query.OrderBy(x => x.BienTheSanPhams.Min(b => (decimal?)b.Gia) ?? x.GiaGoc ?? 0).ThenBy(x => x.MaSanPham),
            "price-desc" => query.OrderByDescending(x => x.BienTheSanPhams.Max(b => (decimal?)b.Gia) ?? x.GiaGoc ?? 0).ThenBy(x => x.MaSanPham),
            _ => query.OrderBy(x => x.MaSanPham)
        };

        // Đếm tổng số bản ghi tại Database (không load tất cả vào RAM)
        int totalItems = await query.CountAsync();
        int totalPages = (int)Math.Ceiling(totalItems / (double)pageSize);
        page = Math.Max(1, Math.Min(page, totalPages == 0 ? 1 : totalPages));

        // Phân trang tại Database bằng Skip & Take
        var pagedItems = await query
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        // Đếm số sản phẩm thiếu ảnh & thiếu thông số quan trọng tại Database
        int missingImageCount = await _db.SanPhams.AsNoTracking()
            .CountAsync(p => !p.SanPhamHinhAnhs.Any(img => img.DuongDanAnh != null && !img.DuongDanAnh.Contains("no-image"))
                          && !p.BienTheSanPhams.Any(v => v.HinhAnh != null && !v.HinhAnh.Contains("no-image")));

        int missingSpecsCount = await _db.SanPhams.AsNoTracking()
            .CountAsync(p =>
                string.IsNullOrWhiteSpace(p.ThongSoKyThuat) ||
                (p.MaDanhMucNavigation != null && p.MaDanhMucNavigation.TenDanhMuc != null &&
                 p.MaDanhMucNavigation.TenDanhMuc.ToLower().Contains("laptop") &&
                 (!p.ThongSoKyThuat.ToLower().Contains("pin") && !p.ThongSoKyThuat.ToLower().Contains("wh") ||
                  !p.ThongSoKyThuat.ToLower().Contains("kg"))));

        ViewBag.Search = q;
        ViewBag.Status = status ?? "all";
        ViewBag.BrandId = brandId;
        ViewBag.CategoryId = categoryId;
        ViewBag.StockFilter = stockFilter ?? "all";
        ViewBag.ImageFilter = imageFilter ?? "all";
        ViewBag.SpecsFilter = specsFilter ?? "all";
        ViewBag.MissingImageCount = missingImageCount;
        ViewBag.MissingSpecsCount = missingSpecsCount;
        ViewBag.Sort = sort;
        ViewBag.CurrentPage = page;
        ViewBag.TotalPages = totalPages;
        ViewBag.TotalItems = totalItems;
        ViewBag.PageSize = pageSize;

        ViewBag.Statuses = await _db.SanPhams.AsNoTracking()
            .Where(x => !string.IsNullOrEmpty(x.TrangThaiSanPham))
            .Select(x => x.TrangThaiSanPham!)
            .Distinct()
            .OrderBy(x => x)
            .ToListAsync();

        ViewBag.Brands = await _db.ThuongHieus.AsNoTracking().OrderBy(x => x.TenThuongHieu).ToListAsync();
        ViewBag.Categories = await _db.DanhMucSanPhams.AsNoTracking().OrderBy(x => x.TenDanhMuc).ToListAsync();

        return View(pagedItems);
    }

    [HttpGet]
    public async Task<IActionResult> Create()
    {
        await LoadSelectionsAsync();
        return View(new ProductCreateViewModel { BienThe = [new ProductVariantQuantityViewModel()] });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(ProductCreateViewModel model)
    {
        var allFiles = GetUploadedFiles(model);
        ValidateImages(allFiles, true);
        ValidateBrand(model);

        if (model.BienThe.Count == 0)
            ModelState.AddModelError(nameof(model.BienThe), "Vui lòng nhập ít nhất một biến thể.");

        if (!ModelState.IsValid)
        {
            await LoadSelectionsAsync();
            return View(model);
        }

        var product = new SanPham
        {
            TenSanPham = model.TenSanPham.Trim(),
            MaDanhMuc = model.MaDanhMuc,
            MaThuongHieu = model.MaThuongHieu!.Value,
            GiaGoc = model.GiaGoc,
            BaoHanh = model.BaoHanh?.Trim(),
            MoTa = model.MoTa?.Trim(),
            ThongSoKyThuat = model.ThongSoKyThuat?.Trim(),
            TrangThaiSanPham = "Còn hàng"
        };

        // 1. Lưu toàn bộ danh sách ảnh upload
        string? mainImagePath = null;
        if (allFiles.Count > 0)
        {
            for (int i = 0; i < allFiles.Count; i++)
            {
                var savedPath = await SaveImageAsync(allFiles[i]);
                bool isMain = (i == 0);
                if (isMain) mainImagePath = savedPath;

                product.SanPhamHinhAnhs.Add(new SanPhamHinhAnh
                {
                    DuongDanAnh = savedPath,
                    LaAnhChinh = isMain,
                    ThuTu = i + 1
                });
            }
        }

        AddVariants(product, model.BienThe, mainImagePath);

        _db.SanPhams.Add(product);
        await _db.SaveChangesAsync();

        InvalidateProductCache();

        // Gửi thông báo sản phẩm mới qua Telegram (bất đồng bộ, không làm chậm thao tác lưu)
        var categoryName = model.MaDanhMuc.HasValue
            ? (await _db.DanhMucSanPhams.AsNoTracking().Where(c => c.MaDanhMuc == model.MaDanhMuc.Value).Select(c => c.TenDanhMuc).FirstOrDefaultAsync()) ?? "Chưa phân loại"
            : "Chưa phân loại";
        var brandName = (await _db.ThuongHieus.AsNoTracking().Where(b => b.MaThuongHieu == product.MaThuongHieu).Select(b => b.TenThuongHieu).FirstOrDefaultAsync()) ?? "EMUA";
        var displayPrice = product.BienTheSanPhams.FirstOrDefault()?.Gia ?? product.GiaGoc ?? 0m;
        var creatorName = User.Identity?.Name ?? "Nhân viên";

        _ = Task.Run(() => _telegramService.NotifyNewProductAsync(
            product.MaSanPham,
            product.TenSanPham,
            categoryName,
            brandName,
            displayPrice,
            mainImagePath,
            creatorName));

        TempData["Success"] = "Đã tạo sản phẩm thành công.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetMainImage(int productId, string imageUrl)
    {
        if (string.IsNullOrEmpty(imageUrl))
            return Json(new { success = false, message = "Đường dẫn ảnh không hợp lệ." });

        var product = await _db.SanPhams
            .Include(x => x.SanPhamHinhAnhs)
            .FirstOrDefaultAsync(x => x.MaSanPham == productId);

        if (product == null)
            return Json(new { success = false, message = "Không tìm thấy sản phẩm." });

        foreach (var img in product.SanPhamHinhAnhs)
        {
            img.LaAnhChinh = (img.DuongDanAnh != null && img.DuongDanAnh.Equals(imageUrl, StringComparison.OrdinalIgnoreCase));
        }

        await _db.SaveChangesAsync();
        InvalidateProductCache();
        return Json(new { success = true, message = "Đã cập nhật ảnh chính thành công." });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteImage(int productId, string imageUrl)
    {
        if (string.IsNullOrWhiteSpace(imageUrl))
            return Json(new { success = false, message = "Đường dẫn hình ảnh không hợp lệ." });

        var product = await _db.SanPhams
            .Include(x => x.SanPhamHinhAnhs)
            .Include(x => x.BienTheSanPhams)
            .FirstOrDefaultAsync(x => x.MaSanPham == productId);

        if (product == null)
            return Json(new { success = false, message = "Không tìm thấy sản phẩm." });

        if (product.SanPhamHinhAnhs.Count <= 1)
        {
            return BadRequest(new
            {
                success = false,
                message = "Không thể xóa hình ảnh duy nhất còn lại của sản phẩm. Mỗi sản phẩm cần có ít nhất một hình ảnh."
            });
        }

        var normalizedUrl = imageUrl.Trim().Replace("\\", "/");
        var imgEntity = product.SanPhamHinhAnhs.FirstOrDefault(x =>
            x.DuongDanAnh != null && (
                x.DuongDanAnh.Equals(normalizedUrl, StringComparison.OrdinalIgnoreCase) ||
                x.DuongDanAnh.EndsWith(normalizedUrl, StringComparison.OrdinalIgnoreCase) ||
                normalizedUrl.EndsWith(x.DuongDanAnh, StringComparison.OrdinalIgnoreCase)
            ));

        if (imgEntity == null)
        {
            return NotFound(new { success = false, message = "Không tìm thấy hình ảnh tương ứng trong sản phẩm." });
        }

        bool wasMain = imgEntity.LaAnhChinh;
        int imgId = imgEntity.MaAnh;
        string savedImgUrl = imgEntity.DuongDanAnh!;
        int oldThuTu = imgEntity.ThuTu;

        _db.SanPhamHinhAnhs.Remove(imgEntity);

        foreach (var variant in product.BienTheSanPhams)
        {
            if (!string.IsNullOrEmpty(variant.HinhAnh) && (
                variant.HinhAnh.Equals(normalizedUrl, StringComparison.OrdinalIgnoreCase) ||
                variant.HinhAnh.EndsWith(normalizedUrl, StringComparison.OrdinalIgnoreCase) ||
                normalizedUrl.EndsWith(variant.HinhAnh, StringComparison.OrdinalIgnoreCase)))
            {
                variant.HinhAnh = null;
            }
        }

        var remainingImages = product.SanPhamHinhAnhs.Where(x => x != imgEntity).OrderBy(x => x.ThuTu).ToList();
        if (remainingImages.Count > 0 && (wasMain || !remainingImages.Any(x => x.LaAnhChinh)))
        {
            foreach (var r in remainingImages)
            {
                r.LaAnhChinh = false;
            }
            remainingImages[0].LaAnhChinh = true;
        }

        await _db.SaveChangesAsync();
        InvalidateProductCache();

        var productName = string.IsNullOrWhiteSpace(product.TenSanPham) ? $"Sản phẩm #{product.MaSanPham}" : product.TenSanPham;

        var undoItem = _undoManager.RegisterPendingDeletion(
            DeletionTargetType.ProductImage,
            product.MaSanPham,
            productName,
            $"{savedImgUrl}|{wasMain}|{oldThuTu}",
            User);

        return Json(new
        {
            success = true,
            canUndo = true,
            undoToken = undoItem.Token,
            undoDurationSeconds = 60,
            message = "Đã xóa hình ảnh thành công. Bạn có 60 giây để hoàn tác.",
            newMainImageUrl = remainingImages.FirstOrDefault(x => x.LaAnhChinh)?.DuongDanAnh
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UndoDeleteImage([FromForm] string token)
    {
        if (!_undoManager.TryClaimUndo(token, User, out var item, out var errorMessage))
        {
            return BadRequest(new { success = false, message = errorMessage ?? "Không thể hoàn tác." });
        }

        if (item == null)
        {
            return BadRequest(new { success = false, message = "Không tìm thấy dữ liệu hoàn tác." });
        }

        var product = await _db.SanPhams
            .Include(x => x.SanPhamHinhAnhs)
            .FirstOrDefaultAsync(x => x.MaSanPham == item.EntityId);

        if (product == null)
        {
            return NotFound(new { success = false, message = "Sản phẩm không còn tồn tại." });
        }

        var parts = item.AdditionalData?.Split('|');
        if (parts == null || parts.Length < 3)
        {
            return BadRequest(new { success = false, message = "Dữ liệu phục hồi hình ảnh không hợp lệ." });
        }

        string imgUrl = parts[0];
        bool wasMain = bool.TryParse(parts[1], out var wm) && wm;
        int thuTu = int.TryParse(parts[2], out var tt) ? tt : 1;

        if (!product.SanPhamHinhAnhs.Any(x => x.DuongDanAnh == imgUrl))
        {
            if (wasMain)
            {
                foreach (var img in product.SanPhamHinhAnhs) img.LaAnhChinh = false;
            }

            product.SanPhamHinhAnhs.Add(new SanPhamHinhAnh
            {
                MaSanPham = product.MaSanPham,
                DuongDanAnh = imgUrl,
                LaAnhChinh = wasMain,
                ThuTu = thuTu
            });

            await _db.SaveChangesAsync();
            InvalidateProductCache();
        }

        return Json(new
        {
            success = true,
            message = "Đã hoàn tác và khôi phục hình ảnh sản phẩm thành công.",
            imageUrl = imgUrl,
            isMain = wasMain
        });
    }

    [HttpGet]
    public async Task<IActionResult> Edit(int id, string? returnUrl = null)
    {
        var product = await _db.SanPhams
            .AsNoTracking()
            .Include(x => x.BienTheSanPhams)
            .Include(x => x.SanPhamHinhAnhs)
            .FirstOrDefaultAsync(x => x.MaSanPham == id);

        if (product == null) return NotFound();

        await LoadSelectionsAsync();

        var variantIds = product.BienTheSanPhams.Select(b => b.MaBienThe).ToList();
        var pendingImports = await _db.ChiTietPhieuNhapHangs
            .AsNoTracking()
            .Include(ct => ct.MaPhieuNhapNavigation)
            .Where(ct => variantIds.Contains(ct.MaBienThe) && ct.MaPhieuNhapNavigation.TrangThai == "Chờ duyệt")
            .Select(ct => new { ct.MaBienThe, ct.MaPhieuNhapNavigation.MaChungTu, ct.SoLuongNhap })
            .ToListAsync();

        ViewBag.PendingImports = pendingImports.GroupBy(x => x.MaBienThe).ToDictionary(
            group => group.Key,
            group => string.Join("; ", group.Select(x => $"Phiếu {x.MaChungTu} (+{x.SoLuongNhap})"))
        );

        var editModel = ToEditModel(product);
        editModel.ReturnUrl = returnUrl;
        return View(editModel);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(int id, ProductCreateViewModel model)
    {
        var product = await _db.SanPhams
            .Include(x => x.BienTheSanPhams)
            .Include(x => x.SanPhamHinhAnhs)
            .FirstOrDefaultAsync(x => x.MaSanPham == id);

        if (product == null) return NotFound();

        var allFiles = GetUploadedFiles(model);
        ValidateImages(allFiles, false);
        ValidateBrand(model);

        if (!ModelState.IsValid)
        {
            await LoadSelectionsAsync();
            model.CurrentImageUrl = CurrentImage(product);
            model.CurrentImageUrls = product.SanPhamHinhAnhs.OrderBy(x => x.ThuTu).Select(x => x.DuongDanAnh!).ToList();
            return View(model);
        }

        product.TenSanPham = model.TenSanPham.Trim();
        product.MaDanhMuc = model.MaDanhMuc;
        product.MaThuongHieu = model.MaThuongHieu!.Value;
        product.GiaGoc = model.GiaGoc;
        product.BaoHanh = model.BaoHanh?.Trim();
        product.MoTa = model.MoTa?.Trim();
        product.ThongSoKyThuat = model.ThongSoKyThuat?.Trim();

        // 2. Xử lý lưu thêm ảnh mới upload (nếu có)
        string? newUploadedMainPath = null;
        if (allFiles.Count > 0)
        {
            var placeholderImages = product.SanPhamHinhAnhs
                .Where(x => string.IsNullOrWhiteSpace(x.DuongDanAnh) || x.DuongDanAnh.Contains("no-image", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (placeholderImages.Any())
            {
                _db.SanPhamHinhAnhs.RemoveRange(placeholderImages);
            }

            int currentMaxOrder = product.SanPhamHinhAnhs.Any() ? product.SanPhamHinhAnhs.Max(x => x.ThuTu) : 0;
            for (int i = 0; i < allFiles.Count; i++)
            {
                var savedPath = await SaveImageAsync(allFiles[i]);
                bool isMain = (i == 0 && string.IsNullOrEmpty(model.SelectedMainImageUrl));
                if (isMain) newUploadedMainPath = savedPath;

                product.SanPhamHinhAnhs.Add(new SanPhamHinhAnh
                {
                    DuongDanAnh = savedPath,
                    LaAnhChinh = isMain,
                    ThuTu = currentMaxOrder + i + 1
                });
            }
        }

        // 3. Cập nhật cờ LaAnhChinh theo ảnh mà người dùng đã chọn
        string? activeMainImg = model.SelectedMainImageUrl ?? newUploadedMainPath;
        if (!string.IsNullOrEmpty(activeMainImg) && !activeMainImg.Contains("no-image", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var img in product.SanPhamHinhAnhs)
            {
                img.LaAnhChinh = (img.DuongDanAnh != null && img.DuongDanAnh.Equals(activeMainImg, StringComparison.OrdinalIgnoreCase));
            }
        }
        else
        {
            var realImages = product.SanPhamHinhAnhs
                .Where(x => !string.IsNullOrWhiteSpace(x.DuongDanAnh) && !x.DuongDanAnh.Contains("no-image", StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x.ThuTu)
                .ToList();
            if (realImages.Any() && !realImages.Any(x => x.LaAnhChinh))
            {
                realImages[0].LaAnhChinh = true;
            }
        }

        // Cập nhật biến thể
        var incomingIds = model.BienThe.Where(b => b.MaBienThe > 0).Select(b => b.MaBienThe).ToList();
        var toRemove = product.BienTheSanPhams.Where(b => !incomingIds.Contains(b.MaBienThe)).ToList();
        _db.BienTheSanPhams.RemoveRange(toRemove);

        var fallbackVariantImg = CurrentImage(product);
        if (fallbackVariantImg != null && fallbackVariantImg.Contains("no-image", StringComparison.OrdinalIgnoreCase))
        {
            fallbackVariantImg = null;
        }

        foreach (var vm in model.BienThe)
        {
            if (vm.MaBienThe > 0)
            {
                var existing = product.BienTheSanPhams.FirstOrDefault(b => b.MaBienThe == vm.MaBienThe);
                if (existing != null)
                {
                    existing.MauSac = vm.MauSac?.Trim();
                    existing.PhienBan = vm.PhienBan?.Trim();
                    existing.Gia = vm.Gia;
                    if (!string.IsNullOrEmpty(existing.HinhAnh) && existing.HinhAnh.Contains("no-image", StringComparison.OrdinalIgnoreCase))
                    {
                        existing.HinhAnh = activeMainImg ?? fallbackVariantImg;
                    }
                    existing.TrangThai = string.IsNullOrEmpty(vm.TrangThai) ? (existing.SoLuong > 0 ? "Còn hàng" : "Hết hàng") : vm.TrangThai;
                }
            }
            else
            {
                product.BienTheSanPhams.Add(new BienTheSanPham
                {
                    MauSac = vm.MauSac?.Trim(),
                    PhienBan = vm.PhienBan?.Trim(),
                    Gia = vm.Gia,
                    SoLuong = vm.SoLuong,
                    TrangThai = string.IsNullOrEmpty(vm.TrangThai) ? (vm.SoLuong > 0 ? "Còn hàng" : "Hết hàng") : vm.TrangThai,
                    HinhAnh = activeMainImg ?? fallbackVariantImg
                });
            }
        }

        await _db.SaveChangesAsync();
        InvalidateProductCache();
        TempData["Success"] = "Đã cập nhật sản phẩm thành công.";

        if (!string.IsNullOrWhiteSpace(model.ReturnUrl) && Url.IsLocalUrl(model.ReturnUrl))
        {
            return Redirect(model.ReturnUrl);
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleVisibility(int id)
    {
        var product = await _db.SanPhams.FindAsync(id);
        if (product == null)
        {
            if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
                return Json(new { success = false, message = "Không tìm thấy sản phẩm." });
            return NotFound();
        }

        product.TrangThaiSanPham = (product.TrangThaiSanPham == "Ẩn") ? "Còn hàng" : "Ẩn";
        await _db.SaveChangesAsync();
        InvalidateProductCache();

        var isHidden = product.TrangThaiSanPham == "Ẩn";
        var msg = $"Đã {(isHidden ? "ẩn" : "hiển thị")} sản phẩm #SP-{id:D4}.";
        
        if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
        {
            return Json(new { 
                success = true, 
                message = msg, 
                isHidden = isHidden, 
                status = product.TrangThaiSanPham 
            });
        }

        TempData["Success"] = msg;
        return RedirectToAction(nameof(Index));
    }

    private static List<IFormFile> GetUploadedFiles(ProductCreateViewModel model)
    {
        var list = new List<IFormFile>();
        if (model.ImageFile != null && model.ImageFile.Length > 0)
            list.Add(model.ImageFile);
        if (model.ImageFiles != null)
        {
            foreach (var f in model.ImageFiles)
            {
                if (f != null && f.Length > 0 && !list.Any(x => x.FileName == f.FileName && x.Length == f.Length))
                    list.Add(f);
            }
        }
        return list;
    }

    private void ValidateBrand(ProductCreateViewModel model)
    {
        if (!model.MaThuongHieu.HasValue)
        {
            ModelState.AddModelError(nameof(ProductCreateViewModel.MaThuongHieu), "Vui lòng chọn thương hiệu.");
        }
    }

    private static void AddVariants(SanPham product, List<ProductVariantQuantityViewModel> variants, string? mainImagePath)
    {
        foreach (var item in variants)
        {
            product.BienTheSanPhams.Add(new BienTheSanPham
            {
                MauSac = item.MauSac?.Trim(),
                PhienBan = item.PhienBan?.Trim(),
                Gia = item.Gia,
                SoLuong = item.SoLuong,
                TrangThai = item.SoLuong > 0 ? "Còn hàng" : "Hết hàng",
                HinhAnh = mainImagePath
            });
        }
    }

    private void ValidateImages(List<IFormFile> files, bool isCreate)
    {
        if (isCreate && files.Count == 0)
        {
            ModelState.AddModelError(nameof(ProductCreateViewModel.ImageFile), "Vui lòng chọn ít nhất một ảnh cho sản phẩm.");
            return;
        }

        var allowed = new[] { ".jpg", ".jpeg", ".png", ".webp" };
        foreach (var img in files)
        {
            var ext = Path.GetExtension(img.FileName).ToLowerInvariant();
            if (!allowed.Contains(ext))
            {
                ModelState.AddModelError(nameof(ProductCreateViewModel.ImageFile), $"File {img.FileName} không đúng định dạng JPG, PNG hoặc WEBP.");
            }
            if (img.Length > 5 * 1024 * 1024)
            {
                ModelState.AddModelError(nameof(ProductCreateViewModel.ImageFile), $"File {img.FileName} vượt quá dung lượng 5 MB.");
            }
        }
    }

    private ProductCreateViewModel ToEditModel(SanPham product)
    {
        var mainImg = CurrentImage(product);
        var validImages = product.SanPhamHinhAnhs
            .Where(x => !string.IsNullOrWhiteSpace(x.DuongDanAnh) && !x.DuongDanAnh.Contains("no-image", StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.ThuTu)
            .Select(x => x.DuongDanAnh!)
            .ToList();

        return new ProductCreateViewModel
        {
            TenSanPham = product.TenSanPham ?? string.Empty,
            MaDanhMuc = product.MaDanhMuc,
            MaThuongHieu = product.MaThuongHieu,
            GiaGoc = product.GiaGoc,
            BaoHanh = product.BaoHanh,
            MoTa = product.MoTa,
            ThongSoKyThuat = product.ThongSoKyThuat,
            CurrentImageUrl = mainImg,
            SelectedMainImageUrl = mainImg,
            CurrentImageUrls = validImages,
            BienThe = product.BienTheSanPhams.Select(x => new ProductVariantQuantityViewModel
            {
                MaBienThe = x.MaBienThe,
                MauSac = x.MauSac,
                PhienBan = x.PhienBan,
                Gia = x.Gia,
                SoLuong = x.SoLuong,
                TrangThai = string.IsNullOrEmpty(x.TrangThai) ? "Còn hàng" : x.TrangThai
            }).ToList()
        };
    }

    private static int CountValidImages(SanPham product)
    {
        var urls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (product.SanPhamHinhAnhs != null)
        {
            foreach (var img in product.SanPhamHinhAnhs)
            {
                if (!string.IsNullOrWhiteSpace(img.DuongDanAnh) &&
                    !img.DuongDanAnh.Contains("no-image", StringComparison.OrdinalIgnoreCase))
                {
                    urls.Add(img.DuongDanAnh.Trim());
                }
            }
        }

        if (product.BienTheSanPhams != null)
        {
            foreach (var variant in product.BienTheSanPhams)
            {
                if (!string.IsNullOrWhiteSpace(variant.HinhAnh) &&
                    !variant.HinhAnh.Contains("no-image", StringComparison.OrdinalIgnoreCase))
                {
                    urls.Add(variant.HinhAnh.Trim());
                }
            }
        }

        return urls.Count;
    }

    private static string? CurrentImage(SanPham product) => product.SanPhamHinhAnhs
        .Where(x => !string.IsNullOrWhiteSpace(x.DuongDanAnh) && !x.DuongDanAnh.Contains("no-image", StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(x => x.LaAnhChinh)
        .ThenBy(x => x.ThuTu)
        .Select(x => x.DuongDanAnh)
        .FirstOrDefault()
        ?? product.BienTheSanPhams
        .Where(x => !string.IsNullOrEmpty(x.HinhAnh) && !x.HinhAnh.Contains("no-image", StringComparison.OrdinalIgnoreCase))
        .Select(x => x.HinhAnh)
        .FirstOrDefault();

    private async Task LoadSelectionsAsync()
    {
        ViewBag.Categories = new SelectList(await _db.DanhMucSanPhams.AsNoTracking().OrderBy(x => x.TenDanhMuc).ToListAsync(), "MaDanhMuc", "TenDanhMuc");
        ViewBag.Brands = new SelectList(await _db.ThuongHieus.AsNoTracking().Where(x => x.TrangThai).OrderBy(x => x.TenThuongHieu).ToListAsync(), "MaThuongHieu", "TenThuongHieu");
    }

    private async Task<string> SaveImageAsync(IFormFile image)
    {
        return await _storageService.SaveProductImageAsync(image);
    }

    // =========================================================
    // XUẤT DANH SÁCH SẢN PHẨM & TỒN KHO RA EXCEL (.XLSX)
    // =========================================================
    [HttpGet]
    public async Task<IActionResult> ExportExcel(
        string? q,
        string? status,
        int? brandId,
        int? categoryId,
        string? stockFilter)
    {
        var query = _db.SanPhams.AsNoTracking()
            .Include(x => x.MaDanhMucNavigation)
            .Include(x => x.MaThuongHieuNavigation)
            .Include(x => x.BienTheSanPhams)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(q))
        {
            var search = q.Trim();
            var searchUpper = search.ToUpperInvariant();

            int? exactProductId = null;
            if (searchUpper.StartsWith("#SP-") || searchUpper.StartsWith("SP-"))
            {
                var numPart = searchUpper.Replace("#SP-", "").Replace("SP-", "").Trim();
                if (int.TryParse(numPart, out var parsed)) exactProductId = parsed;
            }
            else if (int.TryParse(search, out var parsedNum))
            {
                exactProductId = parsedNum;
            }

            var pattern = $"%{search}%";
            query = query.Where(x =>
                (exactProductId.HasValue && x.MaSanPham == exactProductId.Value)
                || (x.TenSanPham != null && EF.Functions.ILike(x.TenSanPham, pattern))
                || (x.MoTa != null && EF.Functions.ILike(x.MoTa, pattern)));
        }

        if (!string.IsNullOrWhiteSpace(status) && status != "all")
        {
            query = query.Where(x => x.TrangThaiSanPham == status);
        }

        if (brandId.HasValue && brandId.Value > 0)
        {
            query = query.Where(x => x.MaThuongHieu == brandId.Value);
        }

        if (categoryId.HasValue && categoryId.Value > 0)
        {
            query = query.Where(x => x.MaDanhMuc == categoryId.Value);
        }

        if (!string.IsNullOrWhiteSpace(stockFilter) && stockFilter != "all")
        {
            query = stockFilter switch
            {
                "out" => query.Where(x => !x.BienTheSanPhams.Any() || x.BienTheSanPhams.Sum(b => b.SoLuong) == 0),
                "low" => query.Where(x => x.BienTheSanPhams.Any() && x.BienTheSanPhams.Sum(b => b.SoLuong) > 0 && x.BienTheSanPhams.Sum(b => b.SoLuong) <= 10),
                "in" => query.Where(x => x.BienTheSanPhams.Sum(b => b.SoLuong) > 10),
                _ => query
            };
        }

        var totalMatch = await query.CountAsync();
        var products = await query
            .OrderByDescending(x => x.MaSanPham)
            .Take(1500)
            .ToListAsync();

        var columns = new List<ExcelColumn>
        {
            new() { Header = "Mã SP", Width = 14, Type = ExcelCellType.TextCenter },
            new() { Header = "Tên sản phẩm", Width = 38, Type = ExcelCellType.Text },
            new() { Header = "Danh mục", Width = 22, Type = ExcelCellType.Text },
            new() { Header = "Thương hiệu", Width = 20, Type = ExcelCellType.Text },
            new() { Header = "Số biến thể", Width = 14, Type = ExcelCellType.Number },
            new() { Header = "Tổng tồn kho", Width = 16, Type = ExcelCellType.Number },
            new() { Header = "Giá thấp nhất", Width = 20, Type = ExcelCellType.Currency },
            new() { Header = "Giá cao nhất", Width = 20, Type = ExcelCellType.Currency },
            new() { Header = "Trạng thái hiển thị", Width = 20, Type = ExcelCellType.TextCenter }
        };

        var rows = new List<object?[]>();
        int totalStock = 0;

        foreach (var p in products)
        {
            var variants = p.BienTheSanPhams ?? new List<BienTheSanPham>();
            int sumQuantity = variants.Sum(v => v.SoLuong);
            totalStock += sumQuantity;

            decimal minPrice = variants.Any() ? variants.Min(v => v.Gia) : 0m;
            decimal maxPrice = variants.Any() ? variants.Max(v => v.Gia) : 0m;

            rows.Add(new object?[]
            {
                $"#SP-{p.MaSanPham:D4}",
                p.TenSanPham,
                p.MaDanhMucNavigation?.TenDanhMuc ?? "Chưa phân loại",
                p.MaThuongHieuNavigation?.TenThuongHieu ?? "Chưa có",
                variants.Count,
                sumQuantity,
                minPrice,
                maxPrice,
                p.TrangThaiSanPham ?? "Còn hàng"
            });
        }

        var summary = new object?[]
        {
            "TỔNG CỘNG",
            $"{products.Count} / {totalMatch} sản phẩm",
            null,
            null,
            null,
            totalStock,
            null,
            null,
            null
        };

        var now = OrderRules.VietnamNow();
        var noteCount = totalMatch > products.Count ? $" (Đã xuất {products.Count}/{totalMatch} sản phẩm)" : "";
        var fileBytes = ExcelExportService.CreateWorkbook(
            "BÁO CÁO DANH MỤC SẢN PHẨM & TỒN KHO - EMUA STORE",
            $"Thời gian xuất: {now:dd/MM/yyyy HH:mm} | Bộ lọc tồn kho: {stockFilter ?? "Tất cả"} | Người xuất: {User.Identity?.Name ?? "Nhân viên"}{noteCount}",
            columns,
            rows,
            summary);

        var fileName = $"BaoCao_TonKho_{now:yyyyMMdd_HHmm}.xlsx";
        return File(fileBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
    }
}