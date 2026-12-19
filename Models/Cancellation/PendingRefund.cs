namespace SmashCourt_BE.Models.Cancellation;

/// <summary>
/// Khoản hoàn đang chờ nhân viên xác nhận, đọc bằng projection (không track) sau khi đã khóa đơn: không mang đối tượng Payment đã nạp từ
/// trước nên không có đường ghi đè cột của Payment từ bản cũ (L3b, P6-68).
/// </summary>
public sealed record PendingRefund(Guid Id, Guid PaymentId, decimal Amount, decimal RefundPercent);
