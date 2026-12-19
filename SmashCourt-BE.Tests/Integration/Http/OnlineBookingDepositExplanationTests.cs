using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SmashCourt_BE.Common;
using SmashCourt_BE.Models.Entities;
using SmashCourt_BE.Models.Enums;

namespace SmashCourt_BE.Tests.Integration.Http;

/// <summary>
/// Câu giải thích mức cọc bị nâng (bookings.deposit_explanation) qua HTTP thật, TADSS là WireMock: được soạn từ riskAssessment, lưu cùng
/// transaction ghi quyết định, trả ở mọi đường dựng BookingDto / OnlineBookingResponse / BookingApprovalResultDto, và chỉ chủ đơn cùng
/// nhân viên đúng chi nhánh thấy. Đơn 200.000 đ, cọc nâng 80 % = 160.000 đ.
/// </summary>
[Trait("Category", "Integration")]
[Trait("Category", "Http")]
[Trait("Category", "Booking")]
public sealed class OnlineBookingDepositExplanationTests(PostgreSqlIntegrationFixture database, HttpTestHostFixture host)
    : PaymentCancellationTestBase(database, host)
{
    private const string RaisedSentence =
        "Cọc 80 % (mức thường 50 %) vì bạn có 1 lần không đến hoặc hủy sát giờ, gần nhất ngày 03/11/2026. Đến chơi đầy đủ thêm 4 lần nữa thì cọc về mức thường.";

    private static void RaisedDeposit(JsonObject json) =>
        json["deposit"] = new JsonObject { ["rate"] = 0.8m, ["amount"] = 160_000m, ["currency"] = "VND" };

    /// <summary>Đơn bị nâng cọc 80 % qua đường đặt sân thật; trả về call, khách và sân.</summary>
    private async Task<(BookingCall Call, User Customer, BookableCourt Court)> BookRaisedAsync()
    {
        var tadss = await GetTadssAsync();
        using var _ = await UseTadssAsync();
        var court = await SeedCourtAsync(200_000m);
        tadss.ReplyForAnyBooking("decision-result.approved-risk.json", RaisedDeposit);
        var (call, customer) = await BookAsync(court);
        await AssertStatusAsync(HttpStatusCode.Created, call);
        return (call, customer, court);
    }

    private async Task<ApiCall> MyBookingAsync(User customer, Guid bookingId) =>
        await SendAsync((await CustomerClientAsync(customer)).GetAsync($"/api/me/bookings/{bookingId}"));

    private async Task<JsonElement> MyHistoryRowAsync(User customer, Guid bookingId)
    {
        var history = await SendAsync((await CustomerClientAsync(customer)).GetAsync("/api/me/bookings?pageSize=50"));
        await AssertApiStatusAsync(HttpStatusCode.OK, history);
        return history.Data.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == bookingId);
    }

    /// <summary>Ba cách nhân viên xem một đơn: theo id, chi tiết đầy đủ, dòng trong danh sách.</summary>
    private async Task<List<JsonElement>> StaffViewsAsync(User staff, Guid bookingId)
    {
        var client = await CreateClientForAsync(staff);
        var byId = await SendAsync(client.GetAsync($"/api/bookings/{bookingId}"));
        await AssertApiStatusAsync(HttpStatusCode.OK, byId);
        var details = await SendAsync(client.GetAsync($"/api/bookings/details/{bookingId}"));
        await AssertApiStatusAsync(HttpStatusCode.OK, details);
        var list = await SendAsync(client.GetAsync($"/api/bookings?bookingCode={byId.DataString("bookingCode")}&pageSize=50"));
        await AssertApiStatusAsync(HttpStatusCode.OK, list);
        var row = list.Data.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == bookingId);
        return [byId.Data, details.Data, row];
    }

    private static string? ExplanationOf(JsonElement view) =>
        view.GetProperty("depositExplanation").ValueKind == JsonValueKind.Null ? null : view.GetProperty("depositExplanation").GetString();

    // ───────────────────────── Đặt sân: soạn, lưu, trả ─────────────────────────

    [Fact]
    [Trait("Catalog", "BE-IT-02")]
    public async Task RaisedDeposit_ResponseCarriesTheSentence_AndItIsStoredWithTheDecision()
    {
        var (call, _, _) = await BookRaisedAsync();

        Assert.Equal("TADSS", call.DataString("depositSource"));
        Assert.Equal((0.8m, 160_000m, 40_000m),
            (call.DataDecimal("depositRate"), call.DataDecimal("depositAmount"), call.DataDecimal("remainingAmount")));
        Assert.Equal(RaisedSentence, call.DataString("depositExplanation"));
        var booking = await RequireBookingAsync(call.BookingId);
        Assert.Equal(RaisedSentence, booking.DepositExplanation);
        Assert.NotNull(booking.TadssDecisionId);
        Assert.Equal(160_000m, VnPayAmount(call.DataString("paymentUrl") ?? ""));
    }

    [Fact]
    public async Task RaisedDeposit_ChangeOfTheRiskNumbers_ChangesTheSentence()
    {
        var tadss = await GetTadssAsync();
        using var _ = await UseTadssAsync();
        var court = await SeedCourtAsync(200_000m);
        tadss.ReplyForAnyBooking("decision-result.approved-risk.json", json =>
        {
            RaisedDeposit(json);
            json["riskAssessment"] = new JsonObject
            {
                ["baseDepositRate"] = 0.5m, ["riskScore"] = 0.4m, ["adverseCount"] = 3, ["settledCount"] = 9,
                ["lastAdverseAt"] = "2026-11-18T00:30:00+07:00", ["completionsToBaseRate"] = null
            };
        });

        var (call, _) = await BookAsync(court);

        await AssertStatusAsync(HttpStatusCode.Created, call);
        Assert.Equal(
            "Cọc 80 % (mức thường 50 %) vì bạn có 3 lần không đến hoặc hủy sát giờ, gần nhất ngày 18/11/2026. Đến chơi đầy đủ thêm hơn 50 lần nữa thì cọc về mức thường.",
            call.DataString("depositExplanation"));
    }

    [Fact]
    public async Task RaisedDeposit_WhenTheOnlinePaymentLinkFails_NoSentenceIsLeftBehind()
    {
        // Lỗi của cổng khi tạo link ở transaction 2 (thiếu mã terminal) làm transaction rollback: không có quyết định nên cũng không có câu mồ côi
        var tadss = await GetTadssAsync();
        using var _ = await UseTadssAsync();
        var court = await SeedCourtAsync(200_000m);
        tadss.ReplyForAnyBooking("decision-result.approved-risk.json", RaisedDeposit);
        var factory = await GetFactoryAsync();
        BookingCall call;
        factory.SetSetting("VnPay:TmnCode", "");
        try
        {
            call = (await BookAsync(court)).Call;
        }
        finally
        {
            factory.SetSetting("VnPay:TmnCode", null);
        }

        Assert.Equal(HttpStatusCode.InternalServerError, call.Status);
        var booking = await FindBookingOnCourtAsync(court.CourtId) ?? throw new InvalidOperationException("Không thấy đơn của transaction 1");
        Assert.Null(booking.DepositExplanation);
        Assert.Null(booking.TadssDecisionId);
        Assert.Null(booking.Invoice!.DepositSource);
    }

    // ───────────────────────── Không có câu ─────────────────────────

    public static TheoryData<string> UnraisedSamples => new()
    {
        "decision-result.approved.json",          // strategy khác, không có riskAssessment
        "decision-result.approved-fallback.json"  // fallback của runtime TADSS: cọc 100 %
    };

    [Theory]
    [MemberData(nameof(UnraisedSamples))]
    public async Task TadssDecisionWithoutRisk_HasNoSentenceAnywhere(string sample)
    {
        var tadss = await GetTadssAsync();
        using var _ = await UseTadssAsync();
        var court = await SeedCourtAsync(200_000m);
        tadss.ReplyForAnyBooking(sample, json =>
            json["deposit"] = new JsonObject { ["rate"] = 1m, ["amount"] = 200_000m, ["currency"] = "VND" });

        var (call, customer) = await BookAsync(court);

        await AssertStatusAsync(HttpStatusCode.Created, call);
        Assert.Equal(JsonValueKind.Null, call.Data.GetProperty("depositExplanation").ValueKind);
        Assert.Null((await RequireBookingAsync(call.BookingId)).DepositExplanation);
        Assert.Null(ExplanationOf((await MyBookingAsync(customer, call.BookingId)).Data));
    }

    [Fact]
    public async Task WhenTheFlagIsOff_HasNoSentence()
    {
        var court = await SeedCourtAsync(200_000m);

        var (call, _) = await BookAsync(court);

        await AssertStatusAsync(HttpStatusCode.Created, call);
        Assert.Equal("FULL_PAYMENT_FALLBACK", call.DataString("depositSource"));
        Assert.Equal(JsonValueKind.Null, call.Data.GetProperty("depositExplanation").ValueKind);
        Assert.Null((await RequireBookingAsync(call.BookingId)).DepositExplanation);
    }

    [Fact]
    public async Task WhenTadssFails_FallbackFullDepositHasNoSentence()
    {
        var tadss = await GetTadssAsync();
        using var _ = await UseTadssWithShortTimeoutAsync();
        var court = await SeedCourtAsync(200_000m);
        tadss.ReplyTooSlowly();

        var (call, _) = await BookAsync(court);

        await AssertStatusAsync(HttpStatusCode.Created, call);
        Assert.Equal("FULL_PAYMENT_FALLBACK", call.DataString("depositSource"));
        Assert.Equal(JsonValueKind.Null, call.Data.GetProperty("depositExplanation").ValueKind);
        Assert.Null((await RequireBookingAsync(call.BookingId)).DepositExplanation);
    }

    [Fact]
    public async Task RaisedDepositBelowTheOnlineMinimum_ConfirmsAtTheCounterWithoutASentence()
    {
        // Đơn 4.000 đ, cọc nâng 80 % = 3.200 đ < mức thanh toán online tối thiểu: xác nhận, thu tại quầy nên không có gì để giải thích
        var tadss = await GetTadssAsync();
        using var _ = await UseTadssAsync();
        var court = await SeedCourtAsync(4_000m);
        tadss.ReplyForAnyBooking("decision-result.approved-risk.json", json =>
            json["deposit"] = new JsonObject { ["rate"] = 0.8m, ["amount"] = 3_200m, ["currency"] = "VND" });

        var (call, customer) = await BookAsync(court);

        await AssertStatusAsync(HttpStatusCode.Created, call);
        Assert.Equal("CONFIRMED", call.DataString("status"));
        Assert.Equal(JsonValueKind.Null, call.Data.GetProperty("depositExplanation").ValueKind);
        Assert.Null((await RequireBookingAsync(call.BookingId)).DepositExplanation);
        Assert.Null(ExplanationOf((await MyBookingAsync(customer, call.BookingId)).Data));
    }

    [Fact]
    public async Task NeedApproval_HasNoSentence_AndTheApprovalResultKeepsTheKeyNull()
    {
        var tadss = await GetTadssAsync();
        using var _ = await UseTadssAsync();
        var pending = await CreatePendingApprovalAsync(tadss);
        Assert.Null((await ReadApprovalBookingAsync(pending.BookingId)).DepositExplanation);
        Assert.Null(ExplanationOf((await MyBookingAsync(pending.Customer, pending.BookingId)).Data));
        var manager = await SeedManagerAsync(pending.Court.BranchId);
        tadss.ReplyOverride(pending.DecisionId, "APPROVE", manager.Id.ToString(), Reason, 0.3m, 60_000m);

        var approved = await ApproveAsync(await CreateClientForAsync(manager), pending.BookingId, 0.3m);

        await AssertApiStatusAsync(HttpStatusCode.OK, approved);
        Assert.Equal(JsonValueKind.Null, approved.Data.GetProperty("depositExplanation").ValueKind);
    }

    [Fact]
    public async Task ApprovalResult_ReturnsTheSentenceStoredOnTheBooking()
    {
        // Đường duyệt đọc cột đã lưu của đơn (đơn chờ duyệt thường không có; ở đây ghi tay để thấy câu đi qua đúng)
        var tadss = await GetTadssAsync();
        using var _ = await UseTadssAsync();
        var pending = await CreatePendingApprovalAsync(tadss);
        await WithDbAsync(db => db.Bookings.Where(b => b.Id == pending.BookingId)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.DepositExplanation, "Câu đã lưu")));
        var manager = await SeedManagerAsync(pending.Court.BranchId);
        tadss.ReplyOverride(pending.DecisionId, "APPROVE", manager.Id.ToString(), Reason, 0.3m, 60_000m);

        var approved = await ApproveAsync(await CreateClientForAsync(manager), pending.BookingId, 0.3m);

        await AssertApiStatusAsync(HttpStatusCode.OK, approved);
        Assert.Equal("Câu đã lưu", approved.DataString("depositExplanation"));
    }

    [Fact]
    public async Task WalkInBooking_HasNoSentence()
    {
        var court = await SeedCourtAsync(200_000m);
        var staff = await SeedStaffAsync(court.BranchId);

        var bookingId = await CreateWalkInAsync(staff, court, payNow: false);

        Assert.Null((await RequireBookingAsync(bookingId)).DepositExplanation);
        foreach (var view in await StaffViewsAsync(staff, bookingId))
            Assert.Null(ExplanationOf(view));
    }

    // ───────────────────────── Ai thấy câu ─────────────────────────

    [Fact]
    public async Task OwnerCustomer_SeesTheSentenceOnDetailAndOnHistory()
    {
        var (call, customer, _) = await BookRaisedAsync();

        var detail = await MyBookingAsync(customer, call.BookingId);

        await AssertApiStatusAsync(HttpStatusCode.OK, detail);
        Assert.Equal(RaisedSentence, ExplanationOf(detail.Data));
        Assert.Equal(RaisedSentence, ExplanationOf(await MyHistoryRowAsync(customer, call.BookingId)));
    }

    [Fact]
    public async Task AnotherCustomer_CannotSeeTheBookingOrItsSentence()
    {
        var (call, _, _) = await BookRaisedAsync();
        var other = await SeedUserAsync();

        var detail = await MyBookingAsync(other, call.BookingId);
        var history = await SendAsync((await CustomerClientAsync(other)).GetAsync("/api/me/bookings?pageSize=50"));

        Assert.Equal(HttpStatusCode.Forbidden, detail.Status);
        Assert.Equal(ErrorCodes.Forbidden, detail.Code);
        Assert.DoesNotContain("Cọc 80 %", detail.Raw);
        await AssertApiStatusAsync(HttpStatusCode.OK, history);
        Assert.Empty(history.Data.GetProperty("items").EnumerateArray());
        Assert.DoesNotContain("Cọc 80 %", history.Raw);
    }

    [Fact]
    public async Task StaffAndManagerOfTheBranch_SeeTheSentenceOnEveryView()
    {
        var (call, _, court) = await BookRaisedAsync();
        var staff = await SeedStaffAsync(court.BranchId);
        var manager = await SeedManagerAsync(court.BranchId);

        foreach (var user in new[] { staff, manager })
        {
            var views = await StaffViewsAsync(user, call.BookingId);
            Assert.Equal(3, views.Count);
            Assert.All(views, view => Assert.Equal(RaisedSentence, ExplanationOf(view)));
        }
    }

    [Fact]
    public async Task StaffOfAnotherBranch_CannotSeeTheBookingOrItsSentence()
    {
        var (call, _, _) = await BookRaisedAsync();
        var otherBranch = await SeedCourtAsync();
        var staff = await SeedStaffAsync(otherBranch.BranchId);
        var client = await CreateClientForAsync(staff);

        var byId = await SendAsync(client.GetAsync($"/api/bookings/{call.BookingId}"));
        var details = await SendAsync(client.GetAsync($"/api/bookings/details/{call.BookingId}"));
        var list = await SendAsync(client.GetAsync($"/api/bookings?bookingCode={call.DataString("bookingCode")}&pageSize=50"));

        Assert.Equal(HttpStatusCode.Forbidden, byId.Status);
        Assert.Equal(HttpStatusCode.Forbidden, details.Status);
        Assert.DoesNotContain("Cọc 80 %", byId.Raw + details.Raw + list.Raw);
    }

    // ───────────────────────── Thanh toán lại, hủy ─────────────────────────

    [Fact]
    public async Task RetryPayment_ReturnsTheStoredSentence()
    {
        var (call, customer, _) = await BookRaisedAsync();

        var retry = await RetryAsync(customer, call.BookingId);

        await AssertApiStatusAsync(HttpStatusCode.OK, retry);
        Assert.Equal(RaisedSentence, retry.DataString("depositExplanation"));
        Assert.Equal(160_000m, retry.DataDecimal("depositAmount"));
    }

    [Fact]
    public async Task RetryPayment_OfAnOrderWithoutASentence_ReturnsNull()
    {
        var order = await BookPendingAsync();

        var retry = await RetryAsync(order.Customer, order.BookingId);

        await AssertApiStatusAsync(HttpStatusCode.OK, retry);
        Assert.Equal(JsonValueKind.Null, retry.Data.GetProperty("depositExplanation").ValueKind);
    }

    [Fact]
    public async Task CancelledBooking_KeepsTheSentence()
    {
        var (call, customer, court) = await BookRaisedAsync();
        await AssertApiStatusAsync(HttpStatusCode.OK, await CustomerCancelAsync(customer, call.BookingId));

        var booking = await RequireBookingAsync(call.BookingId);
        Assert.Equal(BookingStatus.CANCELLED, booking.Status);
        Assert.Equal(RaisedSentence, booking.DepositExplanation);
        var detail = await MyBookingAsync(customer, call.BookingId);
        Assert.Equal("CANCELLED", detail.DataString("status"));
        Assert.Equal(RaisedSentence, ExplanationOf(detail.Data));
        var staff = await SeedStaffAsync(court.BranchId);
        Assert.All(await StaffViewsAsync(staff, call.BookingId), view => Assert.Equal(RaisedSentence, ExplanationOf(view)));
    }

    [Fact]
    public async Task PaidBooking_KeepsTheSentenceAfterTheIpn()
    {
        var (call, customer, _) = await BookRaisedAsync();
        var payment = Assert.Single((await RequireBookingAsync(call.BookingId)).Invoice!.Payments);

        Assert.Equal(HttpStatusCode.OK, await IpnAsync(payment.TransactionRef!, payment.Amount));

        Assert.Equal(BookingStatus.PAID_ONLINE, (await RequireBookingAsync(call.BookingId)).Status);
        Assert.Equal(RaisedSentence, ExplanationOf((await MyBookingAsync(customer, call.BookingId)).Data));
    }
}
