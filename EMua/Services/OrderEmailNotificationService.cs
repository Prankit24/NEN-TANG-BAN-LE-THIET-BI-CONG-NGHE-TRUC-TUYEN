using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Threading.Channels;
using EMua.Data;
using EMua.Helpers;
using Microsoft.EntityFrameworkCore;

namespace EMua.Services;

public sealed record OrderEmailWorkItem(int OrderId, string EventType, string? Note = null);

public interface IOrderEmailQueue
{
    void Enqueue(int orderId, string eventType, string? note = null);
}

public sealed class OrderEmailQueue : IOrderEmailQueue
{
    private readonly Channel<OrderEmailWorkItem> _channel;
    private readonly ConcurrentDictionary<string, DateTime> _recentKeys = new();

    public OrderEmailQueue()
    {
        _channel = Channel.CreateBounded<OrderEmailWorkItem>(new BoundedChannelOptions(200)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
    }

    public ChannelReader<OrderEmailWorkItem> Reader => _channel.Reader;

    public void Enqueue(int orderId, string eventType, string? note = null)
    {
        if (orderId <= 0 || string.IsNullOrWhiteSpace(eventType)) return;

        var now = DateTime.UtcNow;
        var dedupeKey = $"{orderId}:{eventType}";
        if (_recentKeys.TryGetValue(dedupeKey, out var last) && (now - last).TotalSeconds < 30)
            return;

        _recentKeys[dedupeKey] = now;
        if (_recentKeys.Count > 500)
        {
            foreach (var kv in _recentKeys)
            {
                if ((now - kv.Value).TotalMinutes > 5)
                    _recentKeys.TryRemove(kv.Key, out _);
            }
        }

        _channel.Writer.TryWrite(new OrderEmailWorkItem(orderId, eventType, note));
    }
}

public sealed class OrderEmailBackgroundService : BackgroundService
{
    private readonly OrderEmailQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<OrderEmailBackgroundService> _logger;

    public OrderEmailBackgroundService(
        OrderEmailQueue queue,
        IServiceScopeFactory scopeFactory,
        ILogger<OrderEmailBackgroundService> logger)
    {
        _queue = queue;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var item in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            await ProcessItemAsync(item, stoppingToken);
        }
    }

