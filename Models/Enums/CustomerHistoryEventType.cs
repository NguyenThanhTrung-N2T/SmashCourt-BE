namespace SmashCourt_BE.Models.Enums
{
    /// <summary>
    /// Loại sự kiện có ngày trong lịch sử khách gửi TADSS; mỗi loại ứng với một bộ đếm của lịch sử. Chỉ dùng trong BE, không lưu DB.
    /// </summary>
    public enum CustomerHistoryEventType
    {
        COMPLETED,       // Lúc kết thúc chơi
        NO_SHOW,         // Lúc kết thúc giờ chơi đã đặt
        LATE_CANCELLED,  // Lúc hủy; khách đã trả tiền mà không được hoàn đủ
        CANCELLED,       // Lúc hủy; khách chưa trả tiền hoặc được hoàn đủ
        PAYMENT_EXPIRED  // Lúc hủy do hết hạn thanh toán
    }
}
