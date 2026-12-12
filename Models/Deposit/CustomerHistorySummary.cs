namespace SmashCourt_BE.Models.Deposit;

/// <summary>
/// Số đếm và các sự kiện có ngày gần nhất trong lịch sử của khách gửi TADSS. So sánh theo giá trị, kể cả danh sách sự kiện.
/// </summary>
/// <param name="LastCompletedAtUtc">Giờ kết thúc chơi của đơn hoàn tất gần nhất; null khi chưa có</param>
/// <param name="Events">Tối đa <c>CustomerHistoryCalculator.MaxEvents</c> sự kiện mới nhất trước; mỗi loại không nhiều hơn bộ đếm cùng loại</param>
public sealed record CustomerHistorySummary(
    int CompletedCount,
    int NoShowCount,
    int CancelledCount,
    int LateCancelledCount,
    int PaymentExpiredCount,
    DateTime? LastCompletedAtUtc,
    IReadOnlyList<CustomerHistoryEvent> Events)
{
    public bool Equals(CustomerHistorySummary? other) =>
        other is not null
        && CompletedCount == other.CompletedCount
        && NoShowCount == other.NoShowCount
        && CancelledCount == other.CancelledCount
        && LateCancelledCount == other.LateCancelledCount
        && PaymentExpiredCount == other.PaymentExpiredCount
        && LastCompletedAtUtc == other.LastCompletedAtUtc
        && Events.SequenceEqual(other.Events);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(CompletedCount);
        hash.Add(NoShowCount);
        hash.Add(CancelledCount);
        hash.Add(LateCancelledCount);
        hash.Add(PaymentExpiredCount);
        hash.Add(LastCompletedAtUtc);
        foreach (var item in Events)
            hash.Add(item);
        return hash.ToHashCode();
    }
}