    private async Task ProcessItemAsync(OrderEmailWorkItem item, CancellationToken ct)
    {
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<EMuaDbContext>();
                var emailSender = scope.ServiceProvider.GetRequiredService<IAppEmailSender>();
                var contactService = scope.ServiceProvider.GetRequiredService<ContactSettingsService>();

                var order = await db.DonHangs
                    .AsNoTracking()
                    .Include(x => x.MaNguoiDungNavigation)
                    .Include(x => x.ThanhToans)
                    .Include(x => x.ChiTietDonHangs)
                        .ThenInclude(d => d.MaBienTheNavigation)
                            .ThenInclude(v => v.MaSanPhamNavigation)
                    .AsSplitQuery()
                    .FirstOrDefaultAsync(x => x.MaDonHang == item.OrderId, ct);

                if (order == null) return;

                var toEmail = order.MaNguoiDungNavigation?.Email?.Trim();
                if (string.IsNullOrWhiteSpace(toEmail) || !toEmail.Contains('@'))
                {
                    _logger.LogWarning("Bỏ qua email đơn #{OrderId}: không có email hợp lệ.", item.OrderId);
                    return;
                }

                _logger.LogInformation("Email Queue Processing: OrderId={OrderId}, Event={EventType}, Attempt={Attempt}", item.OrderId, item.EventType, attempt);
                var contact = contactService.Get();
                var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
                var baseUrl = (config["AppSettings:BaseUrl"] ?? "https://emua.id.vn").TrimEnd('/');
                var (subject, heading, badgeColor) = GetEventMeta(item.OrderId, item.EventType);
                var html = BuildEmailHtml(order, item, heading, badgeColor, contact.Hotline, baseUrl);

                await emailSender.SendAsync(toEmail, subject, html);
                _logger.LogInformation("Email SMTP Accepted: OrderId={OrderId}, Event={EventType}, To={ToEmail}", item.OrderId, item.EventType, toEmail);
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lỗi gửi email đơn #{OrderId} ({EventType}) lần {Attempt}/2.", item.OrderId, item.EventType, attempt);
                if (attempt < 2)
                {
                    await Task.Delay(2000, ct);
                }
            }
        }
    }

    private static (string Subject, string Heading, string BadgeColor) GetEventMeta(int orderId, string eventType) =>
        eventType switch
        {
            "ORDER_CREATED" => ($"[EMUA] Đặt hàng thành công #{orderId}", "Đặt hàng thành công", "#315EFB"),
            "PAYMENT_SUCCESS" => ($"[EMUA] Thanh toán thành công #{orderId}", "Thanh toán thành công", "#16a34a"),
            "ORDER_CONFIRMED" => ($"[EMUA] Đơn hàng #{orderId} đã được xác nhận", "Đơn hàng đã xác nhận", "#315EFB"),
            "ORDER_SHIPPING" => ($"[EMUA] Đơn hàng #{orderId} đang được giao", "Đơn hàng đang giao", "#0284c7"),
            "ORDER_DELIVERED" => ($"[EMUA] Đơn hàng #{orderId} đã giao thành công", "Giao hàng thành công", "#16a34a"),
            "ORDER_CANCELLED" => ($"[EMUA] Đơn hàng #{orderId} đã bị hủy", "Đơn hàng đã hủy", "#dc2626"),
            "RETURN_UPDATED" => ($"[EMUA] Cập nhật yêu cầu đổi trả #{orderId}", "Cập nhật đổi trả / hoàn tiền", "#d97706"),
            _ => ($"[EMUA] Cập nhật đơn hàng #{orderId}", "Cập nhật đơn hàng", "#315EFB")
        };

    private static string BuildEmailHtml(
        Models.Database.DonHang order,
        OrderEmailWorkItem item,
        string heading,
        string badgeColor,
        string? hotline,
        string baseUrl)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);

        var rows = new StringBuilder();
        decimal subtotal = 0m;
        foreach (var d in order.ChiTietDonHangs)
        {
            var prodName = E(d.MaBienTheNavigation?.MaSanPhamNavigation?.TenSanPham ?? "Sản phẩm");
            var variantText = !string.IsNullOrWhiteSpace(d.MaBienTheNavigation?.MauSac)
                ? $" ({E(d.MaBienTheNavigation.MauSac)})"
                : "";
            var lineTotal = d.SoLuong * d.DonGia;
            subtotal += lineTotal;

            rows.Append($@"
                <tr>
                    <td style='padding:10px 8px;border-bottom:1px solid #e2e8f0;color:#172033;font-size:14px;'>{prodName}<span style='color:#64748b;font-size:12px;'>{variantText}</span></td>
                    <td style='padding:10px 8px;border-bottom:1px solid #e2e8f0;text-align:center;color:#172033;font-size:14px;'>{d.SoLuong}</td>
                    <td style='padding:10px 8px;border-bottom:1px solid #e2e8f0;text-align:right;color:#172033;font-size:14px;'>{d.DonGia:N0} ₫</td>
                </tr>");
        }

        var vnTime = TimeZoneHelper.NowVietnam().ToString("HH:mm, dd/MM/yyyy");
        var trackUrl = $"{baseUrl}/Order/Details/{order.MaDonHang}";
        var supportLine = string.IsNullOrWhiteSpace(hotline) ? "1900 1234" : E(hotline);
        var noteHtml = string.IsNullOrWhiteSpace(item.Note)
            ? ""
            : $"<p style='margin:12px 0 0;padding:10px 12px;background:#f8fafc;border-left:3px solid {badgeColor};color:#334155;font-size:13px;'>{E(item.Note)}</p>";

        return $@"<!DOCTYPE html>
<html lang='vi'>
<head><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1.0'></head>
<body style='margin:0;padding:0;background:#f1f5f9;font-family:Arial,Helvetica,sans-serif;'>
<table role='presentation' width='100%' cellspacing='0' cellpadding='0' style='background:#f1f5f9;padding:24px 12px;'>
<tr><td align='center'>
<table role='presentation' width='600' cellspacing='0' cellpadding='0' style='max-width:600px;width:100%;background:#ffffff;border-radius:10px;overflow:hidden;border:1px solid #dce3ed;'>
  <tr>
    <td style='background:#315EFB;padding:20px 24px;color:#ffffff;'>
      <div style='font-size:20px;font-weight:bold;letter-spacing:0.5px;'>EMUA</div>
      <div style='font-size:13px;opacity:0.9;margin-top:4px;'>Thông báo đơn hàng #{order.MaDonHang}</div>
    </td>
  </tr>
  <tr>
    <td style='padding:24px;'>
      <span style='display:inline-block;padding:4px 10px;border-radius:999px;background:{badgeColor};color:#ffffff;font-size:12px;font-weight:bold;'>{E(heading)}</span>
      <p style='margin:14px 0 6px;color:#172033;font-size:14px;'>Xin chào <strong>{E(order.HoTenNhanHang ?? "Quý khách")}</strong>,</p>
      <p style='margin:0 0 12px;color:#475569;font-size:14px;'>Đơn hàng <strong>#{order.MaDonHang}</strong> của bạn đã được cập nhật vào lúc <strong>{vnTime} (UTC+7)</strong>.</p>
      {noteHtml}
      <table role='presentation' width='100%' cellspacing='0' cellpadding='0' style='margin-top:16px;border-collapse:collapse;'>
        <thead>
          <tr style='background:#f8fafc;'>
            <th style='padding:10px 8px;text-align:left;font-size:12px;color:#64748b;border-bottom:1px solid #dce3ed;'>Sản phẩm</th>
            <th style='padding:10px 8px;text-align:center;font-size:12px;color:#64748b;border-bottom:1px solid #dce3ed;'>SL</th>
            <th style='padding:10px 8px;text-align:right;font-size:12px;color:#64748b;border-bottom:1px solid #dce3ed;'>Đơn giá</th>
          </tr>
        </thead>
        <tbody>{rows}</tbody>
      </table>
      <table role='presentation' width='100%' cellspacing='0' cellpadding='0' style='margin-top:14px;font-size:14px;color:#172033;'>
        <tr><td style='padding:4px 0;color:#64748b;'>Tạm tính:</td><td style='text-align:right;'>{subtotal:N0} ₫</td></tr>
        <tr><td style='padding:4px 0;color:#64748b;'>Giảm giá:</td><td style='text-align:right;'>-{(order.TienGiamGiaDaChot ?? 0m):N0} ₫</td></tr>
        <tr><td style='padding:4px 0;color:#64748b;'>Phí vận chuyển:</td><td style='text-align:right;'>{(order.PhiVanChuyenDaChot ?? 0m):N0} ₫</td></tr>
        <tr><td style='padding:8px 0 0;font-weight:bold;font-size:16px;border-top:1px solid #dce3ed;'>Tổng thanh toán:</td><td style='padding:8px 0 0;text-align:right;font-weight:bold;font-size:16px;color:#315EFB;border-top:1px solid #dce3ed;'>{(order.TongTien ?? 0m):N0} ₫</td></tr>
      </table>
      <p style='margin:14px 0 0;font-size:13px;color:#475569;'>
        Phương thức thanh toán: <strong>{E(order.ThanhToans.OrderByDescending(x => x.NgayTao).FirstOrDefault()?.PhuongThuc ?? "COD")}</strong> |
        Trạng thái thanh toán: <strong>{E(order.ThanhToans.OrderByDescending(x => x.NgayTao).FirstOrDefault()?.TrangThai ?? "Chưa thanh toán")}</strong> |
        Trạng thái đơn: <strong>{E(order.TrangThaiDonHang)}</strong>
      </p>
      <div style='margin:22px 0 8px;text-align:center;'>
        <a href='{trackUrl}' style='display:inline-block;padding:12px 24px;background:#315EFB;color:#ffffff;text-decoration:none;border-radius:6px;font-weight:bold;font-size:14px;'>Theo dõi đơn hàng</a>
      </div>
    </td>
  </tr>
  <tr>
    <td style='background:#f8fafc;padding:14px 24px;border-top:1px solid #dce3ed;font-size:12px;color:#64748b;text-align:center;'>
      Cần hỗ trợ? Liên hệ Hotline: <strong>{supportLine}</strong> — EMUA Technology Store
    </td>
  </tr>
</table>
</td></tr>
</table>
</body>
</html>";
    }
}
