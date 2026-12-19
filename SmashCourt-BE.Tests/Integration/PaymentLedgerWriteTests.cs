using Microsoft.EntityFrameworkCore;
using SmashCourt_BE.Models.Entities;
using SmashCourt_BE.Models.Enums;
using SmashCourt_BE.Models.Invariants;
using SmashCourt_BE.Repositories;
using SmashCourt_BE.Tests.Integration.Invariants;

namespace SmashCourt_BE.Tests.Integration;

/// <summary>
/// BE-IT-31 (L3b, P6-68): ghi tiền hoàn bằng câu đúng cột, không ghi nguyên đối tượng. Cơ chế lỗi cũ (<c>Update(entity)</c> đánh dấu mọi cột
/// của Payment đã sửa nên ghi đè giá trị mà EF đã nạp trước đó, VD <c>status = FAILED</c> đè lên <c>SUCCESS</c> của IPN về sau) được dựng lại ở
/// ca đầu; các ca sau kiểm hai hàm ghi mới trên PostgreSQL thật: cộng dồn, điều kiện bảo vệ, không đụng cột khác.
/// </summary>
[Trait("Category", "Integration")]
[Trait("Catalog", "BE-IT-31")]
public sealed class PaymentLedgerWriteTests(PostgreSqlIntegrationFixture fixture) : BookingDepositTestBase(fixture)
{
    private PaymentRepository Payments => new(DbContext);
    private RefundRepository Refunds => new(DbContext);

    private sealed record PaymentRow(
        Guid Id, Guid InvoiceId, PaymentTxMethod Method, decimal Amount, PaymentTxStatus Status, string? TransactionRef, DateTime? PaidAt,
        DateTime CreatedAt);

    private async Task<Payment> AddPaymentAsync(Guid invoiceId, PaymentTxStatus status, decimal amount = 200_000m)
    {
        var payment = TestDataSeeder.NewPayment(invoiceId, status, amount);
        payment.TransactionRef = $"REF-{Guid.NewGuid():N}";
        DbContext.Payments.Add(payment);
        await DbContext.SaveChangesAsync();
        return payment;
    }

    private async Task<Refund> AddPendingRefundAsync(Guid paymentId, decimal amount, decimal percent = 100m)
    {
        var refund = TestDataSeeder.NewRefund(paymentId, percent, amount);
        refund.Status = RefundStatus.PENDING;
        DbContext.Refunds.Add(refund);
        await DbContext.SaveChangesAsync();
        return refund;
    }

    // processed_by có khóa ngoại tới users
    private async Task<Guid> StaffIdAsync() => (await Seeder.SeedCustomerAsync()).Id;

    private async Task<Payment> ReloadPaymentAsync(Guid id) => await DbContext.Payments.AsNoTracking().SingleAsync(p => p.Id == id);

    private static PaymentRow RowOf(Payment p) =>
        new(p.Id, p.InvoiceId, p.Method, p.Amount, p.Status, p.TransactionRef, p.PaidAt, p.CreatedAt);

    // ───────────────────────── L3b: cơ chế lỗi cũ, ghi mới không bị ảnh hưởng ─────────────────────────

    [Fact]
    public async Task RefundWriteAfterALateIpn_KeepsThePaymentSuccessAndEveryOtherColumn()
    {
        // Payment cũ nạp lúc FAILED (đang track); IPN của nó về và commit (SUCCESS + khoản hoàn PENDING) sau lần nạp đó; ExecuteUpdate không
        // cập nhật đối tượng đang track nên bản trong EF vẫn FAILED
        var order = await SeedOrderAsync();
        var payment = await AddPaymentAsync(order.Invoice.Id, PaymentTxStatus.FAILED);
        Assert.True(await Payments.TryMarkSuccessAsync(payment.Id, Now));
        var late = await AddPendingRefundAsync(payment.Id, 200_000m);
        Assert.Equal(PaymentTxStatus.FAILED, payment.Status);
        var before = RowOf(await ReloadPaymentAsync(payment.Id));
        Assert.Equal(PaymentTxStatus.SUCCESS, before.Status);

        var pending = Assert.Single(await Refunds.GetPendingForBookingAsync(order.Booking.Id));
        await Refunds.CompletePendingAsync([pending.Id], await StaffIdAsync(), Now);
        await Payments.AddRefundedAmountAsync(pending.PaymentId, pending.Amount, Now);

        var after = await ReloadPaymentAsync(payment.Id);
        Assert.Equal(before, RowOf(after));
        Assert.Equal(PaymentTxStatus.SUCCESS, after.Status);
        Assert.Equal(200_000m, after.RefundedAmount);
        Assert.Equal(late.Id, pending.Id);
    }

