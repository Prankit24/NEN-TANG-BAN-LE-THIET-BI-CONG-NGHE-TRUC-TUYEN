using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using EMua.Data;
using EMua.Helpers;
using EMua.Models.Database;
using EMua.Services;
using EMua.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EMua.Controllers
{
    [Authorize]
    public class ReviewController : Controller
    {
        private readonly EMuaDbContext _context;
        private readonly IReviewImageStorageService _imageService;

        public ReviewController(EMuaDbContext context, IReviewImageStorageService imageService)
        {
            _context = context;
            _imageService = imageService;
        }

        private int CurrentUserId() =>
            int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : 0;

        private bool IsAjaxRequest() =>
            string.Equals(Request.Headers["X-Requested-With"], "XMLHttpRequest", StringComparison.OrdinalIgnoreCase) ||
            Request.Headers["Accept"].Any(a => a != null && a.Contains("application/json", StringComparison.OrdinalIgnoreCase));

        private async Task<DonHang?> LoadOwnedOrderAsync(int orderId, int userId)
        {
            if (orderId <= 0 || userId <= 0) return null;

            return await _context.DonHangs
                .AsNoTracking()
                .Include(o => o.ChiTietDonHangs)
                    .ThenInclude(ct => ct.MaBienTheNavigation)
                        .ThenInclude(v => v.MaSanPhamNavigation)
                            .ThenInclude(p => p.SanPhamHinhAnhs)
                .Include(o => o.ThanhToans)
                .Include(o => o.LichSuVanChuyens)
                .AsSplitQuery()
                .FirstOrDefaultAsync(o => o.MaDonHang == orderId && o.MaNguoiDung == userId);
        }

        private static ReviewCreateViewModel BuildFormModel(
            DonHang donHang,
            ChiTietDonHang item,
            ReviewEligibilityResult eligibility,
            DanhGiaSanPham? existingReview = null)
        {
            var variant = item.MaBienTheNavigation;
            var product = variant.MaSanPhamNavigation;
            var variantLabel = string.Join(" / ",
                new[] { variant.MauSac, variant.PhienBan }.Where(s => !string.IsNullOrWhiteSpace(s)));

            var existingImages = existingReview?.HinhAnhDanhGias?
                .OrderBy(h => h.ThuTu)
                .Select(h => new ReviewImageItemViewModel
                {
                    ImageId = h.MaHinhAnh,
                    ImageUrl = h.DuongDanAnh,
                    ThumbnailUrl = h.ThumbnailUrl ?? h.DuongDanAnh
                })
                .ToList() ?? [];

            return new ReviewCreateViewModel
            {
                ReviewId = existingReview?.MaDanhGia ?? 0,
                IsEditMode = existingReview != null,
                ProductId = variant.MaSanPham,
                OrderId = donHang.MaDonHang,
                OrderDetailId = item.MaChiTietDonHang,
                ProductName = product.TenSanPham ?? "Sản phẩm",
                VariantLabel = string.IsNullOrWhiteSpace(variantLabel) ? "Mặc định" : variantLabel,
                ProductImageUrl = ImageUrlHelper.ResolveProductImage(product, variant, checkPhysicalFile: true),
                ReviewDeadline = eligibility.ReviewDeadline,
                RemainingText = eligibility.RemainingText,
                Rating = existingReview?.SoLuongSao ?? 0,
                Comment = existingReview?.BinhLuan ?? string.Empty,
                ExistingImages = existingImages
            };
        }

        // =========================================================================
        // 1. GET: /Review/Create?productId=...&orderId=...
        // =========================================================================
        [HttpGet]
        public async Task<IActionResult> Create(int productId, int orderId)
        {
            var userId = CurrentUserId();
            var donHang = await LoadOwnedOrderAsync(orderId, userId);

            if (donHang == null)
            {
                TempData["Error"] = "Không tìm thấy đơn hàng hoặc bạn không có quyền đánh giá đơn hàng này.";
                return RedirectToAction("Index", "Order");
            }

            var orderItem = donHang.ChiTietDonHangs
                .FirstOrDefault(ct => ct.MaBienTheNavigation.MaSanPham == productId);

            if (orderItem == null)
            {
                TempData["Error"] = "Sản phẩm không thuộc đơn hàng này.";
                return RedirectToAction("Details", "Order", new { id = orderId });
            }

            var existingInOrder = await _context.DanhGiaSanPhams
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.MaDonHang == orderId && r.MaSanPham == productId && r.MaNguoiDung == userId);

            var eligibility = ReviewRules.Evaluate(
                donHang,
                donHang.LichSuVanChuyens,
                donHang.ThanhToans,
                alreadyReviewedInOrder: existingInOrder != null);

            if (existingInOrder != null)
            {
                if (eligibility.CanEdit)
                    return RedirectToAction(nameof(Edit), new { id = existingInOrder.MaDanhGia });

                TempData["Error"] = eligibility.ReasonMessage;
                return RedirectToAction("Details", "Order", new { id = orderId });
            }

            if (!eligibility.CanCreate)
            {
                TempData["Error"] = eligibility.ReasonMessage;
                return RedirectToAction("Details", "Order", new { id = orderId });
            }

            var model = BuildFormModel(donHang, orderItem, eligibility);
            return View(model);
        }

        // =========================================================================
        // 2. POST: /Review/Create
        // =========================================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(30 * 1024 * 1024)] // 5 ảnh × 5MB + form overhead
        public async Task<IActionResult> Create(ReviewCreateViewModel model, List<IFormFile>? Images)
        {
            var userId = CurrentUserId();
            var donHang = await LoadOwnedOrderAsync(model.OrderId, userId);

            if (donHang == null)
            {
                const string err = "Không tìm thấy đơn hàng hoặc bạn không có quyền đánh giá đơn hàng này.";
                if (IsAjaxRequest()) return Json(new { success = false, message = err });
                TempData["Error"] = err;
                return RedirectToAction("Index", "Order");
            }

            var orderItem = donHang.ChiTietDonHangs
                .FirstOrDefault(ct => ct.MaBienTheNavigation.MaSanPham == model.ProductId);

            if (orderItem == null)
            {
                const string err = "Sản phẩm không thuộc đơn hàng này.";
                if (IsAjaxRequest()) return Json(new { success = false, message = err });
                TempData["Error"] = err;
                return RedirectToAction("Details", "Order", new { id = model.OrderId });
            }

            var alreadyInOrder = await _context.DanhGiaSanPhams
                .AsNoTracking()
                .AnyAsync(r => r.MaDonHang == model.OrderId && r.MaSanPham == model.ProductId && r.MaNguoiDung == userId);

            var eligibility = ReviewRules.Evaluate(
                donHang,
                donHang.LichSuVanChuyens,
                donHang.ThanhToans,
                alreadyReviewedInOrder: alreadyInOrder);

            if (!eligibility.CanCreate)
            {
                if (IsAjaxRequest()) return Json(new { success = false, message = eligibility.ReasonMessage });
                TempData["Error"] = eligibility.ReasonMessage;
                return RedirectToAction("Details", "Order", new { id = model.OrderId });
            }

            model.Comment = model.Comment?.Trim() ?? string.Empty;
            if (!ModelState.IsValid)
            {
                if (IsAjaxRequest())
                {
                    var firstErr = ModelState.Values.SelectMany(v => v.Errors).FirstOrDefault()?.ErrorMessage
                                   ?? "Dữ liệu đánh giá không hợp lệ.";
                    return Json(new { success = false, message = firstErr });
                }

                var hydrated = BuildFormModel(donHang, orderItem, eligibility);
                hydrated.Rating = model.Rating;
                hydrated.Comment = model.Comment;
                return View(hydrated);
            }

            // Validate số lượng ảnh tại server
            var validImages = Images?.Where(f => f != null && f.Length > 0).ToList() ?? [];
            if (validImages.Count > ReviewImageStorageService.MaxImagesPerReview)
            {
                var msg = $"Tối đa {ReviewImageStorageService.MaxImagesPerReview} hình ảnh cho mỗi đánh giá.";
                if (IsAjaxRequest()) return Json(new { success = false, message = msg });
                TempData["Error"] = msg;
                return View(BuildFormModel(donHang, orderItem, eligibility));
            }

            // Kiểm tra ràng buộc UQ cũ: 1 user/product (trước migration)
            var reviewedEarlierOrder = await _context.DanhGiaSanPhams
                .AsNoTracking()
                .AnyAsync(r => r.MaNguoiDung == userId && r.MaSanPham == model.ProductId
                            && (r.MaChiTietDonHang == null)); // chỉ kiểm tra nếu chưa có MaChiTietDonHang

            if (reviewedEarlierOrder && orderItem.MaChiTietDonHang <= 0)
            {
                const string dupMsg = "Bạn đã đánh giá sản phẩm này ở một đơn hàng trước đó.";
                if (IsAjaxRequest()) return Json(new { success = false, message = dupMsg });
                TempData["Error"] = dupMsg;
                return RedirectToAction("Details", "Order", new { id = model.OrderId });
            }

            // Upload ảnh trước (nếu có)
            List<UploadedReviewImage> uploaded = [];
            if (validImages.Count > 0)
            {
                try
                {
                    var validationError = await _imageService.ValidateBatchAsync(validImages);
                    if (validationError != null)
                    {
                        if (IsAjaxRequest()) return Json(new { success = false, message = validationError });
                        TempData["Error"] = validationError;
                        return View(BuildFormModel(donHang, orderItem, eligibility));
                    }
                    uploaded = await _imageService.UploadBatchAsync(validImages);
                }
                catch (Exception)
                {
                    var msg = "Không thể tải ảnh lên. Vui lòng thử lại.";
                    // Log ex in production — skipped for brevity
                    if (IsAjaxRequest()) return Json(new { success = false, message = msg });
                    TempData["Error"] = msg;
                    return View(BuildFormModel(donHang, orderItem, eligibility));
                }
            }

            var danhGia = new DanhGiaSanPham
            {
                MaSanPham = model.ProductId,
                MaDonHang = model.OrderId,
                MaChiTietDonHang = orderItem.MaChiTietDonHang > 0 ? orderItem.MaChiTietDonHang : null,
                MaNguoiDung = userId,
                SoLuongSao = Math.Clamp(model.Rating, 1, 5),
                BinhLuan = model.Comment,
                NgayDanhGia = OrderRules.VietnamNow(),
                TrangThai = true
            };

            try
            {
                _context.DanhGiaSanPhams.Add(danhGia);
                await _context.SaveChangesAsync(); // lấy MaDanhGia

                // Lưu ảnh sau khi có MaDanhGia
                if (uploaded.Count > 0)
                {
                    for (int i = 0; i < uploaded.Count; i++)
                    {
                        var img = uploaded[i];
                        _context.HinhAnhDanhGias.Add(new HinhAnhDanhGia
                        {
                            MaDanhGia = danhGia.MaDanhGia,
                            DuongDanAnh = img.PublicUrl,
                            ThumbnailUrl = img.ThumbnailUrl,
                            StorageKey = img.StorageKey,
                            ThuTu = i,
                            NgayTao = OrderRules.VietnamNow()
                        });
                    }
                    await _context.SaveChangesAsync();
                }
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg && pg.SqlState == "23505")
            {
                // Rollback ảnh đã upload
                if (uploaded.Count > 0) await _imageService.CleanupBatchAsync(uploaded);

                const string dupErr = "Đánh giá cho sản phẩm này đã được ghi nhận trước đó.";
                if (IsAjaxRequest()) return Json(new { success = false, message = dupErr });
                TempData["Error"] = dupErr;
                return RedirectToAction("Details", "Order", new { id = model.OrderId });
            }
            catch
            {
                if (uploaded.Count > 0) await _imageService.CleanupBatchAsync(uploaded);
                throw;
            }

            const string okMsg = "Cảm ơn bạn đã gửi đánh giá cho sản phẩm!";
            if (IsAjaxRequest())
            {
                return Json(new
                {
                    success = true,
                    message = okMsg,
                    redirectUrl = Url.Action("Details", "Order", new { id = model.OrderId })
                });
            }

            TempData["Success"] = okMsg;
            return RedirectToAction("Details", "Order", new { id = model.OrderId });
        }

        // =========================================================================
        // 3. GET: /Review/Edit/{id}
        // =========================================================================
        [HttpGet]
        public async Task<IActionResult> Edit(int id)
        {
            var userId = CurrentUserId();
            var review = await _context.DanhGiaSanPhams
                .Include(r => r.HinhAnhDanhGias)
                .FirstOrDefaultAsync(r => r.MaDanhGia == id && r.MaNguoiDung == userId);

            if (review == null || !review.MaDonHang.HasValue || !review.MaSanPham.HasValue)
            {
                TempData["Error"] = "Không tìm thấy đánh giá hoặc bạn không có quyền chỉnh sửa.";
                return RedirectToAction("Index", "Order");
            }

            var donHang = await LoadOwnedOrderAsync(review.MaDonHang.Value, userId);
            if (donHang == null)
            {
                TempData["Error"] = "Không tìm thấy đơn hàng liên quan.";
                return RedirectToAction("Index", "Order");
            }

            var orderItem = donHang.ChiTietDonHangs
                .FirstOrDefault(ct => ct.MaBienTheNavigation.MaSanPham == review.MaSanPham.Value);

            if (orderItem == null)
            {
                TempData["Error"] = "Không tìm thấy thông tin sản phẩm trong đơn hàng.";
                return RedirectToAction("Details", "Order", new { id = donHang.MaDonHang });
            }

            var eligibility = ReviewRules.Evaluate(
                donHang,
                donHang.LichSuVanChuyens,
                donHang.ThanhToans,
                alreadyReviewedInOrder: true);

            if (!eligibility.CanEdit)
            {
                TempData["Error"] = eligibility.ReasonMessage;
                return RedirectToAction("Details", "Order", new { id = donHang.MaDonHang });
            }

            var model = BuildFormModel(donHang, orderItem, eligibility, review);
            return View("Create", model);
        }

        // =========================================================================
        // 4. POST: /Review/Edit
        // =========================================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(30 * 1024 * 1024)]
        public async Task<IActionResult> Edit(ReviewCreateViewModel model, List<IFormFile>? NewImages, List<int>? RemovedImageIds)
        {
            var userId = CurrentUserId();
            var review = await _context.DanhGiaSanPhams
                .Include(r => r.HinhAnhDanhGias)
                .FirstOrDefaultAsync(r => r.MaDanhGia == model.ReviewId && r.MaNguoiDung == userId);

            if (review == null || !review.MaDonHang.HasValue || !review.MaSanPham.HasValue)
            {
                const string err = "Không tìm thấy đánh giá hoặc bạn không có quyền chỉnh sửa.";
                if (IsAjaxRequest()) return Json(new { success = false, message = err });
                TempData["Error"] = err;
                return RedirectToAction("Index", "Order");
            }

            var donHang = await LoadOwnedOrderAsync(review.MaDonHang.Value, userId);
            if (donHang == null)
            {
                const string err = "Không tìm thấy đơn hàng liên quan.";
                if (IsAjaxRequest()) return Json(new { success = false, message = err });
                TempData["Error"] = err;
                return RedirectToAction("Index", "Order");
            }

            var orderItem = donHang.ChiTietDonHangs
                .FirstOrDefault(ct => ct.MaBienTheNavigation.MaSanPham == review.MaSanPham.Value);

            var eligibility = ReviewRules.Evaluate(
                donHang,
                donHang.LichSuVanChuyens,
                donHang.ThanhToans,
                alreadyReviewedInOrder: true);

            if (!eligibility.CanEdit)
            {
                if (IsAjaxRequest()) return Json(new { success = false, message = eligibility.ReasonMessage });
                TempData["Error"] = eligibility.ReasonMessage;
                return RedirectToAction("Details", "Order", new { id = donHang.MaDonHang });
            }

            model.Comment = model.Comment?.Trim() ?? string.Empty;
            if (!ModelState.IsValid)
            {
                if (IsAjaxRequest())
                {
                    var firstErr = ModelState.Values.SelectMany(v => v.Errors).FirstOrDefault()?.ErrorMessage
                                   ?? "Dữ liệu đánh giá không hợp lệ.";
                    return Json(new { success = false, message = firstErr });
                }

                if (orderItem != null)
                {
                    var hydrated = BuildFormModel(donHang, orderItem, eligibility, review);
                    hydrated.Rating = model.Rating;
                    hydrated.Comment = model.Comment;
                    return View("Create", hydrated);
                }
                return RedirectToAction("Details", "Order", new { id = donHang.MaDonHang });
            }

            // Kiểm tra tổng số ảnh sau khi xóa + thêm
            var existingImages = review.HinhAnhDanhGias?.ToList() ?? [];
            var validRemovedIds = RemovedImageIds?.Where(rid => existingImages.Any(h => h.MaHinhAnh == rid)).ToList() ?? [];
            var validNewImages = NewImages?.Where(f => f != null && f.Length > 0).ToList() ?? [];
            var remainingCount = existingImages.Count - validRemovedIds.Count + validNewImages.Count;

            if (remainingCount > ReviewImageStorageService.MaxImagesPerReview)
            {
                var msg = $"Tối đa {ReviewImageStorageService.MaxImagesPerReview} hình ảnh. Hiện tại sẽ có {remainingCount} ảnh.";
                if (IsAjaxRequest()) return Json(new { success = false, message = msg });
                TempData["Error"] = msg;
                if (orderItem != null) return View("Create", BuildFormModel(donHang, orderItem, eligibility, review));
                return RedirectToAction("Details", "Order", new { id = donHang.MaDonHang });
            }

            // Upload ảnh mới TRƯỚC
            List<UploadedReviewImage> uploaded = [];
            if (validNewImages.Count > 0)
            {
                try
                {
                    var validationError = await _imageService.ValidateBatchAsync(validNewImages);
                    if (validationError != null)
                    {
                        if (IsAjaxRequest()) return Json(new { success = false, message = validationError });
                        TempData["Error"] = validationError;
                        if (orderItem != null) return View("Create", BuildFormModel(donHang, orderItem, eligibility, review));
                        return RedirectToAction("Details", "Order", new { id = donHang.MaDonHang });
                    }
                    uploaded = await _imageService.UploadBatchAsync(validNewImages);
                }
                catch
                {
                    if (uploaded.Count > 0) await _imageService.CleanupBatchAsync(uploaded);
                    const string uploadErr = "Không thể tải ảnh lên. Vui lòng thử lại.";
                    if (IsAjaxRequest()) return Json(new { success = false, message = uploadErr });
                    TempData["Error"] = uploadErr;
                    if (orderItem != null) return View("Create", BuildFormModel(donHang, orderItem, eligibility, review));
                    return RedirectToAction("Details", "Order", new { id = donHang.MaDonHang });
                }
            }

            try
            {
                // Xóa ảnh cũ được chỉ định
                var toDeleteRows = existingImages.Where(h => validRemovedIds.Contains(h.MaHinhAnh)).ToList();
                var storageKeysToDelete = toDeleteRows.Select(h => h.StorageKey ?? h.DuongDanAnh).ToList();
                _context.HinhAnhDanhGias.RemoveRange(toDeleteRows);

                // Thêm ảnh mới
                int nextOrder = existingImages.Where(h => !validRemovedIds.Contains(h.MaHinhAnh))
                                              .Select(h => h.ThuTu)
                                              .DefaultIfEmpty(-1).Max() + 1;
                for (int i = 0; i < uploaded.Count; i++)
                {
                    var img = uploaded[i];
                    _context.HinhAnhDanhGias.Add(new HinhAnhDanhGia
                    {
                        MaDanhGia = review.MaDanhGia,
                        DuongDanAnh = img.PublicUrl,
                        ThumbnailUrl = img.ThumbnailUrl,
                        StorageKey = img.StorageKey,
                        ThuTu = nextOrder + i,
                        NgayTao = OrderRules.VietnamNow()
                    });
                }

                // Cập nhật nội dung đánh giá
                review.SoLuongSao = Math.Clamp(model.Rating, 1, 5);
                review.BinhLuan = model.Comment;
                review.NgayChinhSua = OrderRules.VietnamNow();

                await _context.SaveChangesAsync();

                // Xóa file trên storage SAU khi DB đã thành công
                if (storageKeysToDelete.Count > 0)
                    await _imageService.CleanupBatchAsync(storageKeysToDelete);
            }
            catch
            {
                // Rollback ảnh mới đã upload nếu DB lỗi
                if (uploaded.Count > 0) await _imageService.CleanupBatchAsync(uploaded);
                throw;
            }

            const string okMsg = "Đã cập nhật đánh giá sản phẩm thành công!";
            if (IsAjaxRequest())
            {
                return Json(new
                {
                    success = true,
                    message = okMsg,
                    redirectUrl = Url.Action("Details", "Order", new { id = donHang.MaDonHang })
                });
            }

            TempData["Success"] = okMsg;
            return RedirectToAction("Details", "Order", new { id = donHang.MaDonHang });
        }

        // =========================================================================
        // 5. POST: /Review/SubmitReview (Đánh giá nhanh từ Chi tiết đơn hàng)
        // =========================================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SubmitReview(int OrderId, int Rating, string Comment)
        {
            if (OrderId <= 0)
            {
                TempData["Error"] = "Mã đơn hàng không hợp lệ.";
                return RedirectToAction("Index", "Order");
            }

            var userId = CurrentUserId();
            Comment = Comment?.Trim() ?? string.Empty;

            if (Rating < 1 || Rating > 5 || Comment.Length < ReviewRules.MinCommentLength || Comment.Length > ReviewRules.MaxCommentLength)
            {
                TempData["Error"] = $"Vui lòng chọn số sao (1-5) và nhập nhận xét từ {ReviewRules.MinCommentLength} đến {ReviewRules.MaxCommentLength} ký tự.";
                return RedirectToAction("Details", "Order", new { id = OrderId });
            }

            var donHang = await LoadOwnedOrderAsync(OrderId, userId);
            if (donHang == null)
            {
                TempData["Error"] = "Không tìm thấy đơn hàng hoặc bạn không có quyền đánh giá đơn hàng này.";
                return RedirectToAction("Index", "Order");
            }

            bool daDanhGiaDonHang = await _context.DanhGiaSanPhams
                .AsNoTracking()
                .AnyAsync(r => r.MaDonHang == OrderId && r.MaNguoiDung == userId);

            var eligibility = ReviewRules.Evaluate(
                donHang,
                donHang.LichSuVanChuyens,
                donHang.ThanhToans,
                alreadyReviewedInOrder: daDanhGiaDonHang);

            if (!eligibility.CanCreate)
            {
                TempData["Error"] = eligibility.ReasonMessage;
                return RedirectToAction("Details", "Order", new { id = OrderId });
            }

            var dsMaSanPham = donHang.ChiTietDonHangs
                .Select(ct => ct.MaBienTheNavigation.MaSanPham)
                .Distinct()
                .ToList();

            if (dsMaSanPham.Count > 0)
            {
                var existingUserProductIds = (await _context.DanhGiaSanPhams
                    .AsNoTracking()
                    .Where(r => r.MaNguoiDung == userId && r.MaSanPham.HasValue && dsMaSanPham.Contains(r.MaSanPham.Value))
                    .Select(r => r.MaSanPham!.Value)
                    .ToListAsync())
                    .ToHashSet();

                var now = OrderRules.VietnamNow();
                var addedCount = 0;

                foreach (var maSanPham in dsMaSanPham)
                {
                    if (existingUserProductIds.Contains(maSanPham)) continue;

                    var chiTiet = donHang.ChiTietDonHangs
                        .FirstOrDefault(ct => ct.MaBienTheNavigation.MaSanPham == maSanPham);

                    _context.DanhGiaSanPhams.Add(new DanhGiaSanPham
                    {
                        MaSanPham = maSanPham,
                        MaDonHang = OrderId,
                        MaChiTietDonHang = chiTiet?.MaChiTietDonHang > 0 ? chiTiet.MaChiTietDonHang : null,
                        MaNguoiDung = userId,
                        SoLuongSao = Rating,
                        BinhLuan = Comment,
                        NgayDanhGia = now,
                        TrangThai = true
                    });
                    addedCount++;
                }

                if (addedCount == 0)
                {
                    TempData["Error"] = "Các sản phẩm trong đơn này đã được bạn đánh giá ở đơn hàng trước đó.";
                    return RedirectToAction("Details", "Order", new { id = OrderId });
                }

                await _context.SaveChangesAsync();
            }

            TempData["Success"] = "Cảm ơn bạn đã gửi đánh giá trải nghiệm đơn hàng!";
            return RedirectToAction("Details", "Order", new { id = OrderId });
        }
    }
}
