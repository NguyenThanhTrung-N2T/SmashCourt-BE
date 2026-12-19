namespace SmashCourt_BE.DTOs.Booking
{
    public class BookingDto
    {
        public Guid Id { get; set; }
        public string BookingCode { get; set; } = null!;
        public string? InvoiceCode { get; set; }
        public Guid BranchId { get; set; }
        public string BranchName { get; set; } = null!;
        public Guid? CustomerId { get; set; }
        public string? CustomerName { get; set; }
        public string? CustomerPhone { get; set; }
        public string? GuestName { get; set; }
        public string? GuestPhone { get; set; }
        public string? GuestEmail { get; set; }
        public DateTime BookingDate { get; set; }
        public string Status { get; set; } = null!;
        public string Source { get; set; } = null!;
        public string? Note { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }

        // Invoice info
        public decimal CourtFee { get; set; }
        public decimal ServiceFee { get; set; }
        public decimal LoyaltyDiscountAmount { get; set; }
        public decimal PromotionDiscountAmount { get; set; }
        public decimal FinalTotal { get; set; }
        public string PaymentStatus { get; set; } = null!;
        public DateTime? ExpiresAt { get; set; }

        // Cọc: null khi đơn đang chờ duyệt, đơn tại quầy và đơn online cũ chưa áp dụng cọc
        public decimal? DepositRate { get; set; }
        public decimal? DepositAmount { get; set; }
        public decimal? RemainingAmount { get; set; }
        public string? DepositSource { get; set; }
        public DateTime? ApprovalExpiresAt { get; set; }
        // Câu giải thích vì sao cọc cao hơn mức thường, soạn lúc đặt và giữ cả khi đơn bị hủy; null khi cọc không bị nâng theo rủi ro
        public string? DepositExplanation { get; set; }
        // Lý do cần duyệt: chỉ endpoint của nhân viên; endpoint của khách luôn null
        public string? ApprovalReasonCode { get; set; }
        public List<string>? ApprovalReasons { get; set; }
        public string? CancelReason { get; set; }
        // Ai hủy: CUSTOMER (trong app), LINK (link email), STAFF (nhân viên hủy hoặc Manager từ chối), SYSTEM (job, TADSS từ chối); null khi chưa hủy
        public string? CancelSource { get; set; }
        // Tên nhân viên đã hủy hoặc từ chối (cột cancelled_by): chỉ endpoint của nhân viên; khách, link, job không ghi người hủy nên luôn null
        public string? CancelledByName { get; set; }
        // Thời điểm hủy (cột cancelled_at, UTC; JSON trả giờ VN như các trường giờ khác): khách và nhân viên đều thấy; null khi chưa hủy
        public DateTime? CancelledAt { get; set; }

        // Courts
        public List<BookingCourtDto> Courts { get; set; } = [];

        // Services
        public List<BookingServiceDto> Services { get; set; } = [];

        //Refund
        public decimal? RefundAmount { get; set; }
        // Tổng các khoản hoàn đang chờ nhân viên xác nhận (Refund PENDING): số tiền mặt nhân viên cần đưa khách; 0 khi không còn khoản chờ, null khi đơn chưa có hóa đơn / Payment.
        // RefundAmount ở trên là tổng mọi khoản hoàn (kể cả đã hoàn xong)
        public decimal? PendingRefundAmount { get; set; }
    }

    public class BookingCourtDto
    {
        public Guid CourtId { get; set; }
        public string CourtName { get; set; } = null!;
        public TimeSpan StartTime { get; set; }
        public TimeSpan EndTime { get; set; }
        public List<BookingPriceItemDto> PriceItems { get; set; } = [];
    }

    public class BookingPriceItemDto
    {
        public TimeSpan StartTime { get; set; }
        public TimeSpan EndTime { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal Hours { get; set; }
        public decimal SubTotal { get; set; }
    }

    public class BookingServiceDto
    {
        public Guid Id { get; set; }
        public Guid ServiceId { get; set; }
        public string ServiceName { get; set; } = null!;
        public string Unit { get; set; } = null!;
        public decimal UnitPrice { get; set; }
        public int Quantity { get; set; }
        public decimal Total { get; set; }
    }

}
