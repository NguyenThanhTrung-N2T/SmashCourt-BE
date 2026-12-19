using System.Net;
using System.Text.Json;
using SmashCourt_BE.Models.Entities;
using SmashCourt_BE.Models.Enums;

namespace SmashCourt_BE.Tests.Integration.Http;

/// <summary>
/// L1: khách bấm "Thanh toán lại" trong lúc BE đang chờ TADSS, tức giữa transaction 1 (đơn PENDING, hóa đơn chưa có mức cọc) và
/// transaction 2 (ghi mức cọc). Trước khi sửa, <c>retry-payment</c> qua mọi kiểm và thu toàn bộ tổng đơn; TADSS trả NEED_APPROVAL thì
/// tiền đó không có khoản hoàn khi Manager từ chối, hoặc đơn kẹt chờ duyệt. Sau khi sửa: chưa có mức cọc ⇒ 409, không tạo Payment.
/// TADSS giả trả chậm 1,5 s để giữ khoảng hở; mọi chờ đều theo điều kiện (đọc lại DB), không sleep cố định.
/// </summary>
[Trait("Category", "Integration")]
[Trait("Category", "Http")]
[Trait("Category", "Booking")]
public sealed class RetryPaymentDuringDecisionTests(PostgreSqlIntegrationFixture database, HttpTestHostFixture host)
    : OnlineBookingTestBase(database, host)
{
    private static readonly TimeSpan SlowTadss = TimeSpan.FromMilliseconds(1_500);
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);
    private const int SlowTadssTimeoutMs = 5_000;

    private sealed record RetryCall(HttpStatusCode Status, string Body)
    {
        public string? Code => JsonDocument.Parse(Body).RootElement.GetProperty("code").GetString();
    }

    private static async Task<RetryCall> RetryAsync(HttpClient client, Guid bookingId)
    {
        using var response = await client.PostAsync($"/api/me/bookings/{bookingId}/retry-payment", null);
        return new RetryCall(response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Khách đặt (TADSS trả chậm); ngay khi đơn PENDING có trong DB (transaction 1 đã commit, transaction 2 chưa chạy), cùng khách gọi
    /// <c>retry-payment</c>. Trả response của lần thanh toán lại, response đặt sân và đơn sau cùng.
    /// </summary>
    private async Task<(RetryCall Retry, BookingCall Booking, Booking Final)> RetryWhileWaitingAsync(BookableCourt court)
    {
        var customer = await SeedUserAsync();
        var client = await CustomerClientAsync(customer);
        var booking = BookAsync(court, customer: customer);

        var pending = await WaitUntilAsync(() => FindBookingOnCourtAsync(court.CourtId), b => b?.Status == BookingStatus.PENDING, WaitLimit);
        Assert.NotNull(pending);
        // Khoảng hở thật: giao dịch 2 chưa ghi mức cọc
        Assert.Null(pending.Invoice?.DepositSource);

        var retry = await RetryAsync(client, pending.Id);
        var (call, _) = await booking;
        return (retry, call, await RequireBookingAsync(pending.Id));
    }

    [Fact]
    [Trait("Catalog", "BE-IT-28")]
    public async Task RetryWhileTadssDecides_NeedApproval_IsRejectedAndNoPaymentIsCreated()
    {
        var tadss = await GetTadssAsync();
        using var _ = await UseTadssAsync(SlowTadssTimeoutMs);
        var approvalExpiresAt = DateTimeOffset.UtcNow.AddMinutes(20);
        tadss.RequireApprovalForAnyBooking(approvalExpiresAt, SlowTadss);
        var court = await SeedCourtAsync(200_000m);

        var (retry, call, final) = await RetryWhileWaitingAsync(court);

        Assert.True(retry.Status == HttpStatusCode.Conflict, $"retry-payment: {(int)retry.Status} {retry.Body}");
        Assert.Equal("CONFLICT", retry.Code);
        // Đặt sân vẫn đi đúng nhánh như không có gì chen vào
        await AssertStatusAsync(HttpStatusCode.Created, call);
        Assert.Equal("PENDING_APPROVAL", call.DataString("status"));
        Assert.Equal(BookingStatus.PENDING_APPROVAL, final.Status);
        // Không có Payment nào: Manager từ chối hay hết hạn duyệt đều không để lại tiền thu mà không có khoản hoàn
        Assert.Empty(final.Invoice?.Payments ?? []);
        Assert.Null(final.Invoice?.DepositSource);
        Assert.All(await ReadLocksAsync(final.Id), l => Assert.Equal(approvalExpiresAt.UtcDateTime, l.ExpiresAt, TimeSpan.FromSeconds(1)));
    }

    [Fact]
    [Trait("Catalog", "BE-IT-28")]
    public async Task RetryWhileTadssDecides_Approved_IsRejectedAndOnlyTheDepositPaymentExists()
    {
        var tadss = await GetTadssAsync();
        using var _ = await UseTadssAsync(SlowTadssTimeoutMs);
        tadss.ApproveAnyBooking(0.5m, 100_000m, SlowTadss);
        var court = await SeedCourtAsync(200_000m);

        var (retry, call, final) = await RetryWhileWaitingAsync(court);

        Assert.True(retry.Status == HttpStatusCode.Conflict, $"retry-payment: {(int)retry.Status} {retry.Body}");
        Assert.Equal("CONFLICT", retry.Code);
        await AssertStatusAsync(HttpStatusCode.Created, call);
        Assert.Equal("PENDING", call.DataString("status"));
        // Chỉ Payment cọc 50 % của transaction 2, không có Payment toàn bộ tổng đơn của lần thanh toán lại
        var payment = Assert.Single(final.Invoice?.Payments ?? []);
        Assert.Equal(100_000m, payment.Amount);
        Assert.Equal((DepositSource?)DepositSource.TADSS, final.Invoice?.DepositSource);
    }

    [Fact]
    [Trait("Catalog", "BE-IT-28")]
    public async Task RetryAfterTheDecision_Approved_ChargesTheDepositWithANewLink()
    {
        // Đối chứng: thanh toán lại sau khi đã có mức cọc vẫn chạy như cũ
        var tadss = await GetTadssAsync();
        using var _ = await UseTadssAsync();
        tadss.ApproveAnyBooking(0.3m, 60_000m);
        var court = await SeedCourtAsync(200_000m);
        var customer = await SeedUserAsync();

        var (call, _) = await BookAsync(court, customer: customer);
        await AssertStatusAsync(HttpStatusCode.Created, call);
        var retry = await RetryAsync(await CustomerClientAsync(customer), call.BookingId);

        Assert.True(retry.Status == HttpStatusCode.OK, $"retry-payment: {(int)retry.Status} {retry.Body}");
        var data = JsonDocument.Parse(retry.Body).RootElement.GetProperty("data");
        Assert.Equal(60_000m, VnPayAmount(data.GetProperty("paymentUrl").GetString()!));
        var final = await RequireBookingAsync(call.BookingId);
        // Payment cũ của transaction 2 bị đánh FAILED, Payment mới cùng số cọc
        Assert.Equal(2, final.Invoice?.Payments.Count);
        Assert.All(final.Invoice!.Payments, p => Assert.Equal(60_000m, p.Amount));
    }
}
