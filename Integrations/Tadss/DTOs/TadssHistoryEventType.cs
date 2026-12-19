namespace SmashCourt_BE.Integrations.Tadss.DTOs;

/// <summary>Loại sự kiện có ngày trong <c>customer.history.events</c>; mỗi loại ứng với một bộ đếm của lịch sử.</summary>
public enum TadssHistoryEventType
{
    COMPLETED,
    NO_SHOW,
    LATE_CANCELLED,
    CANCELLED,
    PAYMENT_EXPIRED
}
