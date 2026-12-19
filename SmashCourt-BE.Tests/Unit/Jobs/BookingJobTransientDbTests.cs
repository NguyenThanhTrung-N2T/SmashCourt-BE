using Microsoft.Extensions.Logging;
using Moq;
using SmashCourt_BE.Helpers;
using SmashCourt_BE.Models.Enums;
using SmashCourt_BE.Tests.TestData;

namespace SmashCourt_BE.Tests.Unit.Jobs;

/// <summary>
/// Job gặp lỗi kết nối DB tạm thời (Neon hoặc mạng cắt kết nối): job dọn dẹp chỉ xóa theo hạn (Job-05) thử lại một lần rồi mới bỏ lượt;
/// job đổi trạng thái đơn (Job-01, Job-02, Job-04) không thử lại trong lượt. Cả hai chỉ ghi Warning không kèm stack, không ném ra Hangfire;
/// lỗi không tạm thời vẫn ghi Error kèm exception như cũ.
/// </summary>
[Trait("Category", TestCategories.Booking)]
public class BookingJobTransientDbTests
{
    private readonly BookingJobTestBuilder _builder = new();

    private IReadOnlyList<ListLogger<SmashCourt_BE.Jobs.BookingJob>.Entry> Entries => _builder.Logger.Entries;

    private void AssertNoErrorLogged() => Assert.DoesNotContain(Entries, e => e.Level >= LogLevel.Error);

    // ── Job-05: thử lại một lần ──────────────────────────────────────────

    [Fact]
    public async Task CleanupExpiredSlotInterestsAsync_WhenConnectionDropsOnce_RetriesAndCompletesTheRun()
    {
        _builder.SlotInterestRepository.SetupSequence(x => x.DeleteExpiredAsync())
            .ThrowsAsync(DbErrorFactory.ConnectionResetWrappedByEf())
            .ReturnsAsync(3);
        var job = _builder.Build();

        var running = job.CleanupExpiredSlotInterestsAsync();
        _builder.Time.Advance(TransientDbHelper.RetryDelay);
        await running;

        _builder.SlotInterestRepository.Verify(x => x.DeleteExpiredAsync(), Times.Exactly(2));
        var retry = Assert.Single(Entries, e => e.Level == LogLevel.Warning);
        Assert.Null(retry.Exception);
        Assert.Contains("[Job-05]", retry.Message);
        Assert.Contains(Entries, e => e.Level == LogLevel.Information && e.Message.Contains("3 bản đăng ký"));
        AssertNoErrorLogged();
    }

    [Fact]
    public async Task CleanupExpiredSlotInterestsAsync_WhenConnectionDropsTwice_SkipsTheRunWithWarningsOnly()
    {
        _builder.SlotInterestRepository.Setup(x => x.DeleteExpiredAsync()).ThrowsAsync(DbErrorFactory.ConnectionReset());
        var job = _builder.Build();

        var running = job.CleanupExpiredSlotInterestsAsync();
        _builder.Time.Advance(TransientDbHelper.RetryDelay);
        await running;

        _builder.SlotInterestRepository.Verify(x => x.DeleteExpiredAsync(), Times.Exactly(2));
        Assert.Equal(2, Entries.Count);
        Assert.All(Entries, e =>
        {
            Assert.Equal(LogLevel.Warning, e.Level);
            Assert.Null(e.Exception);
        });
        Assert.Contains("lượt sau tự chạy lại", Entries[1].Message);
    }

