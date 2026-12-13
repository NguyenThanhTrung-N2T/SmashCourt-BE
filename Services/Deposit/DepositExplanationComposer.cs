using System.Globalization;
using SmashCourt_BE.Helpers;
using SmashCourt_BE.Integrations.Tadss.DTOs;

namespace SmashCourt_BE.Services.Deposit;

/// <summary>
/// Soạn câu giải thích vì sao khách bị nâng mức cọc, chỉ từ số liệu của <c>riskAssessment</c> (không dùng chuỗi lý do của TADSS).
/// Câu được lưu cố định cùng đơn nên ghi ngày tuyệt đối theo giờ Việt Nam, không ghi "cách đây N ngày". Hàm thuần: không I/O.
/// </summary>
public static class DepositExplanationComposer
{
    // Null khi không có gì để giải thích: không có đánh giá rủi ro, cọc không cao hơn mức thường, hoặc không có lần thiệt hại nào
    public static string? Compose(TadssRiskAssessmentDto? risk, decimal depositRate)
    {
        // So sau khi làm tròn như lúc in, để không bao giờ in hai tỷ lệ bằng nhau
        if (risk == null || risk.AdverseCount < 1 || RoundPercent(depositRate) <= RoundPercent(risk.BaseDepositRate))
            return null;

        var sentence = $"Cọc {FormatPercent(depositRate)} % (mức thường {FormatPercent(risk.BaseDepositRate)} %) " +
                       $"vì bạn có {risk.AdverseCount.ToString(CultureInfo.InvariantCulture)} lần không đến hoặc hủy sát giờ";
        if (risk.LastAdverseAt is { } lastAdverseAt)
            sentence += $", gần nhất ngày {FormatVietnamDate(lastAdverseAt)}";
        sentence += ".";

        return risk.CompletionsToBaseRate switch
        {
            null => $"{sentence} Đến chơi đầy đủ thêm hơn 50 lần nữa thì cọc về mức thường.",
            >= 1 and var completions =>
                $"{sentence} Đến chơi đầy đủ thêm {completions.ToString(CultureInfo.InvariantCulture)} lần nữa thì cọc về mức thường.",
            _ => sentence
        };
    }

    // Tỷ lệ [0, 1] ra phần trăm tối đa hai số lẻ, dấu phẩy thập phân kiểu Việt Nam: 0,8 → "80", 0,5333 → "53,33"
    private static string FormatPercent(decimal rate) =>
        RoundPercent(rate).ToString("0.##", CultureInfo.InvariantCulture).Replace('.', ',');

    private static decimal RoundPercent(decimal rate) => Math.Round(rate * 100m, 2, MidpointRounding.AwayFromZero);

    private static string FormatVietnamDate(DateTimeOffset moment) =>
        DateTimeHelper.ToVietnamTime(moment.UtcDateTime).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
}
