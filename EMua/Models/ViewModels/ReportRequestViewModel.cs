using System;
using System.Collections.Generic;

namespace EMua.Models.ViewModels
{
    public class ReportRequestViewModel
    {
        /// <summary>
        /// Nhóm báo cáo: business (Kinh doanh), inventory (Kho hàng), transaction (Giao dịch), operation (Vận hành)
        /// </summary>
        public string ReportGroup { get; set; } = "business";

        /// <summary>
        /// Loại báo cáo: 
        /// - Kinh doanh: business_summary, revenue, profit_estimate, top_products, promotion_efficiency
        /// - Kho hàng: inventory, import_goods, stock_warning
        /// - Giao dịch: orders, invoices, returns, payments
        /// - Vận hành: store_operations
        /// </summary>
        public string ReportType { get; set; } = "business_summary";

        /// <summary>
        /// Kỳ báo cáo: today, yesterday, this_week, last_week, this_month, last_month, month, quarter, year, custom
        /// </summary>
        public string PeriodType { get; set; } = "this_month";

        public int? Year { get; set; }
        public int? Month { get; set; }
        public int? Quarter { get; set; }

        public DateTime? FromDate { get; set; }
        public DateTime? ToDate { get; set; }

        // Bộ lọc động
        public int? CategoryId { get; set; }
        public int? BrandId { get; set; }
        public string? OrderStatus { get; set; }
        public string? PaymentMethod { get; set; }
        public string? StockStatus { get; set; } // all, in, low, out
        public int TopLimit { get; set; } = 20;

        // Tùy chọn nội dung
        public bool IncludeSummary { get; set; } = true;
        public bool IncludeDetails { get; set; } = true;

        // Định dạng xuất: preview, excel, print
        public string ExportFormat { get; set; } = "excel";
    }

    public class ReportPreviewResult
    {
        public string Title { get; set; } = string.Empty;
        public string Subtitle { get; set; } = string.Empty;
        public string PeriodLabel { get; set; } = string.Empty;
        public int TotalRecords { get; set; }
        public bool HasLimitWarning { get; set; }
        public string WarningMessage { get; set; } = string.Empty;

        // Các chỉ số KPI tổng hợp chính
        public Dictionary<string, string> SummaryMetrics { get; set; } = new();

        // Xem trước một số dòng dữ liệu mẫu (tối đa 5-10 dòng)
        public List<string> Headers { get; set; } = new();
        public List<List<string>> PreviewRows { get; set; } = new();
    }

    public class ReportDataPackage
    {
        public string Title { get; set; } = string.Empty;
        public string Subtitle { get; set; } = string.Empty;
        public string PeriodLabel { get; set; } = string.Empty;
        public string FilterSummary { get; set; } = string.Empty;
        public DateTime GeneratedAt { get; set; }
        public string CreatedBy { get; set; } = "Hệ thống";
        public string Note { get; set; } = string.Empty;
        public bool IsLandscape { get; set; }

        public Dictionary<string, string> SummaryMetrics { get; set; } = new();
        public List<string> Headers { get; set; } = new();
        public List<List<string>> Rows { get; set; } = new();
        public List<string> SummaryFooter { get; set; } = new();

        public int TotalRecords => Rows.Count;
    }
}
