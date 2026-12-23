using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using SmashCourt_BE.Common;
using SmashCourt_BE.Models.Entities;
using SmashCourt_BE.Models.Enums;

namespace SmashCourt_BE.Tests.Integration.Http;

/// <summary>
/// Thanh toán thất bại và tiền về sau khi hủy, chạy đúng Program.cs trên schema thật: thẻ lỗi không hủy đơn mà giữ thêm tối đa 5 phút,
/// thanh toán lại dừng ở hạn giữ chỗ tuyệt đối, kết quả của link cũ không đổi đơn, tiền về đơn đã hủy được hoàn 100 % tại chi nhánh.
/// </summary>
[Trait("Category", "Integration")]
[Trait("Category", "Http")]
[Trait("Category", "Payment")]
public sealed class PaymentFailureFlowTests(PostgreSqlIntegrationFixture database, HttpTestHostFixture host)
    : PaymentCancellationTestBase(database, host)
{
    // ───────────────────────── BE-IT-21 ─────────────────────────

    [Fact]
    [Trait("Catalog", "BE-IT-21")]
    public async Task CardDeclined_KeepsTheOrderAndShortensTheHoldToFiveMinutes()
    {
        var order = await BookPendingAsync();
        var before = DateTime.UtcNow;

        Assert.Equal(HttpStatusCode.OK, await IpnAsync(order.TransactionRef, order.Amount, success: false));

        var after = DateTime.UtcNow;
        var booking = await ReadApprovalBookingAsync(order.BookingId);
        Assert.Equal(BookingStatus.PENDING, booking.Status);
        Assert.Null(booking.CancelledAt);
        Assert.Equal(PaymentTxStatus.FAILED, Assert.Single(booking.Invoice!.Payments).Status);
        Assert.InRange(booking.Invoice.ExpiresAt!.Value, before.AddMinutes(5).AddSeconds(-1), after.AddMinutes(5).AddSeconds(1));
        Assert.All(booking.SlotLocks, l => Assert.Equal(booking.Invoice.ExpiresAt, l.ExpiresAt));
        Assert.All(booking.BookingCourts, bc => Assert.True(bc.IsActive));
    }

    [Fact]
    [Trait("Catalog", "BE-IT-21")]
    public async Task AfterADecline_RetryWithinGrace_ThenPaysSuccessfully()
    {
        var order = await BookPendingAsync();
        await IpnAsync(order.TransactionRef, order.Amount, success: false);

        var retry = await RetryAsync(order.Customer, order.BookingId);
        await AssertApiStatusAsync(HttpStatusCode.OK, retry);
        var newPayment = (await RequireBookingAsync(order.BookingId)).Invoice!.Payments.Single(p => p.Status == PaymentTxStatus.PENDING);

        Assert.Equal(HttpStatusCode.OK, await IpnAsync(newPayment.TransactionRef!, order.Amount));

        var booking = await RequireBookingAsync(order.BookingId);
        Assert.Equal(BookingStatus.PAID_ONLINE, booking.Status);
        Assert.Equal(PaymentTxStatus.SUCCESS, booking.Invoice!.Payments.Single(p => p.Id == newPayment.Id).Status);
    }

    [Fact]
    [Trait("Catalog", "BE-IT-21")]
    public async Task ApprovedDepositDeclined_HoldShrinksToGrace_ThenPaysTheApprovedDepositNotTheTotal()
    {
        // Đơn vừa được duyệt không mất vì một lần thẻ lỗi; lần trả lại vẫn là tiền cọc đã duyệt (60.000 đ), không phải 200.000 đ
        var pending = await ApproveDepositAsync();
        var first = await StartPaymentAsync(pending.Customer, pending.BookingId);
        Assert.Equal(60_000m, first.Amount);
        var approvedDeadline = (await RequireBookingAsync(pending.BookingId)).Invoice!.ExpiresAt!.Value;
        var before = DateTime.UtcNow;

        Assert.Equal(HttpStatusCode.OK, await IpnAsync(first.TransactionRef!, first.Amount, success: false));

        var after = DateTime.UtcNow;
        var declined = await ReadApprovalBookingAsync(pending.BookingId);
        Assert.Equal(BookingStatus.PENDING, declined.Status);
        var shrunk = declined.Invoice!.ExpiresAt!.Value;
        Assert.InRange(shrunk, before.AddMinutes(5).AddSeconds(-1), after.AddMinutes(5).AddSeconds(1));
        Assert.True(shrunk < approvedDeadline, $"Hạn sau thẻ lỗi {shrunk:O} phải ngắn hơn hạn trả cọc {approvedDeadline:O}");
        Assert.All(declined.SlotLocks, l => Assert.Equal(shrunk, l.ExpiresAt));

        var retry = await RetryAsync(pending.Customer, pending.BookingId);
        await AssertApiStatusAsync(HttpStatusCode.OK, retry);
        Assert.Equal(60_000m, VnPayAmount(retry.DataString("paymentUrl")!));
        var second = (await RequireBookingAsync(pending.BookingId)).Invoice!.Payments.Single(p => p.Status == PaymentTxStatus.PENDING);
        Assert.Equal(60_000m, second.Amount);
        Assert.Equal(HttpStatusCode.OK, await IpnAsync(second.TransactionRef!, second.Amount));

        var paid = await RequireBookingAsync(pending.BookingId);
        Assert.Equal(BookingStatus.PAID_ONLINE, paid.Status);
        Assert.Equal(60_000m, paid.Invoice!.Payments.Where(p => p.Status == PaymentTxStatus.SUCCESS).Sum(p => p.Amount));
        Assert.Equal(60_000m, paid.Invoice.DepositAmount);
    }

    [Fact]
    [Trait("Catalog", "BE-IT-21")]
    public async Task DeclineOfAnOldLink_DoesNotTouchTheOrderPayingWithTheNewLink()
    {
        var order = await BookPendingAsync();
        await StartPaymentAsync(order.Customer, order.BookingId);
        var expiresBefore = (await RequireBookingAsync(order.BookingId)).Invoice!.ExpiresAt;

        Assert.Equal(HttpStatusCode.OK, await IpnAsync(order.TransactionRef, order.Amount, success: false));

        var booking = await RequireBookingAsync(order.BookingId);
        Assert.Equal(BookingStatus.PENDING, booking.Status);
        Assert.Equal(expiresBefore, booking.Invoice!.ExpiresAt);
        Assert.Single(booking.Invoice.Payments, p => p.Status == PaymentTxStatus.PENDING);
    }

    [Fact]
    [Trait("Catalog", "BE-IT-21")]
    public async Task RetryAfterTheHoldDeadline_PaymentHoldExpired()
    {
        // Bấm thanh toán lại liên tục không kéo được quá hạn giữ chỗ tuyệt đối
        var order = await BookPendingAsync();
        await WithDbAsync(db => db.Invoices.Where(i => i.BookingId == order.BookingId)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.HoldDeadline, (DateTime?)DateTime.UtcNow.AddSeconds(-1))));

        var retry = await RetryAsync(order.Customer, order.BookingId);

        Assert.Equal(HttpStatusCode.BadRequest, retry.Status);
        Assert.Equal(ErrorCodes.PaymentHoldExpired, retry.Code);
    }

    [Fact]
    [Trait("Catalog", "BE-IT-21")]
    public async Task DeclinedThenAbandoned_PaymentExpiryJobFreesTheSlot()
    {
        var order = await BookPendingAsync();
        await IpnAsync(order.TransactionRef, order.Amount, success: false);
        // Hết ân hạn: hạn của hóa đơn và slot lock (luôn bằng nhau) đã qua
        var expired = DateTime.UtcNow.AddSeconds(-1);
        await WithDbAsync(async db =>
        {
            await db.SlotLocks.Where(l => l.BookingId == order.BookingId).ExecuteUpdateAsync(s => s.SetProperty(l => l.ExpiresAt, expired));
            return await db.Invoices.Where(i => i.BookingId == order.BookingId).ExecuteUpdateAsync(s => s
                .SetProperty(i => i.CreatedAt, DateTime.UtcNow.AddMinutes(-30))
                .SetProperty(i => i.ExpiresAt, (DateTime?)expired));
        });

        await RunPaymentExpiryJobAsync();

        var booking = await ReadApprovalBookingAsync(order.BookingId);
        Assert.Equal(BookingStatus.CANCELLED, booking.Status);
        Assert.All(booking.BookingCourts, c => Assert.False(c.IsActive));
        Assert.Empty(booking.SlotLocks);
        // 6A-5: đường hủy chung ghi lý do; thẻ lỗi rồi bỏ là PAYMENT_EXPIRED; hóa đơn EXPIRED; Payment không còn PENDING
        Assert.Equal(CancelSourceEnum.SYSTEM, booking.CancelSource);
        Assert.Equal(BookingCancelReason.PAYMENT_EXPIRED, booking.CancelReason);
        Assert.Equal(InvoicePaymentStatus.EXPIRED, booking.Invoice!.PaymentStatus);
        Assert.DoesNotContain(booking.Invoice.Payments, p => p.Status == PaymentTxStatus.PENDING);
    }

    // ───────────────────────── BE-IT-22 ─────────────────────────

    // Trình duyệt quay về từ VNPay: FE gửi nguyên tham số vnp_* lên confirm (chỉ đọc)
    private async Task<ApiCall> ConfirmReturnAsync(string transactionRef, decimal amount)
    {
        var queryParams = QueryHelpers.ParseQuery(SignedIpnQuery(transactionRef, amount)).ToDictionary(kv => kv.Key, kv => kv.Value.ToString());
        return await SendAsync((await CreateAnonymousClientAsync()).PostAsJsonAsync("/api/payments/vnpay/confirm", new { queryParams }));
    }

    [Fact]
    [Trait("Catalog", "BE-IT-22")]
    public async Task MoneyArrivesAfterTheOrderExpired_RefundsAllOfItAtTheBranch()
    {
        var order = await BookPendingAsync();
        await WithDbAsync(db => db.Invoices.Where(i => i.BookingId == order.BookingId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(i => i.CreatedAt, DateTime.UtcNow.AddMinutes(-30))
                .SetProperty(i => i.ExpiresAt, (DateTime?)DateTime.UtcNow.AddSeconds(-1))));
        await RunPaymentExpiryJobAsync();
        var cancelled = await RequireBookingAsync(order.BookingId);
        Assert.Equal(BookingStatus.CANCELLED, cancelled.Status);
        // C7 (6A-5): link chưa trả của đơn hết hạn thành FAILED; tiền về sau đó vẫn được nhận (FAILED ⇒ SUCCESS)
        Assert.Equal(PaymentTxStatus.FAILED, Assert.Single(cancelled.Invoice!.Payments).Status);

        // N-36: trình duyệt về trước IPN ⇒ cổng báo thành công nhưng đơn đã hủy và khoản này chưa ghi ⇒ câu trung tính, không hứa hoàn
        var beforeIpn = await ConfirmReturnAsync(order.TransactionRef, order.Amount);
        await AssertApiStatusAsync(HttpStatusCode.OK, beforeIpn);
        Assert.True(beforeIpn.Data.GetProperty("isSuccess").GetBoolean());
        Assert.Equal("CANCELLED", beforeIpn.DataString("bookingStatus"));
        Assert.DoesNotContain("thành công", beforeIpn.DataString("message"));
        Assert.DoesNotContain("hoàn", beforeIpn.DataString("message"));

        Assert.Equal(HttpStatusCode.OK, await IpnAsync(order.TransactionRef, order.Amount));

        // N-36: sau IPN ⇒ chờ hoàn tiền, câu hoàn tiền (không phải "thành công, đã xác nhận" như ca 4 ngày 28/10)
        var afterIpn = await ConfirmReturnAsync(order.TransactionRef, order.Amount);
        Assert.True(afterIpn.Data.GetProperty("isSuccess").GetBoolean());
        Assert.Equal("CANCELLED_PENDING_REFUND", afterIpn.DataString("bookingStatus"));
        Assert.Contains("hoàn đủ tại chi nhánh", afterIpn.DataString("message"));

        var booking = await RequireBookingAsync(order.BookingId);
        Assert.Equal(BookingStatus.CANCELLED_PENDING_REFUND, booking.Status);
        Assert.Equal(cancelled.CancelReason, booking.CancelReason);
        Assert.Equal(cancelled.CancelledAt, booking.CancelledAt);
        Assert.Equal(PaymentTxStatus.SUCCESS, Assert.Single(booking.Invoice!.Payments).Status);
        var refund = Assert.Single(await ReadRefundsAsync(order.BookingId));
        Assert.Equal(order.Amount, refund.Amount);
        Assert.Equal(100m, refund.RefundPercent);
        Assert.Equal(RefundStatus.PENDING, refund.Status);

        // IPN gửi lại: không thêm Refund
        await IpnAsync(order.TransactionRef, order.Amount);
        Assert.Single(await ReadRefundsAsync(order.BookingId));
    }

    [Fact]
    public async Task PaidNormally_ConfirmReportsTheConfirmedBooking()
    {
        // N-36, hồi quy: đơn trả bình thường ⇒ confirm trả PAID_ONLINE và câu "đã được xác nhận"
        var order = await BookPendingAsync();
        Assert.Equal(HttpStatusCode.OK, await IpnAsync(order.TransactionRef, order.Amount));

        var confirm = await ConfirmReturnAsync(order.TransactionRef, order.Amount);

        await AssertApiStatusAsync(HttpStatusCode.OK, confirm);
        Assert.True(confirm.Data.GetProperty("isSuccess").GetBoolean());
        Assert.Equal("PAID_ONLINE", confirm.DataString("bookingStatus"));
        Assert.Equal("Thanh toán thành công! Đặt sân của bạn đã được xác nhận.", confirm.DataString("message"));
        Assert.Equal(order.BookingId.ToString(), confirm.DataString("bookingId"));
    }

    [Fact]
    [Trait("Catalog", "BE-IT-22")]
    public async Task CustomerCancelledThenMoneyArrives_StaffConfirmsTheCashRefund()
    {
        var order = await BookPendingAsync();
        await AssertApiStatusAsync(HttpStatusCode.OK, await CustomerCancelAsync(order.Customer, order.BookingId));

        Assert.Equal(HttpStatusCode.OK, await IpnAsync(order.TransactionRef, order.Amount));
        Assert.Equal(BookingStatus.CANCELLED_PENDING_REFUND, (await RequireBookingAsync(order.BookingId)).Status);

        var staff = await SeedStaffAsync(order.Court.BranchId);
        await AssertApiStatusAsync(HttpStatusCode.OK, await ConfirmRefundAsync(staff, order.BookingId));

        var booking = await RequireBookingAsync(order.BookingId);
        Assert.Equal(BookingStatus.CANCELLED_REFUNDED, booking.Status);
        Assert.Equal(BookingCancelReason.CUSTOMER_CANCELLED, booking.CancelReason);
        Assert.Equal(InvoicePaymentStatus.REFUNDED, booking.Invoice!.PaymentStatus);
        Assert.Equal(order.Amount, Assert.Single(booking.Invoice.Payments).RefundedAmount);
        Assert.Equal(RefundStatus.COMPLETED, Assert.Single(await ReadRefundsAsync(order.BookingId)).Status);
    }

    [Fact]
    public async Task SecondLinkPaidAfterTheFirst_IsRecordedWithoutChangingTheBooking()
    {
        // Lưới an toàn: cổng đã báo link đầu hỏng (nên BE tạo link mới) mà vẫn nhận tiền của nó
        var order = await BookPendingAsync();
        var second = await StartPaymentAsync(order.Customer, order.BookingId);

        Assert.Equal(HttpStatusCode.OK, await IpnAsync(second.TransactionRef!, order.Amount));
        Assert.Equal(HttpStatusCode.OK, await IpnAsync(order.TransactionRef, order.Amount));

        var booking = await RequireBookingAsync(order.BookingId);
        Assert.Equal(BookingStatus.PAID_ONLINE, booking.Status);
        Assert.Equal(2, booking.Invoice!.Payments.Count(p => p.Status == PaymentTxStatus.SUCCESS));
        Assert.Empty(await ReadRefundsAsync(order.BookingId));
    }

    // ───────────────────────── Mỗi đơn chỉ có một link trả được ─────────────────────────

    private static string TxnRefOf(ApiCall call) => QueryHelpers.ParseQuery(new Uri(call.DataString("paymentUrl")!).Query)["vnp_TxnRef"].ToString();

    private async Task<Payment> OnlyPaymentAsync(Guid bookingId) => Assert.Single((await RequireBookingAsync(bookingId)).Invoice!.Payments);

    [Fact]
    [Trait("Catalog", "BE-IT-07")]
    public async Task RetryWhileTheTransactionIsOpen_ReturnsTheSameLinkAndChangesNothing()
    {
        var court = await SeedCourtAsync(200_000m);
        var (call, customer) = await BookAsync(court);
        await AssertStatusAsync(HttpStatusCode.Created, call);
        var before = await RequireBookingAsync(call.BookingId);

        var retry = await RetryAsync(customer, call.BookingId);

        await AssertApiStatusAsync(HttpStatusCode.OK, retry);
        // Trùng từng ký tự, kể cả chữ ký: cùng mã giao dịch, số tiền, nội dung, lúc tạo, hạn
        Assert.Equal(call.DataString("paymentUrl"), retry.DataString("paymentUrl"));
        Assert.Equal(call.DataString("expiresAt"), retry.DataString("expiresAt"));
        Assert.Equal(call.DataString("paymentLinkExpiresAt"), retry.DataString("paymentLinkExpiresAt"));
        var payment = await OnlyPaymentAsync(call.BookingId);
        Assert.Equal(PaymentTxStatus.PENDING, payment.Status);
        Assert.Equal(before.Invoice!.ExpiresAt, (await RequireBookingAsync(call.BookingId)).Invoice!.ExpiresAt);
    }

    [Fact]
    [Trait("Catalog", "BE-IT-07")]
    public async Task PaidButIpnNotArrived_RetryGivesTheSameTransaction_AndTheOrderIsPaidOnce()
    {
        // Ca dễ gặp nhất: khách đã trả, đơn chưa kịp cập nhật nên bấm "Thanh toán lại"; cổng sẽ chặn vì đúng giao dịch đã trả
        var order = await BookPendingAsync();

        var retry = await RetryAsync(order.Customer, order.BookingId);
        await AssertApiStatusAsync(HttpStatusCode.OK, retry);
        Assert.Equal(order.TransactionRef, TxnRefOf(retry));

        Assert.Equal(HttpStatusCode.OK, await IpnAsync(order.TransactionRef, order.Amount));

        var booking = await RequireBookingAsync(order.BookingId);
        Assert.Equal(BookingStatus.PAID_ONLINE, booking.Status);
        Assert.Equal(PaymentTxStatus.SUCCESS, Assert.Single(booking.Invoice!.Payments).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await RetryAsync(order.Customer, order.BookingId)).Status);
        Assert.Single((await RequireBookingAsync(order.BookingId)).Invoice!.Payments);
    }

    [Fact]
    [Trait("Catalog", "BE-IT-21")]
    public async Task CancelledAtTheGateway_KeepsTheTransactionAndDeadline_ThenTheSameLinkIsPaid()
    {
        // VNPay vẫn cho trả link đã bấm hủy (thử sandbox 23/12): coi là giao dịch hỏng rồi tạo link mới thì khách có hai link trả được
        var order = await BookPendingAsync();
        var before = await ReadApprovalBookingAsync(order.BookingId);

        Assert.Equal(HttpStatusCode.OK, await IpnAsync(order.TransactionRef, order.Amount, success: false, failureCode: "24"));

        var after = await ReadApprovalBookingAsync(order.BookingId);
        Assert.Equal(BookingStatus.PENDING, after.Status);
        Assert.Equal(PaymentTxStatus.PENDING, Assert.Single(after.Invoice!.Payments).Status);
        Assert.Equal(before.Invoice!.ExpiresAt, after.Invoice.ExpiresAt);
        Assert.Equal(before.SlotLocks.Select(l => l.ExpiresAt), after.SlotLocks.Select(l => l.ExpiresAt));

        var retry = await RetryAsync(order.Customer, order.BookingId);
        await AssertApiStatusAsync(HttpStatusCode.OK, retry);
        Assert.Equal(order.TransactionRef, TxnRefOf(retry));
        Assert.Equal(HttpStatusCode.OK, await IpnAsync(order.TransactionRef, order.Amount));
        Assert.Equal(BookingStatus.PAID_ONLINE, (await RequireBookingAsync(order.BookingId)).Status);
        Assert.Equal(PaymentTxStatus.SUCCESS, (await OnlyPaymentAsync(order.BookingId)).Status);

        // Kết quả hủy tới trễ, sau khi đã trả: không đổi gì
        Assert.Equal(HttpStatusCode.OK, await IpnAsync(order.TransactionRef, order.Amount, success: false, failureCode: "24"));
        Assert.Equal(BookingStatus.PAID_ONLINE, (await RequireBookingAsync(order.BookingId)).Status);
        Assert.Equal(PaymentTxStatus.SUCCESS, (await OnlyPaymentAsync(order.BookingId)).Status);
    }

    [Fact]
    [Trait("Catalog", "BE-IT-21")]
    public async Task CancelledAtTheGatewayThenAbandoned_PaymentExpiryJobStillFreesTheSlot()
    {
        var order = await BookPendingAsync();
        await IpnAsync(order.TransactionRef, order.Amount, success: false, failureCode: "24");
        await WithDbAsync(db => db.Invoices.Where(i => i.BookingId == order.BookingId).ExecuteUpdateAsync(s => s
            .SetProperty(i => i.CreatedAt, DateTime.UtcNow.AddMinutes(-30))
            .SetProperty(i => i.ExpiresAt, (DateTime?)DateTime.UtcNow.AddSeconds(-1))));

        await RunPaymentExpiryJobAsync();

        var booking = await ReadApprovalBookingAsync(order.BookingId);
        Assert.Equal((BookingStatus.CANCELLED, BookingCancelReason.PAYMENT_EXPIRED), (booking.Status, booking.CancelReason));
        Assert.Empty(booking.SlotLocks);
        Assert.Equal(PaymentTxStatus.FAILED, Assert.Single(booking.Invoice!.Payments).Status);
    }

    [Fact]
    [Trait("Catalog", "BE-IT-07")]
    public async Task LinkExpiredWithoutAResult_RetryIsRefused_AndTheLateIpnStillConfirmsTheOrder()
    {
        // Còn 90 giây tới hạn thanh toán: link (hết hạn sớm hơn 2 phút) đã chết, hạn giữ chỗ còn nhiều. Khách có thể đã trả sát giờ
        var order = await BookPendingAsync();
        await WithDbAsync(db => db.Invoices.Where(i => i.BookingId == order.BookingId)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.ExpiresAt, (DateTime?)DateTime.UtcNow.AddSeconds(90))));

        var retry = await RetryAsync(order.Customer, order.BookingId);

        Assert.Equal((HttpStatusCode.BadRequest, ErrorCodes.PaymentHoldExpired), (retry.Status, retry.Code));
        Assert.Equal(PaymentTxStatus.PENDING, (await OnlyPaymentAsync(order.BookingId)).Status);
        Assert.Equal(HttpStatusCode.OK, await IpnAsync(order.TransactionRef, order.Amount));
        Assert.Equal(BookingStatus.PAID_ONLINE, (await RequireBookingAsync(order.BookingId)).Status);
        Assert.Equal(PaymentTxStatus.SUCCESS, (await OnlyPaymentAsync(order.BookingId)).Status);
    }

    [Fact]
    [Trait("Catalog", "BE-IT-07")]
    public async Task TwoRetriesAtOnceAfterACardFailure_ShareOneNewTransaction()
    {
        var order = await BookPendingAsync();
        await IpnAsync(order.TransactionRef, order.Amount, success: false);
        var factory = await GetFactoryAsync();
        Task<ApiCall> first, second;
        await using (var gate = await BookingRowLockGate.HoldAsync(factory.Services, order.BookingId))
        {
            first = RetryAsync(order.Customer, order.BookingId);
            await gate.WaitForBlockedAsync(1, first);
            second = RetryAsync(order.Customer, order.BookingId);
            await gate.WaitForBlockedAsync(2, first, second);
            await gate.ReleaseAsync();
            await Task.WhenAll(first, second);
        }

        await AssertApiStatusAsync(HttpStatusCode.OK, await first);
        await AssertApiStatusAsync(HttpStatusCode.OK, await second);
        Assert.Equal((await first).DataString("paymentUrl"), (await second).DataString("paymentUrl"));
        Assert.NotEqual(order.TransactionRef, TxnRefOf(await first));
        Assert.Equal((await first).DataString("expiresAt"), (await second).DataString("expiresAt"));
        var payments = (await RequireBookingAsync(order.BookingId)).Invoice!.Payments;
        Assert.Equal(2, payments.Count);
        Assert.Equal(TxnRefOf(await first), Assert.Single(payments, p => p.Status == PaymentTxStatus.PENDING).TransactionRef);
    }

    [Fact]
    [Trait("Catalog", "BE-IT-07")]
    public async Task IpnArrivesJustBeforeTheRetry_RetryCreatesNoLink()
    {
        // Lệnh thanh toán lại đã đọc đơn còn chờ rồi mới đợi khóa sau IPN
        var order = await BookPendingAsync();
        var factory = await GetFactoryAsync();
        Task<HttpStatusCode> ipn;
        Task<ApiCall> retry;
        await using (var gate = await BookingRowLockGate.HoldAsync(factory.Services, order.BookingId))
        {
            ipn = IpnAsync(order.TransactionRef, order.Amount);
            await gate.WaitForBlockedAsync(1, ipn);
            retry = RetryAsync(order.Customer, order.BookingId);
            await gate.WaitForBlockedAsync(2, ipn, retry);
            await gate.ReleaseAsync();
            await Task.WhenAll(ipn, retry);
        }

        Assert.Equal((HttpStatusCode.Conflict, ErrorCodes.Conflict), ((await retry).Status, (await retry).Code));
        Assert.Equal(BookingStatus.PAID_ONLINE, (await RequireBookingAsync(order.BookingId)).Status);
        Assert.Equal(PaymentTxStatus.SUCCESS, (await OnlyPaymentAsync(order.BookingId)).Status);
    }

    [Fact]
    [Trait("Catalog", "BE-IT-07")]
    public async Task ApprovedDeposit_PressingPayTwice_GivesOneTransaction()
    {
        var pending = await ApproveDepositAsync();

        var first = await RetryAsync(pending.Customer, pending.BookingId);
        var second = await RetryAsync(pending.Customer, pending.BookingId);

        await AssertApiStatusAsync(HttpStatusCode.OK, first);
        await AssertApiStatusAsync(HttpStatusCode.OK, second);
        Assert.Equal(first.DataString("paymentUrl"), second.DataString("paymentUrl"));
        var payment = await OnlyPaymentAsync(pending.BookingId);
        Assert.Equal((PaymentTxStatus.PENDING, 60_000m), (payment.Status, payment.Amount));
    }
}
