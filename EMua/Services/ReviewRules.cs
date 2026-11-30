using System;
using System.Collections.Generic;
using System.Linq;
using EMua.Models.Database;

namespace EMua.Services;

public enum ReviewEligibilityState
{
    NotEligible = 0,       // Chưa đủ điều kiện đánh giá (chưa hoàn thành / chưa thanh toán)
    Eligible = 1,          // Có thể đánh giá
    ExpiringSoon = 2,      // Sắp hết hạn đánh giá (<= 48 giờ)
    Expired = 3,           // Đã hết hạn đánh giá
    Reviewed = 4,          // Đã đánh giá
    LockedByReturn = 5,    // Tạm khóa do đổi trả
    BlockedByRefund = 6    // Không đủ điều kiện do đã trả hàng hoặc hoàn tiền
}

public sealed record ReviewEligibilityResult(
    ReviewEligibilityState State,
    bool CanCreate,
    bool CanEdit,
    DateTime? CompletedAt,
    DateTime? ReturnDeadline,
    DateTime? ReviewDeadline,
    string StatusLabel,
    string ReasonMessage,
    string? RemainingText
)
{
    public bool IsExpiringSoon => State == ReviewEligibilityState.ExpiringSoon;
}

public static class ReviewRules
{
    public const int DefaultReviewDays = 10;
    public const int DefaultReturnDays = 7;
    public const int ExpiringSoonHours = 48;
    public const int MinCommentLength = 10;
    public const int MaxCommentLength = 1000; // Đồng bộ với cột BinhLuan varchar(1000)

    private static readonly string[] CompletedLogStatuses =
    {
        OrderRules.Completed,
        "Đã giao",
        "Hoàn thành",
        "Giao hàng thành công",
        "Đã giao hàng"
    };

    private static readonly string[] ActiveReturnStatuses =
    {
        OrderRules.ReturnRequested,
        OrderRules.Returning,
        OrderRules.ReturnReceived
    };

    /// <summary>
    /// Xác định thời điểm hoàn thành đơn hàng thực tế: ưu tiên DonHang.NgayHoanThanh, sau đó đến LichSuVanChuyen.
    /// Không tự động lấy NgayDat thay thế nếu không xác định được thời điểm hoàn thành đáng tin cậy.
    /// </summary>
    public static DateTime? ResolveCompletedAt(DonHang order, IEnumerable<LichSuVanChuyen>? logs)
    {
        if (order == null) return null;

        if (order.NgayHoanThanh.HasValue)
            return order.NgayHoanThanh.Value;

        var logList = logs?.ToList() ?? order.LichSuVanChuyens?.ToList() ?? new List<LichSuVanChuyen>();

        var completedLog = logList
            .Where(x => !string.IsNullOrWhiteSpace(x.TrangThai) &&
                        CompletedLogStatuses.Contains(x.TrangThai.Trim(), StringComparer.OrdinalIgnoreCase))
            .OrderByDescending(x => x.ThoiGian)
            .FirstOrDefault();

        if (completedLog != null)
            return completedLog.ThoiGian;

        return null;
    }

    /// <summary>
    /// Công thức nghiệp vụ: ReviewDeadline = Min(CompletedAt + 10 ngày, ReturnDeadline).
    /// Hiện tại chính sách đổi trả của EMUA là 7 ngày kể từ khi hoàn thành (OrderWorkflowService).
    /// </summary>
    public static (DateTime? ReturnDeadline, DateTime? ReviewDeadline) CalculateDeadlines(
        DateTime? completedAt,
        bool hasReturnPolicy = true,
        int returnDays = DefaultReturnDays)
    {
        if (!completedAt.HasValue)
            return (null, null);

        var maxReviewDeadline = completedAt.Value.AddDays(DefaultReviewDays);
        if (!hasReturnPolicy)
            return (null, maxReviewDeadline);

        var returnDeadline = completedAt.Value.AddDays(returnDays);
        var reviewDeadline = returnDeadline < maxReviewDeadline ? returnDeadline : maxReviewDeadline;
        return (returnDeadline, reviewDeadline);
    }

