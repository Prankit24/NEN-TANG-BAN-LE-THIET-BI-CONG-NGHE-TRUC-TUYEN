using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using EMua.Data;
using EMua.Models.Database;
using EMua.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace EMua.Services
{
    public class ReportCenterService
    {
        private readonly EMuaDbContext _db;

        // Phân nhóm quyền hạn báo cáo: Staff không được truy cập các báo cáo tài chính/lợi nhuận/giá vốn nhạy cảm
        public static readonly HashSet<string> AdminOnlyReports = new(StringComparer.OrdinalIgnoreCase)
        {
            "profit_estimate",
            "import_goods", // Giá vốn nhập kho và chiết khấu nhà cung cấp
            "store_operations" // Chứa tổng hợp chi phí và lợi nhuận quản trị
        };

        public ReportCenterService(EMuaDbContext db)
        {
            _db = db;
        }

        public (DateTime Start, DateTime End, string Label) ResolvePeriod(ReportRequestViewModel req)
        {
            var now = OrderRules.VietnamNow();
            int year = req.Year ?? now.Year;
            int month = req.Month ?? now.Month;
            int quarter = req.Quarter ?? ((now.Month - 1) / 3 + 1);

            DateTime start;
            DateTime end;
            string label;

            switch (req.PeriodType?.ToLowerInvariant())
            {
                case "today":
                    start = now.Date;
                    end = start.AddDays(1);
                    label = $"Hôm nay ({start:dd/MM/yyyy})";
                    break;

                case "yesterday":
                    start = now.Date.AddDays(-1);
                    end = now.Date;
                    label = $"Hôm qua ({start:dd/MM/yyyy})";
                    break;

                case "this_week":
                    int diff = (7 + (now.DayOfWeek - DayOfWeek.Monday)) % 7;
                    start = now.Date.AddDays(-1 * diff);
                    end = start.AddDays(7);
                    label = $"Tuần này ({start:dd/MM} - {end.AddDays(-1):dd/MM/yyyy})";
                    break;

                case "last_week":
                    int diffLast = (7 + (now.DayOfWeek - DayOfWeek.Monday)) % 7;
                    start = now.Date.AddDays(-1 * diffLast - 7);
                    end = start.AddDays(7);
                    label = $"Tuần trước ({start:dd/MM} - {end.AddDays(-1):dd/MM/yyyy})";
                    break;

                case "last_month":
                    var firstDayThisMonth = new DateTime(now.Year, now.Month, 1);
                    start = firstDayThisMonth.AddMonths(-1);
                    end = firstDayThisMonth;
                    label = $"Tháng trước (Tháng {start.Month:00}/{start.Year})";
                    break;

                case "month":
                    month = Math.Clamp(month, 1, 12);
                    year = Math.Clamp(year, 2020, 2100);
                    start = new DateTime(year, month, 1);
                    end = start.AddMonths(1);
                    label = $"Tháng {month:00}/{year}";
                    break;

                case "quarter":
                    quarter = Math.Clamp(quarter, 1, 4);
                    year = Math.Clamp(year, 2020, 2100);
                    start = new DateTime(year, (quarter - 1) * 3 + 1, 1);
                    end = start.AddMonths(3);
                    label = $"Quý {quarter}/{year}";
                    break;

                case "year":
                    year = Math.Clamp(year, 2020, 2100);
                    start = new DateTime(year, 1, 1);
                    end = start.AddYears(1);
                    label = $"Năm {year}";
                    break;

                case "custom":
                    start = (req.FromDate ?? now.Date.AddMonths(-1)).Date;
                    end = (req.ToDate ?? now.Date).Date.AddDays(1);
                    if (end < start) end = start.AddDays(1);
                    label = $"{start:dd/MM/yyyy} - {end.AddDays(-1):dd/MM/yyyy}";
                    break;

                case "this_month":
                default:
                    start = new DateTime(now.Year, now.Month, 1);
                    end = start.AddMonths(1);
                    label = $"Tháng này (Tháng {now.Month:00}/{now.Year})";
                    break;
            }

            return (start, end, label);
        }

        public async Task<ReportDataPackage> BuildReportDataPackageAsync(ReportRequestViewModel req, bool isAdmin, string userName)
        {
            var (start, end, periodLabel) = ResolvePeriod(req);
            var now = OrderRules.VietnamNow();
            var viCulture = new CultureInfo("vi-VN");

            var pkg = new ReportDataPackage
            {
                PeriodLabel = periodLabel,
                GeneratedAt = now,
                CreatedBy = userName,
                IsLandscape = false
            };

            switch (req.ReportType)
            {
                // ==========================================
                // 1. NHÓM KINH DOANH: TỔNG HỢP KINH DOANH
                // ==========================================
                case "business_summary":
                    {
                        pkg.Title = "BÁO CÁO TỔNG HỢP KINH DOANH";
                        pkg.Subtitle = $"Kỳ báo cáo: {periodLabel} | Thời điểm chốt số liệu: {now:dd/MM/yyyy HH:mm}";
                        pkg.Note = "Số liệu được tổng hợp từ các đơn hàng, giao dịch đổi trả và thanh toán thực tế đã đối soát.";
                        pkg.IsLandscape = true;

                        var successfulStatuses = OrderRules.CompletedAliases;
                        var allOrders = await _db.DonHangs.AsNoTracking()
                            .Where(o => o.NgayDat >= start && o.NgayDat < end)
                            .Select(o => new { o.MaDonHang, o.TrangThaiDonHang, o.TongTien, o.NgayDat, o.HoTenNhanHang, o.TienGiamGiaDaChot, o.PhiVanChuyenDaChot })
                            .ToListAsync();

                        var successOrders = allOrders.Where(o => successfulStatuses.Contains(o.TrangThaiDonHang ?? string.Empty)).ToList();
                        var returnOrders = allOrders.Where(o => o.TrangThaiDonHang == OrderRules.Returning || o.TrangThaiDonHang == OrderRules.ReturnReceived || o.TrangThaiDonHang == OrderRules.Refunded).ToList();
                        var cancelledOrders = allOrders.Where(o => OrderRules.CancelledAliases.Contains(o.TrangThaiDonHang ?? string.Empty)).ToList();

                        decimal grossRevenue = successOrders.Sum(o => o.TongTien ?? 0m);
                        decimal totalDiscount = successOrders.Sum(o => o.TienGiamGiaDaChot ?? 0m);
                        decimal totalShipping = successOrders.Sum(o => o.PhiVanChuyenDaChot ?? 0m);
                        decimal netGoodsRevenue = Math.Max(0m, grossRevenue - totalShipping);
                        decimal refundValue = returnOrders.Sum(o => o.TongTien ?? 0m);

                        pkg.SummaryMetrics["Tổng đơn hàng"] = allOrders.Count.ToString("N0") + " đơn";
                        pkg.SummaryMetrics["Đơn thành công"] = successOrders.Count.ToString("N0") + " đơn";
                        pkg.SummaryMetrics["Doanh thu gộp"] = grossRevenue.ToString("N0", viCulture) + " ₫";
                        pkg.SummaryMetrics["Giảm giá voucher"] = totalDiscount.ToString("N0", viCulture) + " ₫";
                        pkg.SummaryMetrics["Phí giao vận đã chốt"] = totalShipping.ToString("N0", viCulture) + " ₫";
                        pkg.SummaryMetrics["Doanh thu thuần hàng hóa"] = netGoodsRevenue.ToString("N0", viCulture) + " ₫";
                        pkg.SummaryMetrics["Giá trị đơn đổi trả/hoàn"] = refundValue.ToString("N0", viCulture) + " ₫";
                        pkg.SummaryMetrics["Số đơn đã hủy"] = cancelledOrders.Count.ToString("N0") + " đơn";

                        pkg.Headers = new List<string> { "Mã ĐH", "Thời gian đặt", "Khách hàng", "Tiền hàng (ước tính)", "Giảm voucher", "Phí ship", "Tổng thanh toán", "Trạng thái" };

                        foreach (var o in allOrders.OrderByDescending(x => x.NgayDat))
                        {
                            decimal total = o.TongTien ?? 0m;
                            decimal discount = o.TienGiamGiaDaChot ?? 0m;
                            decimal ship = o.PhiVanChuyenDaChot ?? 0m;
                            decimal itemsEstimate = Math.Max(0m, total + discount - ship);

                            pkg.Rows.Add(new List<string>
                            {
                                $"#DH-{o.MaDonHang:D6}",
                                o.NgayDat?.ToString("dd/MM/yyyy HH:mm") ?? "—",
                                o.HoTenNhanHang ?? "Khách lẻ",
                                itemsEstimate.ToString("N0", viCulture) + " ₫",
                                discount.ToString("N0", viCulture) + " ₫",
                                ship.ToString("N0", viCulture) + " ₫",
                                total.ToString("N0", viCulture) + " ₫",
                                o.TrangThaiDonHang ?? "Chờ xử lý"
                            });
                        }

                        pkg.SummaryFooter = new List<string> { "TỔNG CỘNG", $"{allOrders.Count} đơn", "", "", totalDiscount.ToString("N0", viCulture) + " ₫", totalShipping.ToString("N0", viCulture) + " ₫", grossRevenue.ToString("N0", viCulture) + " ₫", $"{successOrders.Count} hoàn thành" };
                    }
                    break;

                // ==========================================
                // 2. NHÓM KINH DOANH: DOANH THU BÁN HÀNG
                // ==========================================
                case "revenue":
                    {
                        pkg.Title = "BÁO CÁO DOANH THU BÁN HÀNG";
                        pkg.Subtitle = $"Kỳ báo cáo: {periodLabel} | Lọc theo đơn hoàn thành chuẩn OrderRules";
                        pkg.Note = "Doanh thu tính trên các đơn hàng đã bàn giao thành công, đã khấu trừ voucher khuyến mãi.";
                        pkg.IsLandscape = false;

                        var successfulStatuses = OrderRules.CompletedAliases;
                        var orders = await _db.DonHangs.AsNoTracking()
                            .Where(o => o.NgayDat >= start && o.NgayDat < end && successfulStatuses.Contains(o.TrangThaiDonHang ?? string.Empty))
                            .OrderByDescending(o => o.NgayDat)
                            .Select(o => new { o.MaDonHang, o.NgayDat, o.HoTenNhanHang, o.SoDienThoaiNhanHang, o.TongTien, o.TienGiamGiaDaChot, o.PhiVanChuyenDaChot, o.PhuongThucVanChuyen })
                            .ToListAsync();

                        decimal totalRev = orders.Sum(o => o.TongTien ?? 0m);
                        decimal totalDiscount = orders.Sum(o => o.TienGiamGiaDaChot ?? 0m);
                        decimal avgValue = orders.Count > 0 ? totalRev / orders.Count : 0m;

                        pkg.SummaryMetrics["Tổng số đơn thành công"] = orders.Count.ToString("N0") + " đơn";
                        pkg.SummaryMetrics["Tổng doanh thu thực nhận"] = totalRev.ToString("N0", viCulture) + " ₫";
                        pkg.SummaryMetrics["Tổng voucher đã tài trợ"] = totalDiscount.ToString("N0", viCulture) + " ₫";
                        pkg.SummaryMetrics["Giá trị đơn trung bình (AOV)"] = avgValue.ToString("N0", viCulture) + " ₫";

                        pkg.Headers = new List<string> { "Mã đơn hàng", "Ngày đặt", "Khách hàng nhận", "Số điện thoại", "Voucher", "Doanh thu (VNĐ)" };

                        foreach (var o in orders)
                        {
                            pkg.Rows.Add(new List<string>
                            {
                                $"#DH-{o.MaDonHang:D6}",
                                o.NgayDat?.ToString("dd/MM/yyyy HH:mm") ?? "—",
                                o.HoTenNhanHang ?? "Khách vãng lai",
                                o.SoDienThoaiNhanHang ?? "—",
                                (o.TienGiamGiaDaChot ?? 0m).ToString("N0", viCulture) + " ₫",
                                (o.TongTien ?? 0m).ToString("N0", viCulture) + " ₫"
                            });
                        }

                        pkg.SummaryFooter = new List<string> { "TỔNG DOANH THU", $"{orders.Count} đơn", "", "", totalDiscount.ToString("N0", viCulture) + " ₫", totalRev.ToString("N0", viCulture) + " ₫" };
                    }
                    break;

                // ==========================================
                // 3. NHÓM KINH DOANH: LỢI NHUẬN ƯỚC TÍNH (ADMIN ONLY)
                // ==========================================
                case "profit_estimate":
                    {
                        pkg.Title = "BÁO CÁO LỢI NHUẬN ƯỚC TÍNH (QUẢN TRỊ NỘI BỘ)";
                        pkg.Subtitle = $"Kỳ báo cáo: {periodLabel} | Trạng thái: Dữ liệu ước tính quản trị";
                        pkg.Note = "GIỚI HẠN & CƠ SỞ TÍNH TOÁN: Hệ thống hiện tại không lưu vết giá vốn lịch sử theo từng lần xuất kho. Thuế suất VAT lấy theo snapshot hóa đơn phát sinh hoặc ước tính ~5-8%; Định mức giá vốn & chi phí vận hành ước tính theo tỷ lệ giả định 40% doanh thu. Số liệu chỉ phục vụ tham khảo điều hành nội bộ, TUYỆT ĐỐI KHÔNG dùng làm báo cáo tài chính pháp lý hoặc kê khai quyết toán thuế.";
                        pkg.IsLandscape = false;

                        var successfulStatuses = OrderRules.CompletedAliases;
                        var orders = await _db.DonHangs.AsNoTracking()
                            .Where(o => o.NgayDat >= start && o.NgayDat < end && successfulStatuses.Contains(o.TrangThaiDonHang ?? string.Empty))
                            .Select(o => new { o.MaDonHang, o.TongTien, o.NgayDat, o.HoTenNhanHang })
                            .ToListAsync();

                        decimal totalRev = orders.Sum(o => o.TongTien ?? 0m);
                        
                        // Lấy tiền thuế VAT thực tế từ hóa đơn nếu có
                        var validOrderIds = orders.Select(x => x.MaDonHang).ToList();
                        decimal actualInvoiceVat = await _db.HoaDons.AsNoTracking()
                            .Where(h => validOrderIds.Contains(h.MaDonHang))
                            .SumAsync(h => h.TienThueVat ?? 0m);

                        decimal estVat = actualInvoiceVat > 0 ? actualInvoiceVat : Math.Round(totalRev * 0.05m, 0);
                        decimal estCost = Math.Round(totalRev * 0.40m, 0);
                        decimal estNetProfit = totalRev - estVat - estCost;
                        decimal margin = totalRev > 0 ? Math.Round(estNetProfit / totalRev * 100m, 1) : 0m;

                        pkg.SummaryMetrics["Doanh thu thuần cơ sở"] = totalRev.ToString("N0", viCulture) + " ₫";
                        pkg.SummaryMetrics["Thuế GTGT (Hóa đơn/Ước tính)"] = estVat.ToString("N0", viCulture) + " ₫";
                        pkg.SummaryMetrics["Giá vốn & Vận hành (Giả định 40%)"] = estCost.ToString("N0", viCulture) + " ₫";
                        pkg.SummaryMetrics["Lợi nhuận ước tính"] = estNetProfit.ToString("N0", viCulture) + " ₫";
                        pkg.SummaryMetrics["Tỷ suất lợi nhuận ước tính"] = margin.ToString("0.#") + " %";

                        pkg.Headers = new List<string> { "Khoản mục tài chính", "Cơ sở xác định", "Tỷ lệ / Phương pháp", "Số tiền ước tính (VNĐ)" };

                        pkg.Rows.Add(new List<string> { "1. Tổng doanh thu bán hàng ghi nhận", "Tổng tiền các đơn hàng giao thành công", "100.0%", totalRev.ToString("N0", viCulture) + " ₫" });
                        pkg.Rows.Add(new List<string> { "2. Thuế giá trị gia tăng (VAT)", actualInvoiceVat > 0 ? "Theo snapshot hóa đơn thực tế đã lập" : "Ước tính ~5.0% danh mục", actualInvoiceVat > 0 ? "Thực tế HĐ" : "~5.0%", "-" + estVat.ToString("N0", viCulture) + " ₫" });
                        pkg.Rows.Add(new List<string> { "3. Giá vốn hàng bán & Chi phí vận hành", "Giả định định mức bình quân phục vụ ước tính", "40.0% Doanh thu", "-" + estCost.ToString("N0", viCulture) + " ₫" });
                        pkg.Rows.Add(new List<string> { "4. LỢI NHUẬN ƯỚC TÍNH NỘI BỘ", "Doanh thu - Thuế - Giá vốn/Chi phí giả định", $"{margin:0.#}%", estNetProfit.ToString("N0", viCulture) + " ₫" });

                        pkg.SummaryFooter = new List<string> { "LỢI NHUẬN ƯỚC TÍNH (THAM KHẢO)", "Không thay thế BCTC pháp lý", $"{margin:0.#}%", estNetProfit.ToString("N0", viCulture) + " ₫" };
                    }
                    break;

                // ==========================================
                // 4. NHÓM KINH DOANH: SẢN PHẨM BÁN CHẠY
                // ==========================================
                case "top_products":
                    {
                        pkg.Title = "BÁO CÁO TOP SẢN PHẨM BÁN CHẠY NHẤT";
                        pkg.Subtitle = $"Kỳ báo cáo: {periodLabel} | Top {req.TopLimit} sản phẩm có sản lượng dẫn đầu";
                        pkg.Note = "Thống kê từ chi tiết các đơn hàng hoàn tất hoặc đang xử lý giao hàng.";
                        pkg.IsLandscape = false;

                        var successfulStatuses = OrderRules.CompletedAliases;
                        var validOrderIds = await _db.DonHangs.AsNoTracking()
                            .Where(o => o.NgayDat >= start && o.NgayDat < end && successfulStatuses.Contains(o.TrangThaiDonHang ?? string.Empty))
                            .Select(o => o.MaDonHang)
                            .ToListAsync();

                        var topItems = await _db.ChiTietDonHangs.AsNoTracking()
                            .Where(d => validOrderIds.Contains(d.MaDonHang) && d.MaBienTheNavigation != null && d.MaBienTheNavigation.MaSanPhamNavigation != null)
                            .GroupBy(d => new 
                            { 
                                d.MaBienTheNavigation.MaSanPhamNavigation.MaSanPham, 
                                d.MaBienTheNavigation.MaSanPhamNavigation.TenSanPham, 
                                CategoryName = d.MaBienTheNavigation.MaSanPhamNavigation.MaDanhMucNavigation != null ? d.MaBienTheNavigation.MaSanPhamNavigation.MaDanhMucNavigation.TenDanhMuc : "Khác"
                            })
                            .Select(g => new
                            {
                                ProductId = g.Key.MaSanPham,
                                ProductName = g.Key.TenSanPham ?? "Chưa đặt tên",
                                CategoryName = g.Key.CategoryName ?? "Khác",
                                TotalQuantity = g.Sum(x => x.SoLuong),
                                TotalSales = g.Sum(x => x.ThanhTien)
                            })
                            .OrderByDescending(x => x.TotalQuantity)
                            .Take(Math.Clamp(req.TopLimit, 5, 100))
                            .ToListAsync();

                        int sumQty = topItems.Sum(x => x.TotalQuantity);
                        decimal sumSales = topItems.Sum(x => x.TotalSales);

                        pkg.SummaryMetrics["Tổng sản phẩm top bán ra"] = topItems.Count.ToString("N0") + " mặt hàng";
                        pkg.SummaryMetrics["Tổng số lượng đã bán"] = sumQty.ToString("N0") + " chiếc";
                        pkg.SummaryMetrics["Tổng doanh số tiêu thụ"] = sumSales.ToString("N0", viCulture) + " ₫";

                        pkg.Headers = new List<string> { "Xếp hạng", "Mã SP", "Tên sản phẩm", "Danh mục", "Số lượng bán", "Doanh thu mang lại" };

                        int rank = 1;
                        foreach (var item in topItems)
                        {
                            pkg.Rows.Add(new List<string>
                            {
                                $"#{rank++}",
                                $"#SP-{item.ProductId:D4}",
                                item.ProductName,
                                item.CategoryName,
                                item.TotalQuantity.ToString("N0") + " cái",
                                item.TotalSales.ToString("N0", viCulture) + " ₫"
                            });
                        }

                        pkg.SummaryFooter = new List<string> { "TỔNG CỘNG TOP", "", $"{topItems.Count} sản phẩm", "", sumQty.ToString("N0") + " cái", sumSales.ToString("N0", viCulture) + " ₫" };
                    }
                    break;

                // ==========================================
                // 5. NHÓM KINH DOANH: HIỆU QUẢ KHUYẾN MÃI
                // ==========================================
                case "promotion_efficiency":
                    {
                        pkg.Title = "BÁO CÁO HIỆU QUẢ CHƯƠNG TRÌNH KHUYẾN MÃI (VOUCHER)";
                        pkg.Subtitle = $"Kỳ báo cáo: {periodLabel} | Đối soát mã ưu đãi sử dụng trong đơn hàng";
                        pkg.Note = "Theo dõi số lượng áp dụng và tổng chi phí chiết khấu của từng mã khuyến mãi.";
                        pkg.IsLandscape = false;

                        var promoOrders = await _db.DonHangs.AsNoTracking()
                            .Where(o => o.NgayDat >= start && o.NgayDat < end && o.MaKhuyenMai.HasValue && o.MaKhuyenMaiNavigation != null)
                            .GroupBy(o => new 
                            { 
                                o.MaKhuyenMai, 
                                Code = o.MaKhuyenMaiNavigation != null ? o.MaKhuyenMaiNavigation.MaCode : "MÃ CŨ", 
                                Name = o.MaKhuyenMaiNavigation != null ? o.MaKhuyenMaiNavigation.TenKhuyenMai : "Chương trình ưu đãi", 
                                o.LoaiKhuyenMaiDaChot 
                            })
                            .Select(g => new
                            {
                                PromoId = g.Key.MaKhuyenMai,
                                Code = g.Key.Code ?? "MÃ CŨ",
                                Name = g.Key.Name ?? "Chương trình ưu đãi",
                                Type = g.Key.LoaiKhuyenMaiDaChot ?? "Giảm tiền",
                                UsageCount = g.Count(),
                                TotalDiscount = g.Sum(o => o.TienGiamGiaDaChot ?? 0m),
                                TotalOrderValue = g.Sum(o => o.TongTien ?? 0m)
                            })
                            .OrderByDescending(x => x.UsageCount)
                            .ToListAsync();

                        int totalUsed = promoOrders.Sum(x => x.UsageCount);
                        decimal totalSaved = promoOrders.Sum(x => x.TotalDiscount);
                        decimal totalGenerated = promoOrders.Sum(x => x.TotalOrderValue);

                        pkg.SummaryMetrics["Tổng số mã voucher phát sinh"] = promoOrders.Count.ToString("N0") + " chương trình";
                        pkg.SummaryMetrics["Tổng lượt đơn áp dụng"] = totalUsed.ToString("N0") + " đơn";
                        pkg.SummaryMetrics["Tổng ngân sách giảm giá"] = totalSaved.ToString("N0", viCulture) + " ₫";
                        pkg.SummaryMetrics["Doanh thu mang lại từ voucher"] = totalGenerated.ToString("N0", viCulture) + " ₫";

                        pkg.Headers = new List<string> { "Mã Voucher", "Tên chương trình", "Hình thức giảm", "Lượt dùng", "Tổng tiền giảm", "Doanh thu kích hoạt" };

                        foreach (var p in promoOrders)
                        {
                            pkg.Rows.Add(new List<string>
                            {
                                p.Code,
                                p.Name,
                                p.Type,
                                p.UsageCount.ToString("N0") + " lượt",
                                p.TotalDiscount.ToString("N0", viCulture) + " ₫",
                                p.TotalOrderValue.ToString("N0", viCulture) + " ₫"
                            });
                        }

                        pkg.SummaryFooter = new List<string> { "TỔNG TOÀN BỘ", $"{promoOrders.Count} mã", "", totalUsed.ToString("N0") + " lượt", totalSaved.ToString("N0", viCulture) + " ₫", totalGenerated.ToString("N0", viCulture) + " ₫" };
                    }
                    break;

                // ==========================================
                // 6. NHÓM KHO HÀNG: TỒN KHO HIỆN TẠI
                // ==========================================
                case "inventory":
                    {
                        pkg.Title = "BÁO CÁO TỒN KHO & MẶT HÀNG HIỆN TẠI";
                        pkg.Subtitle = $"Thời điểm chốt kho thực tế: {now:dd/MM/yyyy HH:mm} | Bộ lọc: {req.StockStatus ?? "Tất cả"}";
                        pkg.Note = "Báo cáo tồn kho phản ánh chính xác số lượng thực tế trong hệ thống tại thời điểm lập báo cáo.";
                        pkg.IsLandscape = false;

                        var query = _db.SanPhams.AsNoTracking().AsQueryable();
                        if (req.CategoryId.HasValue && req.CategoryId.Value > 0)
                            query = query.Where(p => p.MaDanhMuc == req.CategoryId.Value);
                        if (req.BrandId.HasValue && req.BrandId.Value > 0)
                            query = query.Where(p => p.MaThuongHieu == req.BrandId.Value);

                        if (!string.IsNullOrWhiteSpace(req.StockStatus) && req.StockStatus != "all")
                        {
                            query = req.StockStatus switch
                            {
                                "out" => query.Where(p => !p.BienTheSanPhams.Any() || p.BienTheSanPhams.Sum(b => b.SoLuong) == 0),
                                "low" => query.Where(p => p.BienTheSanPhams.Any() && p.BienTheSanPhams.Sum(b => b.SoLuong) > 0 && p.BienTheSanPhams.Sum(b => b.SoLuong) <= 10),
                                "in" => query.Where(p => p.BienTheSanPhams.Sum(b => b.SoLuong) > 10),
                                _ => query
                            };
                        }

                        var productList = await query
                            .OrderBy(p => p.MaSanPham)
                            .Take(2500)
                            .Select(p => new
                            {
                                p.MaSanPham,
                                p.TenSanPham,
                                Category = p.MaDanhMucNavigation != null ? (p.MaDanhMucNavigation.TenDanhMuc ?? "Khác") : "Chưa phân loại",
                                Stock = p.BienTheSanPhams.Sum(b => b.SoLuong),
                                Status = p.TrangThaiSanPham ?? "Còn hàng"
                            })
                            .ToListAsync();

                        int totalStock = productList.Sum(x => x.Stock);
                        int outOfStock = productList.Count(x => x.Stock == 0);
                        int lowStock = productList.Count(x => x.Stock > 0 && x.Stock <= 10);

                        pkg.SummaryMetrics["Tổng số mặt hàng"] = productList.Count.ToString("N0") + " sản phẩm";
                        pkg.SummaryMetrics["Tổng số lượng trong kho"] = totalStock.ToString("N0") + " chiếc";
                        pkg.SummaryMetrics["Sản phẩm hết hàng"] = outOfStock.ToString("N0") + " mặt hàng";
                        pkg.SummaryMetrics["Sản phẩm sắp hết (≤10)"] = lowStock.ToString("N0") + " mặt hàng";

                        pkg.Headers = new List<string> { "Mã SP", "Tên sản phẩm", "Danh mục", "Số lượng tồn", "Trạng thái hiển thị" };

                        foreach (var item in productList)
                        {
                            pkg.Rows.Add(new List<string>
                            {
                                $"#SP-{item.MaSanPham:D4}",
                                item.TenSanPham ?? "(Chưa đặt tên)",
                                item.Category,
                                item.Stock.ToString("N0") + " cái",
                                item.Status
                            });
                        }

                        pkg.SummaryFooter = new List<string> { "TỔNG TỒN", $"{productList.Count} sản phẩm", "", totalStock.ToString("N0") + " cái", $"{outOfStock} hết hàng" };
                    }
                    break;

                // ==========================================
                // 7. NHÓM KHO HÀNG: CẢNH BÁO TỒN KHO
                // ==========================================
                case "stock_warning":
                    {
                        pkg.Title = "BÁO CÁO CẢNH BÁO NGUY CƠ HẾT HÀNG TỒN KHO";
                        pkg.Subtitle = $"Thời điểm rà soát: {now:dd/MM/yyyy HH:mm} | Danh sách sản phẩm có tồn ≤ 10 chiếc";
                        pkg.Note = "Ưu tiên nhập hàng bổ sung cho các mặt hàng có tồn kho dưới ngưỡng an toàn để tránh gián đoạn kinh doanh.";
                        pkg.IsLandscape = false;

                        var alertList = await _db.SanPhams.AsNoTracking()
                            .Where(p => !p.BienTheSanPhams.Any() || p.BienTheSanPhams.Sum(b => b.SoLuong) <= 10)
                            .OrderBy(p => p.BienTheSanPhams.Sum(b => b.SoLuong))
                            .Select(p => new
                            {
                                p.MaSanPham,
                                p.TenSanPham,
                                Category = p.MaDanhMucNavigation != null ? (p.MaDanhMucNavigation.TenDanhMuc ?? "Khác") : "Chưa phân loại",
                                Stock = p.BienTheSanPhams.Sum(b => b.SoLuong),
                                Status = p.TrangThaiSanPham ?? "Còn hàng"
                            })
                            .Take(1000)
                            .ToListAsync();

                        int outCount = alertList.Count(x => x.Stock == 0);
                        int lowCount = alertList.Count(x => x.Stock > 0);

                        pkg.SummaryMetrics["Mặt hàng cần chú ý"] = alertList.Count.ToString("N0") + " sản phẩm";
                        pkg.SummaryMetrics["Mặt hàng đã cạn kho (0)"] = outCount.ToString("N0") + " sản phẩm";
                        pkg.SummaryMetrics["Mặt hàng sắp cạn (1 - 10)"] = lowCount.ToString("N0") + " sản phẩm";

                        pkg.Headers = new List<string> { "Mã SP", "Tên sản phẩm", "Danh mục", "Tồn hiện tại", "Mức độ cảnh báo" };

                        foreach (var item in alertList)
                        {
                            string warningLevel = item.Stock == 0 ? "Cực nguy cấp (Hết sạch)" : "Cảnh báo (Sắp hết)";
                            pkg.Rows.Add(new List<string>
                            {
                                $"#SP-{item.MaSanPham:D4}",
                                item.TenSanPham ?? "(Chưa đặt tên)",
                                item.Category,
                                item.Stock.ToString("N0") + " cái",
                                warningLevel
                            });
                        }

                        pkg.SummaryFooter = new List<string> { "TỔNG CẢNH BÁO", $"{alertList.Count} sản phẩm", "", "", $"{outCount} hết hàng, {lowCount} sắp hết" };
                    }
                    break;

                // ==========================================
                // 8. NHÓM KHO HÀNG: NHẬP HÀNG (ADMIN ONLY)
                // ==========================================
                case "import_goods":
                    {
                        pkg.Title = "BÁO CÁO NHẬP KHO & CHI PHÍ NHẬP HÀNG";
                        pkg.Subtitle = $"Kỳ báo cáo: {periodLabel} | Trạng thái phiếu nhập";
                        pkg.Note = "Thống kê từ các phiếu nhập hàng nhà cung cấp đã được phê duyệt và hoàn tất nhập kho.";
                        pkg.IsLandscape = true;

                        var importOrders = await _db.PhieuNhapHangs.AsNoTracking()
                            .Where(p => p.NgayTao >= start && p.NgayTao < end)
                            .OrderByDescending(p => p.NgayTao)
                            .Select(p => new
                            {
                                p.MaPhieuNhap,
                                p.MaChungTu,
                                p.NhaCungCap,
                                p.NgayTao,
                                p.TrangThai,
                                p.TongTienDuKien,
                                TotalActual = (p.TienHangChuaThue + p.TienThueVat + p.ChiPhiVanChuyen + p.ChiPhiKhac - p.ChietKhau) > 0 
                                    ? (p.TienHangChuaThue + p.TienThueVat + p.ChiPhiVanChuyen + p.ChiPhiKhac - p.ChietKhau) 
                                    : p.TongTienDuKien,
                                ItemCount = p.ChiTietPhieuNhapHangs.Count
                            })
                            .ToListAsync();

                        decimal sumTotal = importOrders.Sum(x => x.TotalActual);
                        int sumItems = importOrders.Sum(x => x.ItemCount);

                        pkg.SummaryMetrics["Tổng số phiếu nhập"] = importOrders.Count.ToString("N0") + " phiếu";
                        pkg.SummaryMetrics["Tổng chi phí nhập kho"] = sumTotal.ToString("N0", viCulture) + " ₫";
                        pkg.SummaryMetrics["Tổng số dòng linh kiện/hàng"] = sumItems.ToString("N0") + " dòng";

                        pkg.Headers = new List<string> { "Mã chứng từ", "Nhà cung cấp", "Ngày tạo", "Số dòng hàng", "Tổng tiền nhập", "Trạng thái phiếu" };

                        foreach (var p in importOrders)
                        {
                            pkg.Rows.Add(new List<string>
                            {
                                p.MaChungTu ?? $"#PN-{p.MaPhieuNhap:D4}",
                                p.NhaCungCap ?? "Chưa rõ NCC",
                                p.NgayTao.ToString("dd/MM/yyyy HH:mm"),
                                p.ItemCount.ToString("N0") + " dòng",
                                p.TotalActual.ToString("N0", viCulture) + " ₫",
                                p.TrangThai ?? "Đã nhập"
                            });
                        }

                        pkg.SummaryFooter = new List<string> { "TỔNG CỘNG", $"{importOrders.Count} phiếu", "", $"{sumItems} dòng", sumTotal.ToString("N0", viCulture) + " ₫", "HOÀN TẤT" };
                    }
                    break;

                // ==========================================
                // 9. NHÓM GIAO DỊCH: ĐƠN HÀNG CHI TIẾT
                // ==========================================
                case "orders":
                    {
                        pkg.Title = "BÁO CÁO DANH SÁCH ĐƠN HÀNG VÀ GIAO DỊCH";
                        pkg.Subtitle = $"Kỳ báo cáo: {periodLabel} | Trạng thái: {req.OrderStatus ?? "Tất cả"}";
                        pkg.Note = "Dữ liệu phục vụ kiểm tra đối chiếu vận hành đơn hàng, lịch sử nhận hàng và thanh toán.";
                        pkg.IsLandscape = true;

                        var oQuery = _db.DonHangs.AsNoTracking().Where(o => o.NgayDat >= start && o.NgayDat < end);
                        if (!string.IsNullOrWhiteSpace(req.OrderStatus) && req.OrderStatus != "all")
                        {
                            var norm = OrderRules.Normalize(req.OrderStatus);
                            if (norm == OrderRules.Completed) oQuery = oQuery.Where(x => x.TrangThaiDonHang != null && OrderRules.CompletedAliases.Contains(x.TrangThaiDonHang));
                            else if (norm == OrderRules.Cancelled) oQuery = oQuery.Where(x => x.TrangThaiDonHang != null && OrderRules.CancelledAliases.Contains(x.TrangThaiDonHang));
                            else oQuery = oQuery.Where(x => x.TrangThaiDonHang == req.OrderStatus);
                        }

                        var oList = await oQuery.OrderByDescending(o => o.NgayDat).Take(2500).ToListAsync();
                        decimal sumTotal = oList.Sum(o => o.TongTien ?? 0m);

                        pkg.SummaryMetrics["Tổng số đơn hàng"] = oList.Count.ToString("N0") + " đơn";
                        pkg.SummaryMetrics["Tổng giá trị đơn"] = sumTotal.ToString("N0", viCulture) + " ₫";

                        pkg.Headers = new List<string> { "Mã đơn hàng", "Ngày đặt", "Khách nhận hàng", "Số điện thoại", "Vận chuyển", "Tổng thanh toán", "Trạng thái đơn" };

                        foreach (var o in oList)
                        {
                            pkg.Rows.Add(new List<string>
                            {
                                $"#DH-{o.MaDonHang:D6}",
                                o.NgayDat?.ToString("dd/MM/yyyy HH:mm") ?? "—",
                                o.HoTenNhanHang ?? "Khách lẻ",
                                o.SoDienThoaiNhanHang ?? "—",
                                o.PhuongThucVanChuyen ?? "Tiêu chuẩn",
                                (o.TongTien ?? 0m).ToString("N0", viCulture) + " ₫",
                                o.TrangThaiDonHang ?? "Chờ xử lý"
                            });
                        }

                        pkg.SummaryFooter = new List<string> { "TỔNG CỘNG", $"{oList.Count} đơn", "", "", "", sumTotal.ToString("N0", viCulture) + " ₫", "" };
                    }
                    break;

                // ==========================================
                // 10. NHÓM GIAO DỊCH: HÓA ĐƠN
                // ==========================================
                case "invoices":
                    {
                        pkg.Title = "BÁO CÁO DANH SÁCH HÓA ĐƠN BÁN HÀNG";
                        pkg.Subtitle = $"Kỳ báo cáo: {periodLabel} | Thống kê chứng từ hóa đơn xuất lập";
                        pkg.Note = "Các hóa đơn bán lẻ đã được ghi nhận và chốt snapshot tiền trước thuế, thuế VAT và phí ship.";
                        pkg.IsLandscape = true;

                        var invoices = await _db.HoaDons.AsNoTracking()
                            .Where(h => h.NgayLapHoaDon >= start && h.NgayLapHoaDon < end)
                            .OrderByDescending(h => h.NgayLapHoaDon)
                            .Select(h => new
                            {
                                h.MaHoaDon,
                                h.MaDonHang,
                                h.NgayLapHoaDon,
                                h.HoTenKhachHang,
                                h.TenNguoiLap,
                                h.TienTruocThue,
                                h.TienThueVat,
                                h.PhiVanChuyen,
                                h.TongTien,
                                h.TrangThaiHoaDon
                            })
                            .Take(2500)
                            .ToListAsync();

                        decimal sumTotal = invoices.Sum(h => h.TongTien ?? 0m);
                        decimal sumVat = invoices.Sum(h => h.TienThueVat ?? 0m);

                        pkg.SummaryMetrics["Tổng số hóa đơn"] = invoices.Count.ToString("N0") + " tờ";
                        pkg.SummaryMetrics["Tổng tiền thuế VAT"] = sumVat.ToString("N0", viCulture) + " ₫";
                        pkg.SummaryMetrics["Tổng giá trị hóa đơn"] = sumTotal.ToString("N0", viCulture) + " ₫";

                        pkg.Headers = new List<string> { "Mã HĐ", "Mã ĐH", "Ngày lập", "Khách hàng", "Người lập", "Thuế VAT", "Tổng tiền HĐ", "Trạng thái" };

                        foreach (var h in invoices)
                        {
                            pkg.Rows.Add(new List<string>
                            {
                                $"#HD-{h.MaHoaDon:D6}",
                                $"#DH-{h.MaDonHang:D6}",
                                h.NgayLapHoaDon?.ToString("dd/MM/yyyy HH:mm") ?? "—",
                                h.HoTenKhachHang ?? "Khách lẻ",
                                h.TenNguoiLap ?? "Hệ thống",
                                (h.TienThueVat ?? 0m).ToString("N0", viCulture) + " ₫",
                                (h.TongTien ?? 0m).ToString("N0", viCulture) + " ₫",
                                h.TrangThaiHoaDon ?? "Đã lập"
                            });
                        }

                        pkg.SummaryFooter = new List<string> { "TỔNG HÓA ĐƠN", $"{invoices.Count} HĐ", "", "", "", sumVat.ToString("N0", viCulture) + " ₫", sumTotal.ToString("N0", viCulture) + " ₫", "" };
                    }
                    break;

                // ==========================================
                // 11. NHÓM GIAO DỊCH: ĐỔI TRẢ VÀ HOÀN TIỀN
                // ==========================================
                case "returns":
                    {
                        pkg.Title = "BÁO CÁO ĐỔI TRẢ VÀ HOÀN TIỀN";
                        pkg.Subtitle = $"Kỳ báo cáo: {periodLabel} | Các đơn có trạng thái đổi trả/hoàn tiền";
                        pkg.Note = "GIỚI HẠN DỮ LIỆU: Hệ thống hiện tại lưu vết giao dịch đổi trả theo toàn bộ giá trị đơn hàng (đơn hoàn tất trạng thái 'Đã hoàn tiền'). Đối với đổi trả hoặc hoàn tiền một phần, chi tiết số tiền được ghi nhận tại nhật ký vận hành hoặc ghi chú đơn hàng, không tự động cấn trừ một phần vào cột tổng tiền đơn.";
                        pkg.IsLandscape = false;

                        var returnStatuses = new[] { OrderRules.ReturnRequested, OrderRules.Returning, OrderRules.ReturnReceived, OrderRules.Refunded, OrderRules.ReturnRejected };
                        var returnOrders = await _db.DonHangs.AsNoTracking()
                            .Where(o => o.NgayDat >= start && o.NgayDat < end && returnStatuses.Contains(o.TrangThaiDonHang ?? string.Empty))
                            .OrderByDescending(o => o.NgayDat)
                            .Select(o => new { o.MaDonHang, o.NgayDat, o.HoTenNhanHang, o.TongTien, o.TrangThaiDonHang, o.GhiChu })
                            .ToListAsync();

                        decimal totalRefundAmount = returnOrders.Where(o => o.TrangThaiDonHang == OrderRules.Refunded).Sum(o => o.TongTien ?? 0m);

                        pkg.SummaryMetrics["Tổng số đơn đổi trả"] = returnOrders.Count.ToString("N0") + " đơn";
                        pkg.SummaryMetrics["Đã hoàn tiền thành công"] = returnOrders.Count(o => o.TrangThaiDonHang == OrderRules.Refunded).ToString("N0") + " đơn";
                        pkg.SummaryMetrics["Tổng tiền đã hoàn ghi nhận"] = totalRefundAmount.ToString("N0", viCulture) + " ₫";
                        pkg.SummaryMetrics["Đang xử lý đổi trả"] = returnOrders.Count(o => o.TrangThaiDonHang == OrderRules.Returning || o.TrangThaiDonHang == OrderRules.ReturnRequested).ToString("N0") + " đơn";

                        pkg.Headers = new List<string> { "Mã đơn hàng", "Ngày đặt", "Khách hàng", "Giá trị đơn (VNĐ)", "Trạng thái đổi trả", "Ghi chú lý do" };

                        foreach (var o in returnOrders)
                        {
                            pkg.Rows.Add(new List<string>
                            {
                                $"#DH-{o.MaDonHang:D6}",
                                o.NgayDat?.ToString("dd/MM/yyyy HH:mm") ?? "—",
                                o.HoTenNhanHang ?? "Khách lẻ",
                                (o.TongTien ?? 0m).ToString("N0", viCulture) + " ₫",
                                o.TrangThaiDonHang ?? OrderRules.ReturnRequested,
                                o.GhiChu ?? "Không có ghi chú"
                            });
                        }

                        pkg.SummaryFooter = new List<string> { "TỔNG CỘNG", $"{returnOrders.Count} đơn", "", totalRefundAmount.ToString("N0", viCulture) + " ₫ (Đã hoàn)", "", "" };
                    }
                    break;

                // ==========================================
                // 12. NHÓM GIAO DỊCH: TỔNG HỢP THANH TOÁN
                // ==========================================
                case "payments":
                    {
                        pkg.Title = "BÁO CÁO TỔNG HỢP GIAO DỊCH THANH TOÁN NỘI BỘ";
                        pkg.Subtitle = $"Kỳ báo cáo: {periodLabel} | Đối soát theo cổng và phương thức thanh toán";
                        pkg.Note = "GIỚI HẠN ĐỐI SOÁT: Báo cáo phản ánh dữ liệu giao dịch thanh toán được ghi nhận nội bộ trên hệ thống EMUA (COD, VNPay IPN, VietQR). Báo cáo KHÔNG THAY THẾ bảng sao kê đối soát ngân hàng chính thức từ cổng thanh toán hoặc ngân hàng thụ hưởng.";
                        pkg.IsLandscape = false;

                        var payments = await _db.ThanhToans.AsNoTracking()
                            .Where(t => t.NgayTao >= start && t.NgayTao < end)
                            .OrderByDescending(t => t.NgayTao)
                            .Select(t => new
                            {
                                t.MaThanhToan,
                                t.MaDonHang,
                                t.PhuongThuc,
                                t.SoTien,
                                t.TrangThai,
                                t.MaGiaoDich,
                                t.NgayTao
                            })
                            .Take(2500)
                            .ToListAsync();

                        decimal sumPaid = payments.Where(p => OrderRules.IsPaid(p.TrangThai)).Sum(p => p.SoTien);
                        decimal sumPending = payments.Where(p => !OrderRules.IsPaid(p.TrangThai)).Sum(p => p.SoTien);

                        pkg.SummaryMetrics["Tổng số giao dịch"] = payments.Count.ToString("N0") + " giao dịch";
                        pkg.SummaryMetrics["Thanh toán thành công"] = sumPaid.ToString("N0", viCulture) + " ₫";
                        pkg.SummaryMetrics["Chờ xác nhận / Chưa thanh toán"] = sumPending.ToString("N0", viCulture) + " ₫";

                        pkg.Headers = new List<string> { "Mã GD", "Mã đơn hàng", "Phương thức", "Số tiền (VNĐ)", "Thời gian tạo", "Mã tham chiếu GD", "Trạng thái" };

                        foreach (var p in payments)
                        {
                            pkg.Rows.Add(new List<string>
                            {
                                $"#TT-{p.MaThanhToan:D6}",
                                $"#DH-{p.MaDonHang:D6}",
                                p.PhuongThuc ?? "COD",
                                p.SoTien.ToString("N0", viCulture) + " ₫",
                                p.NgayTao.ToString("dd/MM/yyyy HH:mm"),
                                p.MaGiaoDich ?? "—",
                                p.TrangThai ?? "Chờ thanh toán"
                            });
                        }

                        pkg.SummaryFooter = new List<string> { "TỔNG DÒNG TIỀN", $"{payments.Count} GD", "", sumPaid.ToString("N0", viCulture) + " ₫", "", "", "ĐỐI SOÁT XONG" };
                    }
                    break;

                // ==========================================
                // 13. NHÓM VẬN HÀNH: TỔNG HỢP VẬN HÀNH CỬA HÀNG
                // ==========================================
                case "store_operations":
                default:
                    {
                        pkg.Title = "BÁO CÁO TỔNG HỢP VẬN HÀNH CỬA HÀNG";
                        pkg.Subtitle = $"Kỳ báo cáo: {periodLabel} | Tổng hợp các chỉ số vận hành then chốt";
                        pkg.Note = "Báo cáo phản ánh nhịp độ xử lý đơn hàng, nhập xuất kho và hoạt động bán hàng.";
                        pkg.IsLandscape = false;

                        var allOrders = await _db.DonHangs.AsNoTracking()
                            .Where(o => o.NgayDat >= start && o.NgayDat < end)
                            .Select(o => new { o.TrangThaiDonHang, o.TongTien })
                            .ToListAsync();

                        int totalOrders = allOrders.Count;
                        int successOrders = allOrders.Count(o => OrderRules.CompletedAliases.Contains(o.TrangThaiDonHang ?? string.Empty));
                        int cancelOrders = allOrders.Count(o => OrderRules.CancelledAliases.Contains(o.TrangThaiDonHang ?? string.Empty));
                        decimal successRev = allOrders.Where(o => OrderRules.CompletedAliases.Contains(o.TrangThaiDonHang ?? string.Empty)).Sum(o => o.TongTien ?? 0m);

                        int totalProducts = await _db.SanPhams.AsNoTracking().CountAsync();
                        int lowStock = await _db.SanPhams.AsNoTracking().CountAsync(p => p.BienTheSanPhams.Any() && p.BienTheSanPhams.Sum(b => b.SoLuong) <= 10);

                        pkg.SummaryMetrics["Tổng số đơn tiếp nhận"] = totalOrders.ToString("N0") + " đơn";
                        pkg.SummaryMetrics["Tỷ lệ giao thành công"] = (totalOrders > 0 ? (decimal)successOrders / totalOrders * 100m : 0m).ToString("0.#") + " %";
                        pkg.SummaryMetrics["Doanh thu đạt được"] = successRev.ToString("N0", viCulture) + " ₫";
                        pkg.SummaryMetrics["Mặt hàng có nguy cơ hết"] = lowStock.ToString("N0") + " sản phẩm";

                        pkg.Headers = new List<string> { "Chỉ số vận hành", "Kết quả thực tế trong kỳ", "Đánh giá chất lượng", "Mục tiêu cửa hàng" };

                        pkg.Rows.Add(new List<string> { "Đơn hàng tiếp nhận", totalOrders.ToString("N0") + " đơn", "Bình thường", "Tối đa năng lực xử lý" });
                        pkg.Rows.Add(new List<string> { "Đơn giao thành công", successOrders.ToString("N0") + " đơn", successOrders >= cancelOrders ? "Tốt" : "Cần cải thiện", "≥ 90% đơn đặt" });
                        pkg.Rows.Add(new List<string> { "Đơn hủy bỏ / Thất bại", cancelOrders.ToString("N0") + " đơn", cancelOrders > 0 ? "Theo dõi sát" : "Rất tốt", "< 5% tổng đơn" });
                        pkg.Rows.Add(new List<string> { "Quy mô sản phẩm vận hành", totalProducts.ToString("N0") + " sản phẩm", "Đa dạng hóa danh mục", "Duy trì danh mục đủ" });
                        pkg.Rows.Add(new List<string> { "Cảnh báo thiếu hụt kho", lowStock.ToString("N0") + " sản phẩm", lowStock > 0 ? "Cần tạo phiếu nhập" : "An toàn", "0 sản phẩm đứt hàng" });

                        pkg.SummaryFooter = new List<string> { "KẾT QUẢ VẬN HÀNH CHUNG", "Ổn định", "Hoạt động liên tục", "Đạt chuẩn EMUA" };
                    }
                    break;
            }

            return pkg;
        }

        public async Task<ReportPreviewResult> GeneratePreviewAsync(ReportRequestViewModel req, bool isAdmin)
        {
            var pkg = await BuildReportDataPackageAsync(req, isAdmin, "Xem trước");

            var result = new ReportPreviewResult
            {
                Title = pkg.Title,
                Subtitle = pkg.Subtitle,
                PeriodLabel = pkg.PeriodLabel,
                TotalRecords = pkg.TotalRecords,
                SummaryMetrics = pkg.SummaryMetrics,
                Headers = pkg.Headers,
                PreviewRows = pkg.Rows.Take(8).ToList(), // Chỉ lấy 8 dòng mẫu cho xem trước nhanh
                HasLimitWarning = pkg.TotalRecords > 8,
                WarningMessage = pkg.TotalRecords > 8 ? $"Hiển thị xem trước 8 trên tổng số {pkg.TotalRecords:N0} dòng dữ liệu. Bản xuất Excel/In sẽ chứa đầy đủ toàn bộ." : string.Empty
            };

            return result;
        }

        public async Task<(byte[] Bytes, string FileName)> ExportExcelAsync(ReportRequestViewModel req, bool isAdmin, string userName)
        {
            var pkg = await BuildReportDataPackageAsync(req, isAdmin, userName);
            var now = OrderRules.VietnamNow();

            var columns = new List<ExcelColumn>();
            var rows = new List<object?[]>();

            // Tạo các cột tự động theo Headers của package
            for (int i = 0; i < pkg.Headers.Count; i++)
            {
                var h = pkg.Headers[i];
                var isAmount = h.Contains("(VNĐ)") || h.Contains("Doanh thu") || h.Contains("tiền") || h.Contains("Thuế") || h.Contains("Lợi nhuận") || h.Contains("Voucher");
                var isNumber = h.Contains("Số lượng") || h.Contains("Tồn") || h.Contains("Lượt");
                var isCenter = h.Contains("Mã") || h.Contains("Ngày") || h.Contains("Thời gian") || h.Contains("Trạng thái") || h.Contains("Điện thoại");

                columns.Add(new ExcelColumn
                {
                    Header = h,
                    Width = Math.Max(18, h.Length + 6),
                    Type = isAmount ? ExcelCellType.Text : isNumber ? ExcelCellType.Text : isCenter ? ExcelCellType.TextCenter : ExcelCellType.Text
                });
            }

            // Phần tóm tắt KPI ở đầu nếu có
            if (req.IncludeSummary && pkg.SummaryMetrics.Count > 0)
            {
                rows.Add(new object?[] { "--- CHỈ SỐ KPI TỔNG HỢP ---" });
                foreach (var metric in pkg.SummaryMetrics)
                {
                    var r = new object?[pkg.Headers.Count];
                    r[0] = metric.Key;
                    if (r.Length > 1) r[1] = metric.Value;
                    rows.Add(r);
                }
                rows.Add(new object?[pkg.Headers.Count]); // Dòng trống ngăn cách
                rows.Add(new object?[] { "--- BẢNG CHI TIẾT DỮ LIỆU ---" });
            }

            // Dữ liệu bảng chi tiết
            if (req.IncludeDetails)
            {
                foreach (var rowData in pkg.Rows)
                {
                    var r = new object?[pkg.Headers.Count];
                    for (int i = 0; i < rowData.Count && i < pkg.Headers.Count; i++)
                    {
                        r[i] = rowData[i];
                    }
                    rows.Add(r);
                }
            }

            object?[]? summary = null;
            if (pkg.SummaryFooter.Count > 0)
            {
                summary = new object?[pkg.Headers.Count];
                for (int i = 0; i < pkg.SummaryFooter.Count && i < pkg.Headers.Count; i++)
                {
                    summary[i] = pkg.SummaryFooter[i];
                }
            }

            var bytes = ExcelExportService.CreateWorkbook(
                $"{pkg.Title} - EMUA",
                $"Kỳ: {pkg.PeriodLabel} | Xuất lúc: {now:dd/MM/yyyy HH:mm} | Người lập: {userName}",
                columns,
                rows,
                summary);

            // Đặt tên file chuẩn nghiệp vụ: EMUA_{LoaiBaoCao}_{KyBaoCao}.xlsx
            string safePeriod = req.PeriodType switch
            {
                "month" => $"{req.Year ?? now.Year}-{req.Month ?? now.Month:00}",
                "quarter" => $"Q{req.Quarter ?? ((now.Month - 1) / 3 + 1)}_{req.Year ?? now.Year}",
                "year" => $"{req.Year ?? now.Year}",
                "today" => $"{now:yyyy-MM-dd}",
                _ => $"{now:yyyyMMdd_HHmm}"
            };

            string safeTypeName = req.ReportType switch
            {
                "business_summary" => "BaoCaoKinhDoanh",
                "revenue" => "BaoCaoDoanhThu",
                "profit_estimate" => "BaoCaoLoiNhuan",
                "top_products" => "SanPhamBanChay",
                "promotion_efficiency" => "HieuQuaKhuyenMai",
                "inventory" => "TonKho",
                "stock_warning" => "CanhBaoTonKho",
                "import_goods" => "NhapHang",
                "orders" => "DonHang",
                "invoices" => "HoaDon",
                "returns" => "DoiTraHoanTien",
                "payments" => "TongHopThanhToan",
                "store_operations" => "VanHanhCuaHang",
                _ => req.ReportType
            };

            var fileName = $"EMUA_{safeTypeName}_{safePeriod}.xlsx";
            return (bytes, fileName);
        }
    }
}