    [Fact]
    public async Task OldWholeEntityWrite_IsCaughtBySc611()
    {
        // Task 10 (P6-68): ghi kiểu cũ (Update(entity) trên Payment đã nạp lúc FAILED, đúng điều UpdateAsync đã gỡ từng làm) để lại Payment
        // FAILED có khoản hoàn; bộ kiểm SC6 trên chính dữ liệu đó phải báo SC6-11. Ghi thẳng qua DbContext vì hàm cũ không còn trong mã
        var order = await SeedOrderAsync();
        var payment = await AddPaymentAsync(order.Invoice.Id, PaymentTxStatus.FAILED);
        Assert.True(await Payments.TryMarkSuccessAsync(payment.Id, Now));
        var refund = await AddPendingRefundAsync(payment.Id, 200_000m);
        refund.Status = RefundStatus.COMPLETED;
        refund.ProcessedAt = Now;
        payment.RefundedAmount += refund.Amount;
        DbContext.Payments.Update(payment);
        await DbContext.SaveChangesAsync();
        Assert.Equal(PaymentTxStatus.FAILED, (await ReloadPaymentAsync(payment.Id)).Status);

        var violations = await BookingInvariantChecker.CheckAsync(DbContext, BookingScope.Of(order.Booking.Id), Now);

        var violation = Assert.Single(violations);
        Assert.Equal(InvariantRules.RefundPointsToPaidPayment, violation.Rule);
        Assert.Contains(payment.Id.ToString(), violation.Detail);
    }

    // ───────────────────────── AddRefundedAmountAsync ─────────────────────────

    [Fact]
    public async Task AddRefundedAmount_OneRefund_AddsExactlyThatAmountAndTouchesNothingElse()
    {
        var order = await SeedOrderAsync();
        var payment = await AddPaymentAsync(order.Invoice.Id, PaymentTxStatus.SUCCESS);
        var before = RowOf(await ReloadPaymentAsync(payment.Id));

        await Payments.AddRefundedAmountAsync(payment.Id, 50_000m, Now);

        var after = await ReloadPaymentAsync(payment.Id);
        Assert.Equal(50_000m, after.RefundedAmount);
        Assert.Equal(Now, after.UpdatedAt);
        Assert.Equal(before, RowOf(after));
    }

    [Fact]
    public async Task AddRefundedAmount_TwoRefundsOfOnePayment_AddsBoth()
    {
        // Hai khoản của cùng một Payment: cộng từng khoản (không gom, không chọn một khoản)
        var order = await SeedOrderAsync();
        var payment = await AddPaymentAsync(order.Invoice.Id, PaymentTxStatus.SUCCESS, 100_000m);

        await Payments.AddRefundedAmountAsync(payment.Id, 50_000m, Now);
        await Payments.AddRefundedAmountAsync(payment.Id, 50_000m, Now.AddSeconds(1));

        Assert.Equal(100_000m, (await ReloadPaymentAsync(payment.Id)).RefundedAmount);
    }

    [Fact]
    public async Task AddRefundedAmount_UpToExactlyThePaidAmount_IsAllowed()
    {
        var order = await SeedOrderAsync();
        var payment = await AddPaymentAsync(order.Invoice.Id, PaymentTxStatus.SUCCESS);

        await Payments.AddRefundedAmountAsync(payment.Id, 200_000m, Now);

        Assert.Equal(200_000m, (await ReloadPaymentAsync(payment.Id)).RefundedAmount);
    }

    [Fact]
    public async Task AddRefundedAmount_OneDongOverThePaidAmount_ThrowsAndChangesNothing()
    {
        var order = await SeedOrderAsync();
        var payment = await AddPaymentAsync(order.Invoice.Id, PaymentTxStatus.SUCCESS);
        await Payments.AddRefundedAmountAsync(payment.Id, 150_000m, Now);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Payments.AddRefundedAmountAsync(payment.Id, 50_001m, Now));

