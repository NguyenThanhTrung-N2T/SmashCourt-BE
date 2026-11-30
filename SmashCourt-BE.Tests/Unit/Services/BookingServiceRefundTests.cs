using Moq;
using SmashCourt_BE.Common;
using SmashCourt_BE.Models.Cancellation;
using SmashCourt_BE.Models.Entities;
using SmashCourt_BE.Models.Enums;
using SmashCourt_BE.Tests.TestData;

namespace SmashCourt_BE.Tests.Unit.Services;

/// <summary>
/// Nhân viên xác nhận đã hoàn tiền mặt tại chi nhánh: mọi khoản hoàn đang chờ của đơn (đọc sau khi khóa đơn) hoàn tất cùng lúc, số đã hoàn
/// cộng dồn vào từng Payment bằng câu đúng cột; hai người cùng xác nhận thì chỉ một người thắng. Không còn ghi nguyên đối tượng Payment / Refund.
/// </summary>
[Trait("Category", TestCategories.Booking)]
public class BookingServiceRefundTests
{
    private sealed record Scenario(BookingServiceTestBuilder Builder, Booking Booking, List<PendingRefund> Refunds);

    private static Scenario Arrange(params (decimal Paid, decimal Refund, decimal Percent)[] payments)
    {
        var builder = new BookingServiceTestBuilder();
        var branch = new Branch { Id = Guid.NewGuid(), Name = "Chi nhánh 1", Address = "1 Lê Lợi" };
        var booking = TestDataFactory.CreateBooking(branchId: branch.Id, status: BookingStatus.CANCELLED_PENDING_REFUND);
        booking.CustomerId = null;
        booking.GuestEmail = "khach@example.com";
        booking.GuestName = "Khách";
        booking.Branch = branch;
        booking.Invoice = TestDataFactory.CreateInvoice(booking.Id, 200_000m, InvoicePaymentStatus.PARTIALLY_PAID);
        var refunds = payments.Select(p =>
        {
            var payment = TestDataFactory.CreatePayment(booking.Invoice.Id, p.Paid, PaymentTxStatus.SUCCESS, PaymentTxMethod.VNPAY);
            return new PendingRefund(Guid.NewGuid(), payment.Id, p.Refund, p.Percent);
        }).ToList();
        builder.BookingRepository.Setup(x => x.GetByIdWithDetailsAsync(booking.Id)).ReturnsAsync(booking);
        builder.RefundRepository.Setup(x => x.GetPendingForBookingAsync(booking.Id)).ReturnsAsync(refunds);
        return new Scenario(builder, booking, refunds);
    }

    private static Task ConfirmAsync(Scenario r, Guid? staffId = null) =>
        r.Builder.Build().ConfirmRefundAsync(r.Booking.Id, staffId ?? Guid.NewGuid(), nameof(UserRole.OWNER));

    private static void VerifyNothingWritten(Scenario r)
    {
        r.Builder.RefundRepository.Verify(x => x.CompletePendingAsync(
            It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<Guid>(), It.IsAny<DateTime>()), Times.Never);
        r.Builder.PaymentRepository.Verify(x => x.AddRefundedAmountAsync(
            It.IsAny<Guid>(), It.IsAny<decimal>(), It.IsAny<DateTime>()), Times.Never);
        r.Builder.InvoiceRepository.Verify(x => x.SetPaymentStatusAsync(
            It.IsAny<Guid>(), It.IsAny<InvoicePaymentStatus>(), It.IsAny<DateTime>()), Times.Never);
    }

