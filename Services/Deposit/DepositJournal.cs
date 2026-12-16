using System.Globalization;
using SmashCourt_BE.Models.Deposit;
using SmashCourt_BE.Models.Enums;

namespace SmashCourt_BE.Services.Deposit;

/// <summary>
/// Dòng "Nhật ký cọc" cho người vận hành: mỗi đơn online một dòng lúc BE nhận quyết định cọc, thêm một dòng khi Quản lý duyệt hoặc từ chối.
/// Chỉ có mã đơn, chiến lược, kết quả, mức cọc và tên người duyệt; không có thông tin khách. Dashboard lọc theo <see cref="Marker"/>.
/// </summary>
public static class DepositJournal
{
    public const string Marker = "Nhật ký cọc:";

    public const string DecisionTemplate = "Nhật ký cọc: đơn {BookingCode} | chiến lược {Strategy} | {Outcome} | {Deposit}";

    public const string ApprovalTemplate = "Nhật ký cọc: đơn {BookingCode} | {Approver} {ApprovalAction} | {Deposit}";

    private const string StrategySuffix = "DecisionStrategy";
    private const string NoDeposit = "không thu cọc online";

    // Tên class strategy bỏ hậu tố chung cho gọn (RiskAdjustedDecisionStrategy ⇒ RiskAdjusted); không có quyết định ⇒ nói rõ vì sao
    public static string Strategy(string? strategyName)
    {
        if (string.IsNullOrWhiteSpace(strategyName))
            return "không có (cờ TADSS tắt hoặc TADSS lỗi)";
        return strategyName.EndsWith(StrategySuffix, StringComparison.Ordinal) && strategyName.Length > StrategySuffix.Length
            ? strategyName[..^StrategySuffix.Length]
            : strategyName;
    }

    public static string Outcome(DepositBranch branch) => branch switch
    {
        DepositBranch.TadssDeposit => "cọc theo TADSS",
        DepositBranch.FullPaymentFallback => "dự phòng cọc 100 %",
        DepositBranch.ConfirmWithoutOnlinePayment => "xác nhận, thu tại quầy",
        DepositBranch.NeedApproval => "chờ Quản lý duyệt",
        DepositBranch.Rejected => "từ chối đơn",
        _ => throw new ArgumentOutOfRangeException(nameof(branch), branch, "Nhánh quyết định cọc không hợp lệ.")
    };

    // Chỉ hai nhánh thu cọc online mới có mức cọc; chờ duyệt, từ chối, thu tại quầy không có
    public static string Deposit(DepositDecision decision) =>
        decision.Branch is DepositBranch.TadssDeposit or DepositBranch.FullPaymentFallback
            ? Deposit(decision.DepositRate, decision.DepositAmount)
            : NoDeposit;

    public static string Deposit(decimal? rate, decimal? amount)
    {
        if (rate is not { } r || amount is not { } a)
            return NoDeposit;
        // Không dùng văn hóa vi-VN: image deploy không có đủ dữ liệu văn hóa nên rơi về kiểu Mỹ (79.53, 222,684); tự đổi dấu như câu giải thích cọc
        var percent = (r * 100m).ToString("0.##", CultureInfo.InvariantCulture).Replace('.', ',');
        var money = a.ToString("N0", CultureInfo.InvariantCulture).Replace(',', '.');
        return $"cọc {percent} % ({money} đ)";
    }

    public static string ApprovalAction(bool approved) => approved ? "duyệt" : "từ chối";

    // Người duyệt luôn là nhân viên đăng nhập; không đọc được tên thì ghi id để vẫn tra được
    public static string Approver(string? fullName, Guid actorId) =>
        string.IsNullOrWhiteSpace(fullName) ? $"người dùng {actorId}" : fullName.Trim();
}
