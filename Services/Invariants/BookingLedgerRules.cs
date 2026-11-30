using SmashCourt_BE.Helpers;
using SmashCourt_BE.Models.Enums;
using SmashCourt_BE.Models.Invariants;
using SmashCourt_BE.Models.ViewModels;

namespace SmashCourt_BE.Services.Invariants;

/// <summary>
/// Luật sổ cái của SC6 (SC6-8…SC6-15, P6-68): khớp khoản thu (Payment) và khoản hoàn (Refund) của một đơn. Hàm thuần trên dữ liệu đã đọc;
/// mọi điều đối chiếu theo từng Payment bằng <c>PaymentId</c> (một đơn có thể có nhiều Payment vì link cũ vẫn trả được). Ba đại lượng không
/// trộn nghĩa: <c>Payment.Amount</c> (đã thu), <c>Refund.Amount</c> (khoản hoàn đã tạo, chờ hoặc xong) và <c>Payment.RefundedAmount</c>
/// (chỉ cộng khi nhân viên xác nhận hoàn xong).
/// </summary>
public static class BookingLedgerRules
{
    /// <summary>
    /// Trước mốc này (28/11/2026, ngày P6-62 lên bản deploy; lấy cuối ngày cho chắc) tiền hoàn làm tròn bằng <c>Math.Round</c> mặc định
    /// (số chẵn: 16.666,5 ⇒ 16.666); từ mốc này dùng <see cref="MoneyHelper.RoundVnd"/> (nửa đồng làm tròn lên). Khoản hoàn tạo trước mốc
    /// được so thêm với cách cũ; không có dung sai chung nào khác.
    /// </summary>
    public static readonly DateTime RoundingFixDeployedUtc = new(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Lý do hủy do khách / nhân viên: đường hủy tính tiền hoàn theo chính sách, có ghi <c>cancel_refund_percent</c>.</summary>
    private static readonly BookingCancelReason[] PolicyCancelReasons = [BookingCancelReason.CUSTOMER_CANCELLED, BookingCancelReason.STAFF_CANCELLED];

    public static void Check(
        InvariantBookingRow booking,
        IReadOnlyList<InvariantPaymentRow> payments,
        IReadOnlyList<InvariantRefundRow> refunds,
        Action<string, string> report,
        Action<string, string> inconclusive)
    {
        var paymentById = payments.ToDictionary(p => p.PaymentId);
        var refundsOf = refunds.ToLookup(r => r.PaymentId);
        var cancelled = BookingStatusTransition.GetCancelledStatuses().Contains(booking.Status);

        if (cancelled)
            CheckEveryCollectedPaymentHasARefund(booking, payments, refundsOf, report, inconclusive);

        // SC6-9: đơn đã hoàn xong không còn khoản hoàn chờ
        if (booking.Status == BookingStatus.CANCELLED_REFUNDED)
            foreach (var r in refunds.Where(r => r.Status == RefundStatus.PENDING))
                report(InvariantRules.RefundedOrderHasNoPendingRefund,
                    $"CANCELLED_REFUNDED nhưng khoản hoàn {r.RefundId} (Payment {r.PaymentId}, {r.Amount:0} đ) vẫn PENDING");

        // SC6-10: đơn chưa xác nhận chưa có tiền về
        if (booking.Status is BookingStatus.PENDING or BookingStatus.PENDING_APPROVAL)
            foreach (var p in payments.Where(p => p.Status == PaymentTxStatus.SUCCESS))
                report(InvariantRules.UnconfirmedOrderHasNoPaidPayment,
                    $"{booking.Status} nhưng Payment {p.PaymentId} ({p.Amount:0} đ) đã SUCCESS");

        // SC6-11: khoản hoàn chỉ trỏ tới khoản thu thành công
        foreach (var r in refunds)
            if (!paymentById.TryGetValue(r.PaymentId, out var target) || target.Status != PaymentTxStatus.SUCCESS)
                report(InvariantRules.RefundPointsToPaidPayment,
                    $"khoản hoàn {r.RefundId} ({r.Status}, {r.Amount:0} đ) trỏ tới Payment {r.PaymentId} " +
                    $"{(paymentById.TryGetValue(r.PaymentId, out var t) ? $"đang {t.Status}" : "không có trong hóa đơn của đơn")}");

        foreach (var p in payments)
        {
            var ofPayment = refundsOf[p.PaymentId].ToList();

            // SC6-12: số đã hoàn của khoản thu = tổng khoản hoàn đã xong của chính nó
            var completed = ofPayment.Where(r => r.Status == RefundStatus.COMPLETED).Sum(r => r.Amount);
            if (p.RefundedAmount != completed)
                report(InvariantRules.RefundedAmountMatchesCompletedRefunds,
                    $"Payment {p.PaymentId}: refunded_amount {p.RefundedAmount:0} đ nhưng tổng khoản hoàn COMPLETED {completed:0} đ");

            // SC6-13: không hoàn vượt số đã thu (tính cả khoản đang chờ: nghĩa vụ hoàn đã ghi nhận)
            var owed = ofPayment.Where(r => r.Status is RefundStatus.PENDING or RefundStatus.COMPLETED).Sum(r => r.Amount);
            if (p.RefundedAmount > p.Amount || owed > p.Amount)
                report(InvariantRules.RefundNotAbovePaid,
                    $"Payment {p.PaymentId}: đã thu {p.Amount:0} đ, refunded_amount {p.RefundedAmount:0} đ, tổng khoản hoàn (chờ + xong) {owed:0} đ");
        }

        // SC6-14: đơn chờ hoàn phải còn khoản hoàn đang chờ
        if (booking.Status == BookingStatus.CANCELLED_PENDING_REFUND && refunds.All(r => r.Status != RefundStatus.PENDING))
            report(InvariantRules.PendingRefundOrderHasPendingRefund,
                $"CANCELLED_PENDING_REFUND nhưng không còn khoản hoàn PENDING nào ({refunds.Count} khoản hoàn, mọi khoản đã xong)");

        CheckRefundAmounts(booking, paymentById, refunds, report);
    }

    // SC6-8: với từng Payment SUCCESS của đơn hủy mà không có khoản hoàn nào
    private static void CheckEveryCollectedPaymentHasARefund(
        InvariantBookingRow booking, IReadOnlyList<InvariantPaymentRow> payments, ILookup<Guid, InvariantRefundRow> refundsOf,
        Action<string, string> report, Action<string, string> inconclusive)
    {
        foreach (var p in payments.Where(p => p.Status == PaymentTxStatus.SUCCESS && !refundsOf[p.PaymentId].Any()))
        {
            var what = $"{booking.Status}, Payment {p.PaymentId} ({p.Amount:0} đ) đã thu nhưng không có khoản hoàn nào";

            if (booking.Status != BookingStatus.CANCELLED)
            {
                // CANCELLED_PENDING_REFUND / CANCELLED_REFUNDED chỉ có khi đã tạo khoản hoàn
                report(InvariantRules.CancelledPaymentHasRefund, what);
                continue;
            }
            if (booking.CancelReason == null)
                continue; // đơn hủy trước Phase 6: SC6-6 đã báo riêng

            if (!PolicyCancelReasons.Contains(booking.CancelReason.Value))
            {
                // Hủy do hệ thống / Manager / TADSS không tính hoàn theo chính sách; tiền về sau luôn có khoản hoàn 100 %
                report(InvariantRules.CancelledPaymentHasRefund, $"{what} (lý do hủy {booking.CancelReason})");
            }
            else if (booking.CancelRefundPercent == null)
            {
                // Hủy trước khi có cột cancel_refund_percent: không chứng minh được 0 % là đúng; không bao giờ tính là đạt
                inconclusive(InvariantRules.CancelledPaymentHasRefund,
                    $"{what}; đơn hủy trước khi ghi tỷ lệ hoàn (cancel_refund_percent trống) nên không kết luận được hoàn 0 % có đúng không");
            }
            else if (booking.CancelRefundPercent > 0)
            {
                report(InvariantRules.CancelledPaymentHasRefund, $"{what}; lúc hủy tỷ lệ hoàn là {booking.CancelRefundPercent:0.##} %");
            }
            // Tỷ lệ hoàn lúc hủy là 0 %: không khoản hoàn là đúng
        }
    }

    // SC6-15: số tiền khoản hoàn đúng công thức BE dùng lúc tạo; khoản tạo lúc hủy dùng đúng tỷ lệ đã ghi vào đơn
    private static void CheckRefundAmounts(
        InvariantBookingRow booking, IReadOnlyDictionary<Guid, InvariantPaymentRow> paymentById,
        IReadOnlyList<InvariantRefundRow> refunds, Action<string, string> report)
    {
        foreach (var r in refunds)
        {
            if (paymentById.TryGetValue(r.PaymentId, out var p))
            {
                var exact = p.Amount * r.RefundPercent / 100;
                var expected = MoneyHelper.RoundVnd(exact);
                var legacy = r.CreatedAt < RoundingFixDeployedUtc && r.Amount == Math.Round(exact);
                if (r.Amount != expected && !legacy)
                    report(InvariantRules.RefundAmountMatchesPercent,
                        $"khoản hoàn {r.RefundId} (Payment {p.PaymentId} đã thu {p.Amount:0} đ): {r.RefundPercent:0.##} % phải là {expected:0} đ nhưng ghi {r.Amount:0} đ");
            }

            // Khoản tạo trong chính lệnh hủy (cùng mốc thời gian với cancelled_at) mang đúng tỷ lệ lệnh hủy đã ghi vào đơn
            if (booking.CancelledAt != null && r.CreatedAt == booking.CancelledAt && booking.CancelRefundPercent is { } recorded
                && r.RefundPercent != recorded)
                report(InvariantRules.RefundAmountMatchesPercent,
                    $"khoản hoàn {r.RefundId} tạo lúc hủy có tỷ lệ {r.RefundPercent:0.##} % nhưng đơn ghi tỷ lệ hoàn lúc hủy {recorded:0.##} %");
        }
    }
}
