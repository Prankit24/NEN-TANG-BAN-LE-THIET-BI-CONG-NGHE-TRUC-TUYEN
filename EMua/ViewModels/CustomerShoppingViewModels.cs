using System.ComponentModel.DataAnnotations;

namespace EMua.ViewModels;

public class ProductListViewModel
{
    public string? Keyword { get; set; }
    public string? Category { get; set; }
    public string? Sort { get; set; }
    public bool FavoritesOnly { get; set; }
    public List<ProductCardViewModel> Products { get; set; } = [];
}

public class ProductCardViewModel
{
    public int ProductId { get; set; }
    public int DefaultVariantId { get; set; }
    public bool IsFavorite { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Category { get; set; }
    public string? Brand { get; set; }
    public decimal Price { get; set; }
    public int Stock { get; set; }
    public string? ImageUrl { get; set; }
}

public class ProductDetailsViewModel
{
    public int ProductId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Category { get; set; }
    public string? Brand { get; set; }
    public decimal Price { get; set; }
    public int Stock { get; set; }
    public string ImageUrl { get; set; } = string.Empty;

    // BỘ SƯU TẬP ẢNH SẢN PHẨM DÀNH CHO TRANG CHI TIẾT
    public List<string> ImageUrls { get; set; } = [];

    public int DefaultVariantId { get; set; }
    public string? Description { get; set; }
    public string? Specifications { get; set; }
    public string? Warranty { get; set; }
    public decimal AverageRating { get; set; }
    public int TotalReviews { get; set; }
    public int ReviewsWithImagesCount { get; set; }
    public int PositiveRate { get; set; }
    public Dictionary<int, int> StarCounts { get; set; } = new() { { 5, 0 }, { 4, 0 }, { 3, 0 }, { 2, 0 }, { 1, 0 } };

    public List<ProductVariantViewModel> Variants { get; set; } = [];
    public List<ProductReviewViewModel> Reviews { get; set; } = [];
}

public class ProductVariantViewModel
{
    public int VariantId { get; set; }
    public string Label { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public int Stock { get; set; }
    public string? ImageUrl { get; set; }
}

public class ReviewImageItemViewModel
{
    public int ImageId { get; set; }
    public string ImageUrl { get; set; } = string.Empty;
    public string ThumbnailUrl { get; set; } = string.Empty;
}

public class ProductReviewViewModel
{
    public int ReviewId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public int Rating { get; set; }
    public string? Comment { get; set; }
    public DateTime? CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public string? VariantLabel { get; set; }
    public bool IsVerifiedPurchase { get; set; } = true;
    public List<ReviewImageItemViewModel> Images { get; set; } = [];
}

public class CartViewModel
{
    private const decimal StandardShippingFee = 30000m;
    private const decimal FreeShippingThreshold = 500000m;

    public List<CartItemViewModel> Items { get; set; } = [];
    public int TotalQuantity => Items.Sum(x => x.Quantity);
    public int ItemCount => Items.Count;

    public decimal Subtotal => Items.Sum(x => x.LineTotal);
    public decimal ShippingFee => Subtotal <= 0 ? 0 : (Subtotal >= FreeShippingThreshold ? 0 : StandardShippingFee);

    public string? CouponCode { get; set; }
    public decimal Discount { get; set; }
    public decimal FinalTotal => Math.Max(0m, Subtotal + ShippingFee - Discount);

    public List<CouponOptionViewModel> AvailableCoupons { get; set; } = [];
}

public class CartItemViewModel
{
    public int CartItemId { get; set; }
    public int ProductId { get; set; }
    public int VariantId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string VariantLabel { get; set; } = string.Empty;
    public string? ImageUrl { get; set; }
    public decimal UnitPrice { get; set; }
    public int Quantity { get; set; }
    public int Stock { get; set; }
    public decimal LineTotal => UnitPrice * Quantity;
}

public class OrderDetailItemViewModel
{
    public int ProductId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string VariantLabel { get; set; } = string.Empty;
    public string? ProductImageUrl { get; set; }
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal LineTotal => UnitPrice * Quantity;
}

public class CouponOptionViewModel
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string DiscountText { get; set; } = string.Empty;
    public decimal? MinimumOrder { get; set; }
}

public class OrderListItemViewModel
{
    public int OrderId { get; set; }
    public DateTime? OrderedAt { get; set; }
    public string Status { get; set; } = string.Empty;
    public decimal Total { get; set; }
    public List<OrderItemSummaryViewModel> Items { get; set; } = new();
    public int ItemCount { get; internal set; }

