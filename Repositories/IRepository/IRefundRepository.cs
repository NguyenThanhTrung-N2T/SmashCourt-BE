using SmashCourt_BE.Models.Cancellation;
using SmashCourt_BE.Models.Entities;

namespace SmashCourt_BE.Repositories.IRepository
{
    public interface IRefundRepository
    {
        // Tạo mới refund, trả về refund đã được tạo (có id)
        Task<Refund> CreateAsync(Refund refund);

        // Mọi khoản hoàn đang chờ của booking (không track, projection). Gọi SAU khi đã khóa dòng booking: IPN nào commit trước đều đã có trong
        // danh sách (L3, P6-68)
        Task<List<PendingRefund>> GetPendingForBookingAsync(Guid bookingId);

        // Hoàn tất các khoản đang chờ: PENDING → COMPLETED kèm người và giờ xử lý, bằng một câu có điều kiện status = PENDING. Số dòng đổi khác
        // số id (một khoản đã được xử lý) ⇒ ném InvalidOperationException; chạy trong transaction của caller thì ném là rollback
        Task CompletePendingAsync(IReadOnlyCollection<Guid> refundIds, Guid processedBy, DateTime processedAtUtc);
    }
}
