using System.Net;
using SmashCourt_BE.Models.Entities;
using SmashCourt_BE.Models.Enums;

namespace SmashCourt_BE.Tests.Integration.Http;

/// <summary>
/// L2: khách hủy đúng lúc IPN của link cũ về. Đơn đã trả bằng link mới (P2 <c>SUCCESS</c>), link cũ P1 đã <c>FAILED</c> trong DB nhưng khách
/// vẫn trả được ở VNPay. IPN của P1 chạy trước (khóa booking), ghi "trả thêm" mà không đổi trạng thái đơn; lệnh hủy đã tính tiền hoàn
/// trên danh sách Payment nạp trước khóa (chỉ P2) nên bỏ sót P1: thu 400.000, hoàn 200.000. Sau khi sửa: hủy khóa trước rồi mới đọc lại
/// Payment và tính hoàn, mỗi Payment <c>SUCCESS</c> có một khoản hoàn. Thứ tự đua dựng tất định bằng <see cref="BookingRowLockGate"/>.
/// </summary>
[Trait("Category", "Integration")]
[Trait("Category", "Http")]
[Trait("Category", "Booking")]
public sealed class CancelDuringLateIpnTests(PostgreSqlIntegrationFixture database, HttpTestHostFixture host)
    : PaymentCancellationTestBase(database, host)
{
    private sealed record Race(Order Order, string OldRef, string NewRef, ApiCall Cancel, HttpStatusCode Ipn);

    /// <summary>
    /// Đơn đã trả 200.000 đ bằng link mới (link cũ FAILED). Giữ khóa đơn; IPN của link cũ vào hàng chờ trước, lệnh hủy của khách vào sau;
    /// nhả khóa nên IPN chạy trước rồi hủy.
    /// </summary>
    private async Task<Race> CancelWhileTheOldLinkIsPaidAsync(int? hoursAhead = null)
    {
        await EnsureCancelPoliciesAsync();
        var order = await BookPendingAsync();
        var newLink = await StartPaymentAsync(order.Customer, order.BookingId);
        Assert.Equal(HttpStatusCode.OK, await IpnAsync(newLink.TransactionRef!, newLink.Amount));
        Assert.Equal(BookingStatus.PAID_ONLINE, (await RequireBookingAsync(order.BookingId)).Status);
        if (hoursAhead is { } hours)
            await MovePlayToHoursAheadAsync(order.BookingId, hours);

        var factory = await GetFactoryAsync();
        await using var gate = await BookingRowLockGate.HoldAsync(factory.Services, order.BookingId);
        var ipn = IpnAsync(order.TransactionRef, order.Amount);
        await gate.WaitForBlockedAsync(1, ipn);
        var cancel = CustomerCancelAsync(order.Customer, order.BookingId);
        await gate.WaitForBlockedAsync(2, ipn, cancel);
        await gate.ReleaseAsync();
        return new Race(order, order.TransactionRef, newLink.TransactionRef!, await cancel, await ipn);
    }

    private static Payment PaymentOf(Booking booking, string transactionRef) =>
        Assert.Single(booking.Invoice!.Payments, p => p.TransactionRef == transactionRef);

    [Fact]
    [Trait("Catalog", "BE-IT-29")]
    public async Task CancelWhileTheOldLinkIsPaid_RefundsEachPaymentOnceInFull()
    {
        var race = await CancelWhileTheOldLinkIsPaidAsync();

        Assert.Equal(HttpStatusCode.OK, race.Ipn);
        await AssertApiStatusAsync(HttpStatusCode.OK, race.Cancel);
        var booking = await RequireBookingAsync(race.Order.BookingId);
        Assert.Equal(BookingStatus.CANCELLED_PENDING_REFUND, booking.Status);
        Assert.Equal(2, booking.Invoice!.Payments.Count(p => p.Status == PaymentTxStatus.SUCCESS));
        // Từng khoản hoàn đúng Payment và đúng số tiền, không chỉ tổng
        var refunds = await ReadRefundsAsync(race.Order.BookingId);
        Assert.Equal(2, refunds.Count);
        foreach (var transactionRef in new[] { race.OldRef, race.NewRef })
        {
            var payment = PaymentOf(booking, transactionRef);
            var refund = Assert.Single(refunds, r => r.PaymentId == payment.Id);
            Assert.Equal((RefundStatus.PENDING, 200_000m, 100m), (refund.Status, refund.Amount, refund.RefundPercent));
        }
        var email = Assert.Single((await GetFactoryAsync()).Emails.To(race.Order.Customer.Email), e => e.Subject.Contains("Xác nhận hủy đặt sân"));
        Assert.Contains(400_000m.ToString("N0") + " VNĐ", email.Body);
    }

    [Fact]
    [Trait("Catalog", "BE-IT-29")]
    public async Task CancelWhileTheOldLinkIsPaid_HalfRefundAppliesToEachPayment()
    {
        // Mốc hoàn 50 % (còn khoảng 13 giờ): mỗi khoản là 50 % của chính Payment đó, làm tròn theo MoneyHelper.RoundVnd
        var race = await CancelWhileTheOldLinkIsPaidAsync(hoursAhead: 13);

        await AssertApiStatusAsync(HttpStatusCode.OK, race.Cancel);
        var refunds = await ReadRefundsAsync(race.Order.BookingId);
        Assert.Equal(2, refunds.Count);
        Assert.Equal(2, refunds.Select(r => r.PaymentId).Distinct().Count());
        Assert.All(refunds, r => Assert.Equal((100_000m, 50m), (r.Amount, r.RefundPercent)));
    }

    [Fact]
    [Trait("Catalog", "BE-IT-29")]
    public async Task CancelWithoutAnyLateIpn_RefundsOnlyTheSuccessfulPayment()
    {
        // Đối chứng: không có IPN nào chen vào ⇒ một khoản hoàn cho Payment đã trả, link cũ FAILED không có khoản hoàn
        await EnsureCancelPoliciesAsync();
        var order = await BookPendingAsync();
        var newLink = await StartPaymentAsync(order.Customer, order.BookingId);
        Assert.Equal(HttpStatusCode.OK, await IpnAsync(newLink.TransactionRef!, newLink.Amount));

        await AssertApiStatusAsync(HttpStatusCode.OK, await CustomerCancelAsync(order.Customer, order.BookingId));

        var refund = Assert.Single(await ReadRefundsAsync(order.BookingId));
        Assert.Equal(newLink.Id, refund.PaymentId);
        Assert.Equal((RefundStatus.PENDING, 200_000m, 100m), (refund.Status, refund.Amount, refund.RefundPercent));
        Assert.Equal(BookingStatus.CANCELLED_PENDING_REFUND, (await RequireBookingAsync(order.BookingId)).Status);
    }
}
