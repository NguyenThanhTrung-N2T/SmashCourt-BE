using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using SmashCourt_BE.Helpers;
using SmashCourt_BE.Tests.TestData;

namespace SmashCourt_BE.Tests.Unit.Helpers;

/// <summary>
/// Nhận biết lỗi kết nối DB tạm thời và thử lại một lần cho job nền: lỗi Neon / mạng cắt kết nối (kể cả khi EF bọc lại) là tạm thời;
/// lỗi dữ liệu và lỗi lập trình không phải; thử lại chỉ một lần, chờ đúng <see cref="TransientDbHelper.RetryDelay"/>, lỗi khác ném ngay.
/// </summary>
[Trait("Category", TestCategories.Helper)]
public class TransientDbHelperTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly ListLogger<TransientDbHelperTests> _logger = new();

    public static TheoryData<Exception> TransientErrors => new()
    {
        DbErrorFactory.ConnectionReset(),
        DbErrorFactory.ConnectionResetWrappedByEf()
    };

    public static TheoryData<Exception> NonTransientErrors => new()
    {
        DbErrorFactory.UniqueViolation(),
        new InvalidOperationException("Sequence contains no elements"),
        new InvalidOperationException("Bọc lỗi dữ liệu", DbErrorFactory.UniqueViolation()),
        new TimeoutException("Không phải lỗi của Npgsql")
    };

    [Theory]
    [MemberData(nameof(TransientErrors))]
    public void IsTransient_WhenConnectionWasCutEvenIfWrapped_ReturnsTrue(Exception error) =>
        Assert.True(TransientDbHelper.IsTransient(error));

    [Theory]
    [MemberData(nameof(NonTransientErrors))]
    public void IsTransient_WhenErrorIsNotAConnectionFailure_ReturnsFalse(Exception error) =>
        Assert.False(TransientDbHelper.IsTransient(error));

    [Fact]
    public void Describe_WhenWrappedByEf_ReturnsTheRootCauseSentence() =>
        Assert.Equal("An existing connection was forcibly closed by the remote host.",
            TransientDbHelper.Describe(DbErrorFactory.ConnectionResetWrappedByEf()));

    [Fact]
    public async Task RetryOnceAsync_WhenFirstAttemptSucceeds_RunsOnceAndLogsNothing()
    {
        var calls = 0;

        var result = await TransientDbHelper.RetryOnceAsync(() => Task.FromResult(++calls), _time, _logger, "Job-03");

        Assert.Equal(1, result);
        Assert.Equal(1, calls);
        Assert.Empty(_logger.Entries);
    }

    [Theory]
    [MemberData(nameof(TransientErrors))]
    public async Task RetryOnceAsync_WhenFirstAttemptLosesConnection_WaitsThenRetriesOnceAndLogsOneShortWarning(Exception error)
    {
        var calls = 0;

        var running = TransientDbHelper.RetryOnceAsync(
            () => ++calls == 1 ? Task.FromException<int>(error) : Task.FromResult(7), _time, _logger, "Job-03");

        // Chưa thử lại trước khi đủ thời gian chờ
        _time.Advance(TransientDbHelper.RetryDelay - TimeSpan.FromMilliseconds(1));
        Assert.False(running.IsCompleted);
        Assert.Equal(1, calls);

        _time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(7, await running);
        Assert.Equal(2, calls);
        var warning = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Null(warning.Exception);
        Assert.Contains("[Job-03]", warning.Message);
        Assert.Contains("forcibly closed", warning.Message);
    }

    [Fact]
    public async Task RetryOnceAsync_WhenBothAttemptsLoseConnection_ThrowsTheSecondErrorAfterTwoAttempts()
    {
        var calls = 0;
        var second = DbErrorFactory.ConnectionReset();

        var running = TransientDbHelper.RetryOnceAsync(
            () => ++calls == 1 ? Task.FromException<int>(DbErrorFactory.ConnectionReset()) : Task.FromException<int>(second),
            _time, _logger, "Job-03");
        _time.Advance(TransientDbHelper.RetryDelay);

        var thrown = await Assert.ThrowsAsync<Npgsql.NpgsqlException>(() => running);
        Assert.Same(second, thrown);
        Assert.Equal(2, calls);
    }

    [Theory]
    [MemberData(nameof(NonTransientErrors))]
    public async Task RetryOnceAsync_WhenErrorIsNotTransient_ThrowsImmediatelyWithoutRetrying(Exception error)
    {
        var calls = 0;

        var running = TransientDbHelper.RetryOnceAsync(() =>
        {
            calls++;
            return Task.FromException<int>(error);
        }, _time, _logger, "Job-03");

        Assert.True(running.IsCompleted);
        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => running);
        Assert.Same(error, thrown);
        Assert.Equal(1, calls);
        Assert.Empty(_logger.Entries);
    }

    [Fact]
    public void LogSkippedRun_WritesOneWarningWithoutStackTrace()
    {
        TransientDbHelper.LogSkippedRun(_logger, "Job-02", DbErrorFactory.ConnectionResetWrappedByEf());

        var warning = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Null(warning.Exception);
        Assert.Contains("[Job-02]", warning.Message);
        Assert.Contains("lượt sau tự chạy lại", warning.Message);
    }
}
