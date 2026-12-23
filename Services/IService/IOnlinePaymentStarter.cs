using SmashCourt_BE.Models.Entities;
using SmashCourt_BE.Models.Enums;

namespace SmashCourt_BE.Services.IService
{
    public interface IOnlinePaymentStarter
    {
        // Tạo link qua cổng của phương thức (hết hạn đúng linkExpiresAtUtc) và ghi Payment PENDING cho hóa đơn; trả URL thanh toán.
        // Chạy trong transaction của caller: cổng lỗi thì không có gì được ghi
        Task<string> StartAsync(
            Guid invoiceId, string reference, decimal amount, string orderInfo, PaymentTxMethod method, DateTime nowUtc,
            DateTime linkExpiresAtUtc);

        // Dựng lại link của giao dịch đang chờ (cùng mã giao dịch, số tiền, lúc tạo) để khách không có hai giao dịch cùng trả được; không ghi DB
        string Reopen(Payment pending, string reference, string orderInfo, DateTime linkExpiresAtUtc);
    }
}
