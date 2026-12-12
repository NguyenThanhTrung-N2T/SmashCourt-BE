using SmashCourt_BE.Models.Enums;

namespace SmashCourt_BE.Models.Deposit;

/// <summary>
/// Một sự kiện có ngày trong lịch sử khách gửi TADSS.
/// </summary>
/// <param name="OccurredAtUtc">Giờ kết thúc chơi (hoàn tất, không đến) hoặc lúc hủy</param>
/// <param name="BookingId">Chỉ dùng làm khóa phụ khi sắp xếp, không gửi TADSS</param>
public sealed record CustomerHistoryEvent(CustomerHistoryEventType Type, DateTime OccurredAtUtc, Guid BookingId);
