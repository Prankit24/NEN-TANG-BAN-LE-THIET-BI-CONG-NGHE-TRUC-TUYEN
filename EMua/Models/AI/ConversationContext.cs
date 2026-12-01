using System;
using System.Collections.Generic;

namespace EMua.Models.AI;

/// <summary>
/// Ngữ cảnh hội thoại đa lượt cho Chatbot & Tư vấn thông minh, lưu giữ các điều kiện đã xác nhận.
/// </summary>
public class ConversationContext
{
    public ShoppingProfile? ActiveProfile { get; set; }
    public List<string> ConfirmedConstraints { get; set; } = new();
    public int? FocusedProductId { get; set; }
    public List<int> LastSuggestedProductIds { get; set; } = new();
    public int TurnCount { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
