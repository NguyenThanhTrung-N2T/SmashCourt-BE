namespace SmashCourt_BE.Models.Invariants
{
    /// <summary>
    /// Một mục kiểm chưa chứng minh được đúng hay sai (VD đơn hủy trước khi có cột tỷ lệ hoàn mà có khoản thu không khoản hoàn). Không phải
    /// <see cref="InvariantViolation"/> nhưng không bao giờ tính là đạt: lượt kiểm staging xếp trạng thái <c>INCONCLUSIVE</c>.
    /// </summary>
    public sealed record InvariantInconclusive(string Rule, Guid BookingId, string Reason, string? BookingCode = null)
    {
        public string BookingLabel => BookingCode ?? BookingId.ToString();
    }

    /// <summary>Kết quả của <c>BookingInvariantRules.EvaluateAll</c>: vi phạm và mục không kết luận được, cả hai đã sắp tất định.</summary>
    public sealed record InvariantEvaluation(IReadOnlyList<InvariantViolation> Violations, IReadOnlyList<InvariantInconclusive> Inconclusive);
}