    public EMua.Services.ReviewEligibilityState ReviewState { get; set; } = EMua.Services.ReviewEligibilityState.NotEligible;
    public string ReviewStatusLabel { get; set; } = string.Empty;
    public string? ReviewRemainingText { get; set; }
    public DateTime? ReviewDeadline { get; set; }
}

public class OrderItemSummaryViewModel
{
    public int ProductId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string ProductImageUrl { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal Price { get; set; }
}

public class OrderDetailsViewModel
{
    public decimal Subtotal { get; set; }
    public decimal? ShippingFee { get; set; }
    public decimal? Discount { get; set; }
    public bool CanEdit { get; set; }
    public bool CanCancel { get; set; }
    public string? EditBlockedReason { get; set; }

    public int OrderId { get; set; }
    public DateTime? OrderedAt { get; set; }
    public decimal Total { get; set; }
    public string Status { get; set; } = string.Empty;
    public string RecipientName { get; set; } = string.Empty;
    public string RecipientPhone { get; set; } = string.Empty;
    public string ShippingAddress { get; set; } = string.Empty;
    public string PaymentMethod { get; set; } = string.Empty;
    public string PaymentStatus { get; set; } = string.Empty;
    public List<CartItemViewModel> Items { get; set; } = [];
    public List<OrderStatusViewModel> StatusHistory { get; set; } = [];

    public DateTime? EstimatedDeliveryDate { get; set; }
    public string? DeliveryProofImageUrl { get; set; }

    public bool IsOrderReviewed { get; set; }
    public List<int> ReviewedProductIds { get; set; } = [];
    public EMua.Services.ReviewEligibilityResult? OrderReviewEligibility { get; set; }
    public Dictionary<int, ItemReviewInfoViewModel> ItemReviews { get; set; } = new();
}

public class ItemReviewInfoViewModel
{
    public int ProductId { get; set; }
    public int OrderDetailId { get; set; }
    public EMua.Services.ReviewEligibilityState State { get; set; }
    public bool CanCreate { get; set; }
    public bool CanEdit { get; set; }
    public string StatusLabel { get; set; } = string.Empty;
    public string ReasonMessage { get; set; } = string.Empty;
    public string? RemainingText { get; set; }
    public DateTime? ReviewDeadline { get; set; }
    public int? ReviewId { get; set; }
    public int? Rating { get; set; }
    public string? Comment { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public int ImageCount { get; set; }
}

public class OrderStatusViewModel
{
    public string Status { get; set; } = string.Empty;
    public string? Description { get; set; }
    public DateTime Time { get; set; }
}

public class ReviewCreateViewModel
{
    public int ReviewId { get; set; }
    public bool IsEditMode { get; set; }
    public int ProductId { get; set; }
    public int OrderId { get; set; }
    public int OrderDetailId { get; set; }

    public string? ProductName { get; set; }
    public string? VariantLabel { get; set; }
    public string? ProductImageUrl { get; set; }
    public DateTime? ReviewDeadline { get; set; }
    public string? RemainingText { get; set; }

    [Range(1, 5, ErrorMessage = "Vui lòng chọn mức đánh giá từ 1 đến 5 sao.")]
    public int Rating { get; set; }

    [Required(ErrorMessage = "Vui lòng nhập nhận xét.")]
    [MinLength(10, ErrorMessage = "Nhận xét cần tối thiểu 10 ký tự để đảm bảo chất lượng.")]
    [StringLength(1000, ErrorMessage = "Nhận xét không được vượt quá 1.000 ký tự.")]
    public string Comment { get; set; } = string.Empty;

    public List<ReviewImageItemViewModel> ExistingImages { get; set; } = [];
    public List<int> RemovedImageIds { get; set; } = [];
}

public class CheckoutSuccessViewModel
{
    public int OrderId { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal Total { get => TotalAmount; set => TotalAmount = value; }
    public bool IsPaid => PaymentStatus == "Đã thanh toán";
    public string PaymentMethod { get; set; } = "COD";
    public string PaymentStatus { get; set; } = "Chưa thanh toán";

    public string FullName { get; set; } = string.Empty;
    public string PhoneNumber { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;

    public string? BankQrUrl { get; set; }
    public string? MomoQrUrl { get; set; }
    public string TransferContent { get; set; } = string.Empty;

    public List<CheckoutItemViewModel> Items { get; set; } = [];
}