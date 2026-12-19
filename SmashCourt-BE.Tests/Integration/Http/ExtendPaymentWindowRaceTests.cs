using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmashCourt_BE.Data;
using SmashCourt_BE.Helpers;
using SmashCourt_BE.Models.Entities;
using SmashCourt_BE.Models.Enums;
using SmashCourt_BE.Repositories;

namespace SmashCourt_BE.Tests.Integration.Http;

/// <summary>
/// L1, lớp chặn ở repository (BE-IT-28): test HTTP chỉ chạm lớp kiểm của service (trả 409 trước), nên đua thật ở đây. Phiên A mở transaction
/// và chạy đúng câu của giao dịch 2 (<c>ApplyPaymentRequiredAsync</c>: ghi mức cọc) nhưng chưa commit; phiên B gọi
/// <c>ExtendPaymentWindowAsync</c>. Điều kiện "hóa đơn đã có mức cọc" nằm trong WHERE nên B không thấy dòng nào khớp (mức cọc của A chưa
/// commit) và trả <c>false</c> ngay, không đứng chờ khóa: từ chối nhầm trong khoảng đó là chấp nhận được (khách bấm lại sau ít giây),
/// điều không bao giờ xảy ra là kéo hạn trên hóa đơn chưa có mức cọc.
/// </summary>
[Trait("Category", "Integration")]
[Trait("Category", "Http")]
[Trait("Category", "Booking")]
[Trait("Catalog", "BE-IT-28")]
public sealed class ExtendPaymentWindowRaceTests(PostgreSqlIntegrationFixture database, HttpTestHostFixture host)
    : PaymentCancellationTestBase(database, host)
{
    /// <summary>Đơn PENDING như sau giao dịch 1: hóa đơn chưa có mức cọc (đơn dựng qua API rồi xóa mức cọc).</summary>
    private async Task<Order> OrderBetweenTheTwoTransactionsAsync()
    {
        var order = await BookPendingAsync();
        await WithDbAsync(db => db.Invoices.Where(i => i.BookingId == order.BookingId).ExecuteUpdateAsync(s => s
            .SetProperty(i => i.DepositRate, (decimal?)null)
            .SetProperty(i => i.DepositAmount, (decimal?)null)
            .SetProperty(i => i.DepositSource, (DepositSource?)null)));
        return order;
    }

    private async Task<(IServiceScope Scope, SmashCourtContext Db)> OpenSessionAsync()
    {
        var factory = await GetFactoryAsync();
        var scope = factory.Services.CreateScope();
        return (scope, scope.ServiceProvider.GetRequiredService<SmashCourtContext>());
    }

    /// <summary>Phiên B (kết nối riêng): gọi hàm trong transaction của chính nó (hàm yêu cầu transaction).</summary>
    private async Task<bool> ExtendFromAnotherSessionAsync(Guid bookingId, DateTime newExpiry)
    {
        var factory = await GetFactoryAsync();
        return await Task.Run(async () =>
        {
            using var scope = factory.Services.CreateScope();
            var repository = new BookingRepository(scope.ServiceProvider.GetRequiredService<SmashCourtContext>());
            using var transaction = TransactionScopeHelper.ReadCommitted();
            var extended = await repository.ExtendPaymentWindowAsync(bookingId, newExpiry, DateTime.UtcNow);
            transaction.Complete();
            return extended;
        }).WaitAsync(TimeSpan.FromSeconds(15));
    }

    private Task<(DateTime? InvoiceExpiry, DepositSource? Source, List<DateTime> LockExpiries)> ReadWindowAsync(Guid bookingId) =>
        WithDbAsync(async db =>
        {
            var invoice = await db.Invoices.AsNoTracking().SingleAsync(i => i.BookingId == bookingId);
            var locks = await db.SlotLocks.AsNoTracking().Where(l => l.BookingId == bookingId).Select(l => l.ExpiresAt).ToListAsync();
            return (invoice.ExpiresAt, invoice.DepositSource, locks);
        });

    [Fact]
    public async Task RetryWhileTheDepositIsBeingWritten_LosesThenWinsOnceTheDepositIsCommitted()
    {
        var order = await OrderBetweenTheTwoTransactionsAsync();
        var before = await ReadWindowAsync(order.BookingId);
        // PostgreSQL lưu tới micro giây: cắt bớt để so sánh bằng
        var utc = DateTime.UtcNow.AddMinutes(10);
        var newExpiry = new DateTime(utc.Ticks - utc.Ticks % 10, DateTimeKind.Utc);

        var (scope, db) = await OpenSessionAsync();
        using (scope)
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            // Giao dịch 2 đang chạy: đã ghi mức cọc, chưa commit
            Assert.True(await new BookingRepository(db).ApplyPaymentRequiredAsync(
                order.BookingId, null, 0.5m, 100_000m, DepositSource.TADSS, null, DateTime.UtcNow));

            Assert.False(await ExtendFromAnotherSessionAsync(order.BookingId, newExpiry));
            var during = await ReadWindowAsync(order.BookingId);
            Assert.Null(during.Source);
            Assert.Equal(before.InvoiceExpiry, during.InvoiceExpiry);
            Assert.Equal(before.LockExpiries, during.LockExpiries);

            await transaction.CommitAsync();
        }

        // Sau khi mức cọc đã commit, thanh toán lại chạy như cũ và ghi hạn cho cả hóa đơn lẫn slot lock
        Assert.True(await ExtendFromAnotherSessionAsync(order.BookingId, newExpiry));
        var after = await ReadWindowAsync(order.BookingId);
        Assert.Equal(DepositSource.TADSS, after.Source);
        Assert.Equal(newExpiry, after.InvoiceExpiry);
        Assert.All(after.LockExpiries, e => Assert.Equal(newExpiry, e));
    }

    [Fact]
    public async Task RetryWhileTheDepositWriteRollsBack_LosesAndChangesNothing()
    {
        var order = await OrderBetweenTheTwoTransactionsAsync();
        var before = await ReadWindowAsync(order.BookingId);

        var (scope, db) = await OpenSessionAsync();
        using (scope)
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            Assert.True(await new BookingRepository(db).ApplyPaymentRequiredAsync(
                order.BookingId, null, 0.5m, 100_000m, DepositSource.TADSS, null, DateTime.UtcNow));
            Assert.False(await ExtendFromAnotherSessionAsync(order.BookingId, DateTime.UtcNow.AddMinutes(10)));

            await transaction.RollbackAsync();
        }

        // Giao dịch 2 lỗi: hóa đơn vẫn chưa có mức cọc ⇒ vẫn không kéo hạn
        Assert.False(await ExtendFromAnotherSessionAsync(order.BookingId, DateTime.UtcNow.AddMinutes(10)));
        var after = await ReadWindowAsync(order.BookingId);
        Assert.Null(after.Source);
        Assert.Equal(before.InvoiceExpiry, after.InvoiceExpiry);
        Assert.Equal(before.LockExpiries, after.LockExpiries);
    }
}