    /// <summary>
    /// Đánh giá toàn bộ điều kiện đánh giá cho 1 sản phẩm trong 1 đơn hàng tại thời điểm OrderRules.VietnamNow().
    /// </summary>
    public static ReviewEligibilityResult Evaluate(
        DonHang order,
        IEnumerable<LichSuVanChuyen>? logs,
        IEnumerable<ThanhToan>? payments,
        bool alreadyReviewedInOrder,
        bool hasReturnPolicy = true)
    {
        var now = OrderRules.VietnamNow();
        var status = OrderRules.Normalize(order.TrangThaiDonHang);
        var paymentList = payments?.ToList() ?? order.ThanhToans?.ToList() ?? new List<ThanhToan>();
        var isPaid = paymentList.Any(p => OrderRules.IsPaid(p.TrangThai));

        // 1. Đã hoàn tiền toàn bộ
        if (status == OrderRules.Refunded || paymentList.Any(p => p.TrangThai == OrderRules.Refunded))
        {
            return new ReviewEligibilityResult(
                ReviewEligibilityState.BlockedByRefund,
                CanCreate: false,
                CanEdit: false,
                CompletedAt: null,
                ReturnDeadline: null,
                ReviewDeadline: null,
                StatusLabel: "Không đủ điều kiện (Đã hoàn tiền)",
                ReasonMessage: "Sản phẩm/đơn hàng đã hoàn tiền nên không thể gửi đánh giá mới.",
                RemainingText: null);
        }

        // 2. Đang trong quá trình đổi trả
        if (ActiveReturnStatuses.Contains(status))
        {
            var completedDuringReturn = ResolveCompletedAt(order, logs);
            var (retDead, revDead) = CalculateDeadlines(completedDuringReturn, hasReturnPolicy);

            return new ReviewEligibilityResult(
                ReviewEligibilityState.LockedByReturn,
                CanCreate: false,
                CanEdit: false,
                CompletedAt: completedDuringReturn,
                ReturnDeadline: retDead,
                ReviewDeadline: revDead,
                StatusLabel: "Tạm khóa do đổi trả",
                ReasonMessage: $"Đơn hàng đang ở trạng thái \"{status}\". Chức năng đánh giá tạm khóa cho đến khi xử lý xong.",
                RemainingText: null);
        }

        // 3. Kiểm tra đơn hàng đã hoàn thành hợp lệ (bao gồm trường hợp Từ chối đổi trả quay về hoàn thành)
        bool isOrderCompleted = status == OrderRules.Completed || status == OrderRules.ReturnRejected;
        if (!isOrderCompleted || !isPaid)
        {
            return new ReviewEligibilityResult(
                ReviewEligibilityState.NotEligible,
                CanCreate: false,
                CanEdit: false,
                CompletedAt: null,
                ReturnDeadline: null,
                ReviewDeadline: null,
                StatusLabel: "Chưa đủ điều kiện đánh giá",
                ReasonMessage: status == OrderRules.Cancelled
                    ? "Đơn hàng đã bị hủy, không thể đánh giá."
                    : "Chỉ có thể đánh giá sau khi đơn hàng giao thành công và đã thanh toán.",
                RemainingText: null);
        }

        // 4. Tính thời hạn đánh giá dựa trên CompletedAt thực tế
        var completedAt = ResolveCompletedAt(order, logs);
        var (returnDeadline, reviewDeadline) = CalculateDeadlines(completedAt, hasReturnPolicy);

        if (!reviewDeadline.HasValue)
        {
            return new ReviewEligibilityResult(
                ReviewEligibilityState.NotEligible,
                CanCreate: false,
                CanEdit: false,
                CompletedAt: completedAt,
                ReturnDeadline: returnDeadline,
                ReviewDeadline: null,
                StatusLabel: "Chưa đủ điều kiện đánh giá",
                ReasonMessage: "Chưa xác định được thời điểm hoàn thành đơn hàng.",
                RemainingText: null);
        }

        var remaining = reviewDeadline.Value - now;
        bool isExpired = remaining <= TimeSpan.Zero;

        // 5. Nếu đã đánh giá sản phẩm này trong đơn hàng
        if (alreadyReviewedInOrder)
        {
            return new ReviewEligibilityResult(
                ReviewEligibilityState.Reviewed,
                CanCreate: false,
                CanEdit: !isExpired,
                CompletedAt: completedAt,
                ReturnDeadline: returnDeadline,
                ReviewDeadline: reviewDeadline,
                StatusLabel: "Đã đánh giá",
                ReasonMessage: isExpired
                    ? "Bạn đã đánh giá sản phẩm này (đã hết thời hạn chỉnh sửa)."
                    : "Bạn đã đánh giá sản phẩm này. Có thể chỉnh sửa trong thời hạn.",
                RemainingText: isExpired ? null : FormatRemaining(remaining));
        }

        // 6. Hết thời hạn đánh giá
        if (isExpired)
        {
            return new ReviewEligibilityResult(
                ReviewEligibilityState.Expired,
                CanCreate: false,
                CanEdit: false,
                CompletedAt: completedAt,
                ReturnDeadline: returnDeadline,
                ReviewDeadline: reviewDeadline,
                StatusLabel: "Đã hết hạn đánh giá",
                ReasonMessage: $"Đã quá thời hạn đánh giá (hạn cuối {reviewDeadline.Value:dd/MM/yyyy HH:mm}).",
                RemainingText: null);
        }

        // 7. Còn thời hạn: phân biệt Sắp hết hạn (<= 48h) và Có thể đánh giá
        var remText = FormatRemaining(remaining);
        if (remaining.TotalHours <= ExpiringSoonHours)
        {
            return new ReviewEligibilityResult(
                ReviewEligibilityState.ExpiringSoon,
                CanCreate: true,
                CanEdit: false,
                CompletedAt: completedAt,
                ReturnDeadline: returnDeadline,
                ReviewDeadline: reviewDeadline,
                StatusLabel: "Sắp hết hạn đánh giá",
                ReasonMessage: $"Còn {remText} để đánh giá (hạn cuối {reviewDeadline.Value:dd/MM/yyyy HH:mm}).",
                RemainingText: remText);
        }

        return new ReviewEligibilityResult(
            ReviewEligibilityState.Eligible,
            CanCreate: true,
            CanEdit: false,
            CompletedAt: completedAt,
            ReturnDeadline: returnDeadline,
            ReviewDeadline: reviewDeadline,
            StatusLabel: "Có thể đánh giá",
            ReasonMessage: $"Còn {remText} để đánh giá (hạn cuối {reviewDeadline.Value:dd/MM/yyyy HH:mm}).",
            RemainingText: remText);
    }

    public static string FormatRemaining(TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero) return "0 giờ";
        if (remaining.TotalDays >= 1)
        {
            var days = (int)Math.Floor(remaining.TotalDays);
            var hours = remaining.Hours;
            return hours > 0 ? $"{days} ngày {hours} giờ" : $"{days} ngày";
        }
        var totalHours = Math.Max(1, (int)Math.Ceiling(remaining.TotalHours));
        return $"{totalHours} giờ";
    }
}
