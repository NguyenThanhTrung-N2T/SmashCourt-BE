using Moq;
using SmashCourt_BE.Common;
using SmashCourt_BE.DTOs.Booking;
using SmashCourt_BE.Models.Entities;
using SmashCourt_BE.Models.Enums;
using SmashCourt_BE.Tests.TestData;

namespace SmashCourt_BE.Tests.Unit.Services;

/// <summary>
/// F1 (BE): <see cref="BookingDto.PendingRefundAmount"/> là tổng các khoản hoàn còn <c>PENDING</c> (số nhân viên cần đưa tiền mặt),
/// còn <see cref="BookingDto.RefundAmount"/> giữ nguyên là tổng mọi khoản hoàn. Kiểm cả hai hàm map (<c>MapToDto</c> qua
/// <c>GetByIdAsync</c>, <c>MapToDetailDto</c> qua <c>GetDetailsByIdAsync</c>) và đường khách xem đơn của mình.
/// </summary>
[TestCategory(TestCategories.Booking)]
public class BookingServicePendingRefundDtoTests
{
    private static Booking BookingWithRefunds(params (decimal Amount, RefundStatus Status)[] refunds)
    {
        var booking = TestDataFactory.CreateBooking(Guid.NewGuid(), status: BookingStatus.CANCELLED_PENDING_REFUND);
        booking.Invoice = TestDataFactory.CreateInvoice(booking.Id);
        var payment = TestDataFactory.CreatePayment(booking.Invoice.Id);
        payment.Refunds = [.. refunds.Select(r => new Refund
        {
            Id = Guid.NewGuid(),
            PaymentId = payment.Id,
            Amount = r.Amount,
            Status = r.Status,
            CreatedAt = DateTime.UtcNow,
        })];
        booking.Invoice.Payments = [payment];
        return booking;
    }

    private static BookingServiceTestBuilder BuilderFor(Booking booking)
    {
        var builder = new BookingServiceTestBuilder();
        builder.BookingRepository.Setup(x => x.GetByIdWithDetailsAsync(booking.Id)).ReturnsAsync(booking);
        return builder;
    }

    private static Task<BookingDto> ViaMapToDtoAsync(Booking booking) =>
        BuilderFor(booking).Build().GetByIdAsync(booking.Id, Guid.NewGuid(), UserRole.OWNER.ToString());

    private static Task<BookingDto> ViaMapToDetailDtoAsync(Booking booking) =>
        BuilderFor(booking).Build().GetDetailsByIdAsync(booking.Id, Guid.NewGuid(), UserRole.OWNER.ToString());

    private static Task<BookingDto> ViaCustomerAsync(Booking booking)
    {
        var customerId = Guid.NewGuid();
        booking.CustomerId = customerId;
        return BuilderFor(booking).Build().GetDetailsByIdAsync(booking.Id, customerId, UserRole.CUSTOMER.ToString());
    }

    public static IEnumerable<object[]> Paths() =>
    [
        [(Func<Booking, Task<BookingDto>>)ViaMapToDtoAsync],
        [(Func<Booking, Task<BookingDto>>)ViaMapToDetailDtoAsync],
        [(Func<Booking, Task<BookingDto>>)ViaCustomerAsync],
    ];

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task CompletedPlusPending_RefundAmountIsTheSum_PendingRefundAmountIsOnlyThePendingOne(Func<Booking, Task<BookingDto>> map)
    {
        var booking = BookingWithRefunds((200_000m, RefundStatus.COMPLETED), (60_000m, RefundStatus.PENDING));

        var dto = await map(booking);

        Assert.Equal(260_000m, dto.RefundAmount);
        Assert.Equal(60_000m, dto.PendingRefundAmount);
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task OnlyPending_BothNumbersAreEqual(Func<Booking, Task<BookingDto>> map)
    {
        var booking = BookingWithRefunds((60_000m, RefundStatus.PENDING), (40_000m, RefundStatus.PENDING));

        var dto = await map(booking);

        Assert.Equal(100_000m, dto.RefundAmount);
        Assert.Equal(100_000m, dto.PendingRefundAmount);
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task OnlyCompleted_PendingRefundAmountIsZero(Func<Booking, Task<BookingDto>> map)
    {
        var booking = BookingWithRefunds((200_000m, RefundStatus.COMPLETED));

        var dto = await map(booking);

        Assert.Equal(200_000m, dto.RefundAmount);
        Assert.Equal(0m, dto.PendingRefundAmount);
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task FailedRefund_IsNotCountedAsPending(Func<Booking, Task<BookingDto>> map)
    {
        var booking = BookingWithRefunds((50_000m, RefundStatus.FAILED), (60_000m, RefundStatus.PENDING));

        var dto = await map(booking);

        Assert.Equal(110_000m, dto.RefundAmount);
        Assert.Equal(60_000m, dto.PendingRefundAmount);
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task PaymentWithoutRefunds_BothNumbersAreZero(Func<Booking, Task<BookingDto>> map)
    {
        // Cùng kiểu với RefundAmount (Sum trên danh sách rỗng ra 0, chỉ null khi đơn không có hóa đơn / Payment)
        var booking = BookingWithRefunds();

        var dto = await map(booking);

        Assert.Equal(0m, dto.RefundAmount);
        Assert.Equal(0m, dto.PendingRefundAmount);
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task NoInvoice_BothNumbersAreNull(Func<Booking, Task<BookingDto>> map)
    {
        var booking = TestDataFactory.CreateBooking(Guid.NewGuid(), status: BookingStatus.PENDING);
        booking.Invoice = null;

        var dto = await map(booking);

        Assert.Null(dto.RefundAmount);
        Assert.Null(dto.PendingRefundAmount);
    }
}
