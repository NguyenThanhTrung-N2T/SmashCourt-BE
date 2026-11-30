using SmashCourt_BE.Data;
using SmashCourt_BE.Models.Cancellation;
using SmashCourt_BE.Models.Entities;
using SmashCourt_BE.Repositories.IRepository;
using Microsoft.EntityFrameworkCore;
using SmashCourt_BE.Models.Enums;

namespace SmashCourt_BE.Repositories
{
    public class RefundRepository : IRefundRepository
    {
        private readonly SmashCourtContext _context;

        public RefundRepository(SmashCourtContext context)
        {
            _context = context;
        }

        public async Task<Refund> CreateAsync(Refund refund)
        {
            _context.Refunds.Add(refund);
            await _context.SaveChangesAsync();
            return refund;
        }

        public async Task<List<PendingRefund>> GetPendingForBookingAsync(Guid bookingId)
        {
            return await _context.Refunds
                .AsNoTracking()
                .Where(r => r.Payment.Invoice.BookingId == bookingId && r.Status == RefundStatus.PENDING)
                .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
                .Select(r => new PendingRefund(r.Id, r.PaymentId, r.Amount, r.RefundPercent))
                .ToListAsync();
        }

        public async Task CompletePendingAsync(IReadOnlyCollection<Guid> refundIds, Guid processedBy, DateTime processedAtUtc)
        {
            if (refundIds.Count == 0)
                throw new ArgumentException("Phải có ít nhất một khoản hoàn.", nameof(refundIds));
            if (processedAtUtc.Kind != DateTimeKind.Utc)
                throw new ArgumentException("Mốc thời gian phải có Kind = Utc.", nameof(processedAtUtc));

            var ids = refundIds.ToArray();
            var rows = await _context.Refunds
                .Where(r => ids.Contains(r.Id) && r.Status == RefundStatus.PENDING)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, RefundStatus.COMPLETED)
                    .SetProperty(r => r.ProcessedBy, (Guid?)processedBy)
                    .SetProperty(r => r.ProcessedAt, (DateTime?)processedAtUtc));
            if (rows != ids.Length)
                throw new InvalidOperationException(
                    $"Hoàn tất {rows}/{ids.Length} khoản hoàn: có khoản đã được xử lý hoặc không còn ở trạng thái chờ.");
        }

    }
}