    [Fact]
    public async Task TwoPendingRefunds_AreCompletedTogether()
    {
        // Hủy đơn đã cọc (hoàn 50 %) rồi tiền của link cũ mới về (hoàn 100 %)
        var r = Arrange((60_000m, 30_000m, 50m), (60_000m, 60_000m, 100m));
        var staffId = Guid.NewGuid();

        await ConfirmAsync(r, staffId);

        r.Builder.RefundRepository.Verify(x => x.CompletePendingAsync(
            It.Is<IReadOnlyCollection<Guid>>(ids => ids.OrderBy(i => i).SequenceEqual(r.Refunds.Select(f => f.Id).OrderBy(i => i))),
            staffId, It.IsAny<DateTime>()), Times.Once);
        // Cộng từng khoản vào đúng Payment của nó
        r.Builder.PaymentRepository.Verify(x => x.AddRefundedAmountAsync(r.Refunds[0].PaymentId, 30_000m, It.IsAny<DateTime>()), Times.Once);
        r.Builder.PaymentRepository.Verify(x => x.AddRefundedAmountAsync(r.Refunds[1].PaymentId, 60_000m, It.IsAny<DateTime>()), Times.Once);
        r.Builder.BookingRepository.Verify(x => x.UpdateWithStatusCheckAsync(
            r.Booking.Id, BookingStatus.CANCELLED_REFUNDED, BookingStatus.CANCELLED_PENDING_REFUND), Times.Once);
        r.Builder.InvoiceRepository.Verify(x => x.SetPaymentStatusAsync(
            r.Booking.Invoice!.Id, InvoicePaymentStatus.REFUNDED, It.IsAny<DateTime>()), Times.Once);
        // Một email với tổng tiền mặt khách nhận tại chi nhánh
        var email = Assert.Single(r.Builder.Email.To("khach@example.com"));
        Assert.Contains(90_000m.ToString("N0"), email.Body);
    }

    [Fact]
    public async Task OnePaymentWithTwoRefunds_EachRefundIsAddedSeparately()
    {
        // Không dựa vào "mỗi Payment một khoản hoàn": hai khoản của cùng một Payment đều được cộng
        var r = Arrange((100_000m, 40_000m, 40m), (100_000m, 60_000m, 60m));
        var shared = r.Refunds[0].PaymentId;
        r.Refunds[1] = r.Refunds[1] with { PaymentId = shared };

        await ConfirmAsync(r);

        r.Builder.PaymentRepository.Verify(x => x.AddRefundedAmountAsync(shared, 40_000m, It.IsAny<DateTime>()), Times.Once);
        r.Builder.PaymentRepository.Verify(x => x.AddRefundedAmountAsync(shared, 60_000m, It.IsAny<DateTime>()), Times.Once);
    }

    [Fact]
    public async Task TwoStaffConfirmAtOnce_LoserGetsConflictAndReadsAndWritesNothing()
    {
        var r = Arrange((60_000m, 60_000m, 100m));
        r.Builder.BookingRepository.Setup(x => x.UpdateWithStatusCheckAsync(
                r.Booking.Id, BookingStatus.CANCELLED_REFUNDED, BookingStatus.CANCELLED_PENDING_REFUND))
            .ReturnsAsync(0);

        var error = await Assert.ThrowsAsync<AppException>(() => ConfirmAsync(r));

        error.ShouldBeAppException(409, ErrorCodes.Conflict);
        r.Builder.RefundRepository.Verify(x => x.GetPendingForBookingAsync(It.IsAny<Guid>()), Times.Never);
        VerifyNothingWritten(r);
        Assert.Empty(r.Builder.Email.Sent);
    }

    [Fact]
    public async Task NoPendingRefund_NotFoundAfterTheLock_NothingIsWritten()
    {
        var r = Arrange();

        var error = await Assert.ThrowsAsync<AppException>(() => ConfirmAsync(r));

        // Ném sau câu cập nhật trạng thái (trong transaction) ⇒ rollback cả việc đổi trạng thái đơn
        error.ShouldBeAppException(404, ErrorCodes.NotFound);
        VerifyNothingWritten(r);
        Assert.Empty(r.Builder.Email.Sent);
    }

    [Fact]
    public async Task RefundAlreadyCompletedUnderTheLock_ThrowsAndSendsNoEmail()
    {
        // Hàm ghi báo lệch số dòng (khoản hoàn đã được xử lý) ⇒ lỗi lập trình, rollback, không email
        var r = Arrange((60_000m, 60_000m, 100m));
        r.Builder.RefundRepository.Setup(x => x.CompletePendingAsync(
                It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<Guid>(), It.IsAny<DateTime>()))
            .ThrowsAsync(new InvalidOperationException("lệch"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => ConfirmAsync(r));

        r.Builder.PaymentRepository.Verify(x => x.AddRefundedAmountAsync(
            It.IsAny<Guid>(), It.IsAny<decimal>(), It.IsAny<DateTime>()), Times.Never);
        Assert.Empty(r.Builder.Email.Sent);
    }
}
