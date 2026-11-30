-- =====================================================================================================
-- Phase 6 — gói 6A-7 (P6-68, D7), 30/11/2026. Đặc tả: TADSS-Runtime/spec/PHASE6_PLAN_6A-7_PAYMENT_LEDGER_RACES.md Task 4a.
-- Thêm bookings.cancel_refund_percent: tỷ lệ hoàn (0…100) mà lệnh hủy của khách / nhân viên / link email đã dùng để tạo các khoản hoàn
-- (đúng quote.Percent), ghi cùng câu cập nhật hủy. Lý do: chính sách hủy (cancel_policies) không lưu lịch sử và xóa được, nên sau này
-- không có dữ liệu chứng minh một đơn hủy hoàn 0 % là đúng; bộ kiểm SC6 (SC6-8, SC6-15) đọc cột này thay vì tính lại theo chính sách.
-- Cột chỉ có giá trị ở đơn hủy bằng đường tính hoàn theo chính sách; hủy do hệ thống / Manager / TADSS để NULL. Đơn hủy trước khi có cột: NULL.
--
-- Áp lên: Neon branch `tadss-dev` và DB bản deploy (smashcourt-postgres, 127.0.0.1:15432), tài khoản owner, TRƯỚC khi deploy BE mới
-- (BE mới ghi cột này khi hủy; chưa có cột thì lệnh hủy lỗi). Branch `main` (production) cùng đợt với các script Phase 6 khác.
-- Cách chạy:  psql "<chuỗi kết nối>" -v ON_ERROR_STOP=1 -f phase6_6a7_cancel_refund_percent.sql   (hoặc dán vào SQL Editor)
-- Chạy lại được: ADD COLUMN IF NOT EXISTS; ràng buộc chỉ thêm khi chưa có. Không đổi dữ liệu cũ (mọi dòng cũ NULL, luôn hợp lệ).
-- Kiểm sau khi áp (chỉ đọc): python TADSS-Runtime/tools/database/schema_snapshot.py --target tadss-dev ⇒ "đã áp đủ"
-- Sau khi áp: bản dump TADSS-Runtime/docs/database/schema_smashcourt.sql trong repo đã cập nhật sẵn đúng nội dung này.
-- Rollback (chỉ khi BE bản trước gói này đang chạy; bản mới cần cột):
--   ALTER TABLE public.bookings DROP CONSTRAINT IF EXISTS chk_bookings_cancel_refund_percent;
--   ALTER TABLE public.bookings DROP COLUMN IF EXISTS cancel_refund_percent;
-- =====================================================================================================

BEGIN;

ALTER TABLE public.bookings ADD COLUMN IF NOT EXISTS cancel_refund_percent numeric(5,2);

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conname = 'chk_bookings_cancel_refund_percent' AND conrelid = 'public.bookings'::regclass
    ) THEN
        ALTER TABLE public.bookings ADD CONSTRAINT chk_bookings_cancel_refund_percent CHECK (
            cancel_refund_percent IS NULL
            OR (cancel_refund_percent >= 0 AND cancel_refund_percent <= 100
                AND status IN ('CANCELLED', 'CANCELLED_PENDING_REFUND', 'CANCELLED_REFUNDED')));
    END IF;
END $$;

COMMIT;