        Assert.Equal(150_000m, (await ReloadPaymentAsync(payment.Id)).RefundedAmount);
    }

    [Theory]
    [InlineData(PaymentTxStatus.FAILED)]
    [InlineData(PaymentTxStatus.PENDING)]
    public async Task AddRefundedAmount_PaymentThatIsNotSuccess_ThrowsAndChangesNothing(PaymentTxStatus status)
    {
        var order = await SeedOrderAsync();
        var payment = await AddPaymentAsync(order.Invoice.Id, status);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Payments.AddRefundedAmountAsync(payment.Id, 10_000m, Now));

        var stored = await ReloadPaymentAsync(payment.Id);
        Assert.Equal((0m, status), (stored.RefundedAmount, stored.Status));
    }

    [Fact]
    public async Task AddRefundedAmount_UnknownPaymentOrNonPositiveAmount_Throws()
    {
        var order = await SeedOrderAsync();
        var payment = await AddPaymentAsync(order.Invoice.Id, PaymentTxStatus.SUCCESS);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Payments.AddRefundedAmountAsync(Guid.NewGuid(), 10_000m, Now));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Payments.AddRefundedAmountAsync(payment.Id, 0m, Now));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Payments.AddRefundedAmountAsync(payment.Id, -1m, Now));
        Assert.Equal(0m, (await ReloadPaymentAsync(payment.Id)).RefundedAmount);
    }

    // ───────────────────────── CompletePendingAsync ─────────────────────────

    [Fact]
    public async Task CompletePending_AllPending_BecomeCompletedWithWhoAndWhen_OtherBookingsUntouched()
    {
        var order = await SeedOrderAsync();
        var other = await SeedOrderAsync();
        var first = await AddPaymentAsync(order.Invoice.Id, PaymentTxStatus.SUCCESS);
        var second = await AddPaymentAsync(order.Invoice.Id, PaymentTxStatus.SUCCESS);
        var otherPayment = await AddPaymentAsync(other.Invoice.Id, PaymentTxStatus.SUCCESS);
        var a = await AddPendingRefundAsync(first.Id, 200_000m);
        var b = await AddPendingRefundAsync(second.Id, 100_000m, 50m);
        var untouched = await AddPendingRefundAsync(otherPayment.Id, 200_000m);
        var staff = await StaffIdAsync();

        await Refunds.CompletePendingAsync([a.Id, b.Id], staff, Now);

        var stored = await DbContext.Refunds.AsNoTracking().ToDictionaryAsync(r => r.Id);
        foreach (var id in new[] { a.Id, b.Id })
            Assert.Equal((RefundStatus.COMPLETED, (Guid?)staff, (DateTime?)Now), (stored[id].Status, stored[id].ProcessedBy, stored[id].ProcessedAt));
        Assert.Equal(RefundStatus.PENDING, stored[untouched.Id].Status);
        Assert.Null(stored[untouched.Id].ProcessedAt);
        // Số tiền và % không bị đụng
        Assert.Equal((100_000m, 50m), (stored[b.Id].Amount, stored[b.Id].RefundPercent));
    }

    [Fact]
    public async Task CompletePending_OneRefundAlreadyCompleted_Throws()
    {
        // Khoản đã hoàn tất không được hoàn tất lần hai: số dòng đổi khác số id ⇒ lỗi (trong transaction của caller là rollback cả lần xác nhận)
        var order = await SeedOrderAsync();
        var payment = await AddPaymentAsync(order.Invoice.Id, PaymentTxStatus.SUCCESS);
        var pending = await AddPendingRefundAsync(payment.Id, 100_000m);
        var done = TestDataSeeder.NewRefund(payment.Id, 50m, 50_000m);
        DbContext.Refunds.Add(done);
        await DbContext.SaveChangesAsync();

        var staff = await StaffIdAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Refunds.CompletePendingAsync([pending.Id, done.Id], staff, Now));
    }

    [Fact]
    public async Task CompletePending_EmptyListOrNonUtcTime_Throws()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Refunds.CompletePendingAsync([], Guid.NewGuid(), Now));
        await Assert.ThrowsAsync<ArgumentException>(() => Refunds.CompletePendingAsync([Guid.NewGuid()], Guid.NewGuid(), DateTime.SpecifyKind(Now, DateTimeKind.Unspecified)));
    }
}
