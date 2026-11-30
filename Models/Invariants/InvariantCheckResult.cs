namespace SmashCourt_BE.Models.Invariants
{
    /// <summary>
    /// Kết quả một lượt kiểm tính đúng: số đơn trong phạm vi và các vi phạm (rỗng khi sạch). <see cref="Inconclusive"/>: mục chưa chứng minh
    /// được đúng hay sai (VD đơn hủy trước khi có cột tỷ lệ hoàn); không phải vi phạm nhưng không bao giờ tính là đạt.
    /// </summary>
    public sealed record InvariantCheckResult(int CheckedBookings, IReadOnlyList<InvariantViolation> Violations)
    {
        public IReadOnlyList<InvariantInconclusive> Inconclusive { get; init; } = [];
    }
}
