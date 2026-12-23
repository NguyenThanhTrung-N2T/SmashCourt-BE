using SmashCourt_BE.Models.Entities;

namespace SmashCourt_BE.Repositories.IRepository
{
    public interface IPaymentRepository
    {
        Task<Payment?> GetByTransactionRefAsync(string transactionRef);

        /// <summary>
        /// Lấy payment theo transaction ref với option AsNoTracking
        /// Dùng cho idempotency check để tránh EF Core tracking conflict
        /// </summary>
        Task<Payment?> GetByTransactionRefAsync(string transactionRef, bool asNoTracking);

        // tạo payment mới, trả về payment đã được tạo 
        Task<Payment> CreateAsync(Payment payment);

        Task<decimal> GetCollectedAmountAsync(Guid invoiceId);

        // Ghi nhận tiền về: mọi trạng thái trừ SUCCESS (link cũ đã bị đánh FAILED khi thanh toán lại vẫn được ghi nhận); false khi đã ghi nhận
        Task<bool> TryMarkSuccessAsync(Guid paymentId, DateTime nowUtc);

        // Thanh toán thất bại: chỉ Payment còn PENDING; false với link cũ hoặc kết quả lặp
        Task<bool> TryFailPendingAsync(Guid paymentId, DateTime nowUtc);

        // Payment còn PENDING của đơn đang chờ thanh toán, kèm hóa đơn (không track); null khi không có. Gọi sau khi khóa đơn
        Task<Payment?> GetPendingByInvoiceAsync(Guid invoiceId);

        // Đánh FAILED mọi Payment còn PENDING của hóa đơn, trừ exceptPaymentId; trả số dòng đã đổi
        Task<int> FailPendingByInvoiceAsync(Guid invoiceId, Guid? exceptPaymentId, DateTime nowUtc);

        // Cộng số đã hoàn vào Payment bằng một câu cộng dồn trong DB (không đọc rồi ghi, không ghi lại cột nào khác). Điều kiện: Payment đang
        // SUCCESS và số đã hoàn sau khi cộng không vượt số đã thu; không đúng 1 dòng ⇒ ném InvalidOperationException (rollback khi chạy
        // trong transaction của caller). Gọi từng khoản hoàn một (L3b, P6-68)
        Task AddRefundedAmountAsync(Guid paymentId, decimal amount, DateTime nowUtc);

        // Các Payment đã thu của hóa đơn (không track)
        Task<List<Payment>> GetSuccessfulByInvoiceAsync(Guid invoiceId);
        Task CreateIpnLogAsync(PaymentIpnLog log);
    }
}