    [Fact]
    public async Task CleanupExpiredSlotInterestsAsync_WhenErrorIsNotTransient_LogsErrorWithExceptionAndDoesNotRetry()
    {
        var error = DbErrorFactory.UniqueViolation();
        _builder.SlotInterestRepository.Setup(x => x.DeleteExpiredAsync()).ThrowsAsync(error);
        var job = _builder.Build();

        await job.CleanupExpiredSlotInterestsAsync();

        _builder.SlotInterestRepository.Verify(x => x.DeleteExpiredAsync(), Times.Once);
        var entry = Assert.Single(Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Same(error, entry.Exception);
    }

    // ── Job đổi trạng thái đơn: không thử lại, chỉ Warning ───────────────

    [Fact]
    public async Task ProcessExpiredActiveBookingsAsync_WhenLoadingCandidatesLosesConnection_LogsOneWarningWithoutStack()
    {
        _builder.BookingRepository.Setup(x => x.GetPlayEndCandidatesAsync(BookingJobTestBuilder.Today))
            .ThrowsAsync(DbErrorFactory.ConnectionResetWrappedByEf());

        await _builder.Build().ProcessExpiredActiveBookingsAsync();

        var warning = Assert.Single(Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Null(warning.Exception);
        Assert.Contains("[Job-02]", warning.Message);
        _builder.BookingRepository.Verify(x => x.GetPlayEndCandidatesAsync(BookingJobTestBuilder.Today), Times.Once);
    }

    [Fact]
    public async Task ProcessExpiredActiveBookingsAsync_WhenOneBookingLosesConnection_WarnsForThatBookingAndCountsItAsError()
    {
        var booking = BookingJobTestBuilder.Booking(BookingStatus.IN_PROGRESS, new TimeOnly(15, 0), new TimeOnly(16, 0));
        _builder.BookingRepository.Setup(x => x.GetPlayEndCandidatesAsync(BookingJobTestBuilder.Today)).ReturnsAsync([booking]);
        _builder.BookingRepository.Setup(x => x.LockAsync(booking.Id)).ThrowsAsync(DbErrorFactory.ConnectionReset());

        await _builder.Build().ProcessExpiredActiveBookingsAsync();

        var warning = Assert.Single(Entries, e => e.Level == LogLevel.Warning);
        Assert.Null(warning.Exception);
        Assert.Contains(booking.Id.ToString(), warning.Message);
        Assert.Contains(Entries, e => e.Level == LogLevel.Information && e.Message.Contains("lỗi 1"));
        AssertNoErrorLogged();
    }

    [Fact]
    public async Task DetectNoShowBookingsAsync_WhenLoadingCandidatesLosesConnection_LogsOneWarningWithoutStack()
    {
        _builder.BookingRepository.Setup(x => x.GetNoShowCandidatesAsync(BookingJobTestBuilder.Today))
            .ThrowsAsync(DbErrorFactory.ConnectionReset());

        await _builder.Build().DetectNoShowBookingsAsync();

        var warning = Assert.Single(Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Null(warning.Exception);
        Assert.Contains("[Job-04]", warning.Message);
    }

    [Fact]
    public async Task CancelExpiredPendingBookingsAsync_WhenLoadingIdsLosesConnection_LogsOneWarningWithoutStack()
    {
        _builder.BookingRepository.Setup(x => x.GetExpiredUnpaidIdsAsync(It.IsAny<DateTime>(), It.IsAny<int>()))
            .ThrowsAsync(DbErrorFactory.ConnectionResetWrappedByEf());

        await _builder.Build().CancelExpiredPendingBookingsAsync();

        var warning = Assert.Single(Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Null(warning.Exception);
        Assert.Contains("[Job-01]", warning.Message);
    }

    [Fact]
    public async Task CancelExpiredPendingBookingsAsync_WhenLoadingIdsFailsForAnotherReason_StillLogsErrorWithException()
    {
        var error = new InvalidOperationException("lỗi lập trình");
        _builder.BookingRepository.Setup(x => x.GetExpiredUnpaidIdsAsync(It.IsAny<DateTime>(), It.IsAny<int>())).ThrowsAsync(error);

        await _builder.Build().CancelExpiredPendingBookingsAsync();

        var entry = Assert.Single(Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Same(error, entry.Exception);
    }
}
