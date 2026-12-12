namespace SmashCourt_BE.Integrations.Tadss.DTOs;

/// <summary>Số liệu giải thích vì sao strategy nâng mức cọc; chỉ có khi quyết định APPROVED bị nâng theo rủi ro của khách.</summary>
public class TadssRiskAssessmentDto
{
    /// <summary>Tỷ lệ cọc khi không nâng, trong [0, 1].</summary>
    public required decimal BaseDepositRate { get; set; }
    /// <summary>Điểm rủi ro (xác suất thiệt hại ước lượng), trong [0, 1].</summary>
    public required decimal RiskScore { get; set; }
    /// <summary>Số lần thiệt hại được tính (không đến, hủy muộn...).</summary>
    public required int AdverseCount { get; set; }
    /// <summary>Số đơn đã kết thúc được tính.</summary>
    public required int SettledCount { get; set; }
    /// <summary>Thời điểm thiệt hại gần nhất; null khi request không có sự kiện có ngày.</summary>
    public DateTimeOffset? LastAdverseAt { get; set; }
    /// <summary>Số lần hoàn tất thêm để cọc về mức thường (0…50); null khi cần nhiều hơn 50.</summary>
    public int? CompletionsToBaseRate { get; set; }
}
