namespace SmashCourt_BE.Integrations.Tadss.DTOs;

/// <summary>Một sự kiện có ngày trong lịch sử khách. Thời điểm có offset và trước <c>requestedAt</c>.</summary>
public class TadssHistoryEventDto
{
    public required TadssHistoryEventType Type { get; set; }
    public required DateTimeOffset OccurredAt { get; set; }
}
