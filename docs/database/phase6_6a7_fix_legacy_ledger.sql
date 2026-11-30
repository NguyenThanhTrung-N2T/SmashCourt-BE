-- =====================================================================================================
-- Phase 6 — gói 6A-7 (P6-68, Task 12), 30/11/2026. SỬA DỮ LIỆU (không đổi schema). Đặc tả: TADSS-Runtime/spec/PHASE6_PLAN_6A-7_PAYMENT_LEDGER_RACES.md
-- (mục Kết quả) và PHASE6_DESIGN_SPEC.md Mục 6.6.
-- Lượt kiểm SC6 toàn lịch sử ngày 30/11 trên `tadss-dev` / DB bản deploy bắt 10 đơn dữ liệu Đồ án 1 lệch sổ thu / hoàn; người dùng chọn
-- sửa sổ cho đúng, KHÔNG nới luật:
--   * SC6-8, 9 đơn BK-20260422-000002…000010: Payment VNPay SUCCESS rồi job Đồ án 1 hủy PAYMENT_EXPIRED mà không có khoản hoàn
--     ⇒ như PaymentResultService xử lý tiền về sau khi hủy: khoản hoàn 100 % PENDING đúng số đã thu, đơn CANCELLED → CANCELLED_PENDING_REFUND
--     (giữ cancel_reason). Các khoản này hiện ở hàng "Chờ hoàn tiền" của chi nhánh.
--   * SC6-7, đơn BK-20260526-000011: nhân viên hủy, Payment duy nhất còn PENDING nhưng hóa đơn ghi PAID
--     ⇒ như lệnh hủy hiện tại: Payment PENDING → FAILED, hóa đơn theo số thực thu (0 đ) là UNPAID.
--   * Không sửa: BK-20260423-000013, BK-20260423-000016, BK-20260504-000062 (khách / nhân viên hủy trước khi có cột
--     cancel_refund_percent, có khoản thu không khoản hoàn) ⇒ SC6 xếp "không kết luận được" (D7), không có dữ liệu chứng minh tỷ lệ hoàn.
--
-- Đã áp (30/11/2026): Neon `tadss-dev`, DB bản deploy (smashcourt-postgres). CHƯA áp: Neon `main` (áp khi đưa Phase 6 lên main, Mục 6.6).
-- Điều kiện: đã áp phase6_deposit.sql (cột cancel_reason). Thứ tự với phase6_6a7_cancel_refund_percent.sql không quan trọng.
-- Cách chạy:  psql "<chuỗi kết nối>" -v ON_ERROR_STOP=1 -f phase6_6a7_fix_legacy_ledger.sql   (hoặc dán vào SQL Editor)
-- An toàn khi chạy lại / chạy trên DB không có các đơn này: mỗi đơn một transaction, mọi câu có điều kiện trạng thái hiện tại,
-- nên chạy lần hai (hoặc trên đơn đã khác trạng thái) ra INSERT 0 0 / UPDATE 0, không ghi gì. Chỉ chạm đúng các mã đơn ở trên.
-- Kiểm sau khi áp: lượt kiểm SC6 staging toàn lịch sử bằng role chỉ đọc (Mục 6.6) ⇒ 0 vi phạm; 3 đơn không kết luận được nêu trên là dự kiến.
-- Rollback: không có tự động. Muốn trả lại thì xóa các khoản hoàn PENDING vừa tạo (refund_percent 100, tạo lúc áp) và đưa 9 đơn về CANCELLED;
--   hóa đơn BK-20260526-000011 về PAID, Payment về PENDING. Chỉ làm khi chưa có nhân viên xác nhận hoàn khoản nào.
-- =====================================================================================================

\set ON_ERROR_STOP on

-- ── SC6-8: 9 đơn đã thu mà không có khoản hoàn ─────────────────────────────────────────────────────────

BEGIN;
INSERT INTO refunds (id, payment_id, amount, refund_percent, status, created_at)
SELECT gen_random_uuid(), p.id, p.amount, 100, 'PENDING', now()
FROM bookings b JOIN invoices i ON i.booking_id = b.id JOIN payments p ON p.invoice_id = i.id
WHERE b.booking_code = 'BK-20260422-000002' AND b.status = 'CANCELLED' AND b.cancel_reason = 'PAYMENT_EXPIRED'
  AND p.status = 'SUCCESS' AND p.refunded_amount = 0 AND NOT EXISTS (SELECT 1 FROM refunds r WHERE r.payment_id = p.id);
UPDATE bookings b SET status = 'CANCELLED_PENDING_REFUND', updated_at = now()
WHERE b.booking_code = 'BK-20260422-000002' AND b.status = 'CANCELLED'
  AND EXISTS (SELECT 1 FROM invoices i JOIN payments p ON p.invoice_id = i.id JOIN refunds r ON r.payment_id = p.id
              WHERE i.booking_id = b.id AND r.status = 'PENDING');
COMMIT;

BEGIN;
INSERT INTO refunds (id, payment_id, amount, refund_percent, status, created_at)
SELECT gen_random_uuid(), p.id, p.amount, 100, 'PENDING', now()
FROM bookings b JOIN invoices i ON i.booking_id = b.id JOIN payments p ON p.invoice_id = i.id
WHERE b.booking_code = 'BK-20260422-000003' AND b.status = 'CANCELLED' AND b.cancel_reason = 'PAYMENT_EXPIRED'
  AND p.status = 'SUCCESS' AND p.refunded_amount = 0 AND NOT EXISTS (SELECT 1 FROM refunds r WHERE r.payment_id = p.id);
UPDATE bookings b SET status = 'CANCELLED_PENDING_REFUND', updated_at = now()
WHERE b.booking_code = 'BK-20260422-000003' AND b.status = 'CANCELLED'
  AND EXISTS (SELECT 1 FROM invoices i JOIN payments p ON p.invoice_id = i.id JOIN refunds r ON r.payment_id = p.id
              WHERE i.booking_id = b.id AND r.status = 'PENDING');
COMMIT;

BEGIN;
INSERT INTO refunds (id, payment_id, amount, refund_percent, status, created_at)
SELECT gen_random_uuid(), p.id, p.amount, 100, 'PENDING', now()
FROM bookings b JOIN invoices i ON i.booking_id = b.id JOIN payments p ON p.invoice_id = i.id
WHERE b.booking_code = 'BK-20260422-000004' AND b.status = 'CANCELLED' AND b.cancel_reason = 'PAYMENT_EXPIRED'
  AND p.status = 'SUCCESS' AND p.refunded_amount = 0 AND NOT EXISTS (SELECT 1 FROM refunds r WHERE r.payment_id = p.id);
UPDATE bookings b SET status = 'CANCELLED_PENDING_REFUND', updated_at = now()
WHERE b.booking_code = 'BK-20260422-000004' AND b.status = 'CANCELLED'
  AND EXISTS (SELECT 1 FROM invoices i JOIN payments p ON p.invoice_id = i.id JOIN refunds r ON r.payment_id = p.id
              WHERE i.booking_id = b.id AND r.status = 'PENDING');
COMMIT;

BEGIN;
INSERT INTO refunds (id, payment_id, amount, refund_percent, status, created_at)
SELECT gen_random_uuid(), p.id, p.amount, 100, 'PENDING', now()
FROM bookings b JOIN invoices i ON i.booking_id = b.id JOIN payments p ON p.invoice_id = i.id
WHERE b.booking_code = 'BK-20260422-000005' AND b.status = 'CANCELLED' AND b.cancel_reason = 'PAYMENT_EXPIRED'
  AND p.status = 'SUCCESS' AND p.refunded_amount = 0 AND NOT EXISTS (SELECT 1 FROM refunds r WHERE r.payment_id = p.id);
UPDATE bookings b SET status = 'CANCELLED_PENDING_REFUND', updated_at = now()
WHERE b.booking_code = 'BK-20260422-000005' AND b.status = 'CANCELLED'
  AND EXISTS (SELECT 1 FROM invoices i JOIN payments p ON p.invoice_id = i.id JOIN refunds r ON r.payment_id = p.id
              WHERE i.booking_id = b.id AND r.status = 'PENDING');
COMMIT;

BEGIN;
INSERT INTO refunds (id, payment_id, amount, refund_percent, status, created_at)
SELECT gen_random_uuid(), p.id, p.amount, 100, 'PENDING', now()
FROM bookings b JOIN invoices i ON i.booking_id = b.id JOIN payments p ON p.invoice_id = i.id
WHERE b.booking_code = 'BK-20260422-000006' AND b.status = 'CANCELLED' AND b.cancel_reason = 'PAYMENT_EXPIRED'
  AND p.status = 'SUCCESS' AND p.refunded_amount = 0 AND NOT EXISTS (SELECT 1 FROM refunds r WHERE r.payment_id = p.id);
UPDATE bookings b SET status = 'CANCELLED_PENDING_REFUND', updated_at = now()
WHERE b.booking_code = 'BK-20260422-000006' AND b.status = 'CANCELLED'
  AND EXISTS (SELECT 1 FROM invoices i JOIN payments p ON p.invoice_id = i.id JOIN refunds r ON r.payment_id = p.id
              WHERE i.booking_id = b.id AND r.status = 'PENDING');
COMMIT;

BEGIN;
INSERT INTO refunds (id, payment_id, amount, refund_percent, status, created_at)
SELECT gen_random_uuid(), p.id, p.amount, 100, 'PENDING', now()
FROM bookings b JOIN invoices i ON i.booking_id = b.id JOIN payments p ON p.invoice_id = i.id
WHERE b.booking_code = 'BK-20260422-000007' AND b.status = 'CANCELLED' AND b.cancel_reason = 'PAYMENT_EXPIRED'
  AND p.status = 'SUCCESS' AND p.refunded_amount = 0 AND NOT EXISTS (SELECT 1 FROM refunds r WHERE r.payment_id = p.id);
UPDATE bookings b SET status = 'CANCELLED_PENDING_REFUND', updated_at = now()
WHERE b.booking_code = 'BK-20260422-000007' AND b.status = 'CANCELLED'
  AND EXISTS (SELECT 1 FROM invoices i JOIN payments p ON p.invoice_id = i.id JOIN refunds r ON r.payment_id = p.id
              WHERE i.booking_id = b.id AND r.status = 'PENDING');
COMMIT;

BEGIN;
INSERT INTO refunds (id, payment_id, amount, refund_percent, status, created_at)
SELECT gen_random_uuid(), p.id, p.amount, 100, 'PENDING', now()
FROM bookings b JOIN invoices i ON i.booking_id = b.id JOIN payments p ON p.invoice_id = i.id
WHERE b.booking_code = 'BK-20260422-000008' AND b.status = 'CANCELLED' AND b.cancel_reason = 'PAYMENT_EXPIRED'
  AND p.status = 'SUCCESS' AND p.refunded_amount = 0 AND NOT EXISTS (SELECT 1 FROM refunds r WHERE r.payment_id = p.id);
UPDATE bookings b SET status = 'CANCELLED_PENDING_REFUND', updated_at = now()
WHERE b.booking_code = 'BK-20260422-000008' AND b.status = 'CANCELLED'
  AND EXISTS (SELECT 1 FROM invoices i JOIN payments p ON p.invoice_id = i.id JOIN refunds r ON r.payment_id = p.id
              WHERE i.booking_id = b.id AND r.status = 'PENDING');
COMMIT;

BEGIN;
INSERT INTO refunds (id, payment_id, amount, refund_percent, status, created_at)
SELECT gen_random_uuid(), p.id, p.amount, 100, 'PENDING', now()
FROM bookings b JOIN invoices i ON i.booking_id = b.id JOIN payments p ON p.invoice_id = i.id
WHERE b.booking_code = 'BK-20260422-000009' AND b.status = 'CANCELLED' AND b.cancel_reason = 'PAYMENT_EXPIRED'
  AND p.status = 'SUCCESS' AND p.refunded_amount = 0 AND NOT EXISTS (SELECT 1 FROM refunds r WHERE r.payment_id = p.id);
UPDATE bookings b SET status = 'CANCELLED_PENDING_REFUND', updated_at = now()
WHERE b.booking_code = 'BK-20260422-000009' AND b.status = 'CANCELLED'
  AND EXISTS (SELECT 1 FROM invoices i JOIN payments p ON p.invoice_id = i.id JOIN refunds r ON r.payment_id = p.id
              WHERE i.booking_id = b.id AND r.status = 'PENDING');
COMMIT;

BEGIN;
INSERT INTO refunds (id, payment_id, amount, refund_percent, status, created_at)
SELECT gen_random_uuid(), p.id, p.amount, 100, 'PENDING', now()
FROM bookings b JOIN invoices i ON i.booking_id = b.id JOIN payments p ON p.invoice_id = i.id
WHERE b.booking_code = 'BK-20260422-000010' AND b.status = 'CANCELLED' AND b.cancel_reason = 'PAYMENT_EXPIRED'
  AND p.status = 'SUCCESS' AND p.refunded_amount = 0 AND NOT EXISTS (SELECT 1 FROM refunds r WHERE r.payment_id = p.id);
UPDATE bookings b SET status = 'CANCELLED_PENDING_REFUND', updated_at = now()
WHERE b.booking_code = 'BK-20260422-000010' AND b.status = 'CANCELLED'
  AND EXISTS (SELECT 1 FROM invoices i JOIN payments p ON p.invoice_id = i.id JOIN refunds r ON r.payment_id = p.id
              WHERE i.booking_id = b.id AND r.status = 'PENDING');
COMMIT;

-- ── SC6-7: hóa đơn ghi PAID mà chưa thu đồng nào ──────────────────────────────────────────────────────

BEGIN;
UPDATE payments p SET status = 'FAILED', updated_at = now()
FROM invoices i JOIN bookings b ON b.id = i.booking_id
WHERE p.invoice_id = i.id AND b.booking_code = 'BK-20260526-000011' AND b.status = 'CANCELLED' AND p.status = 'PENDING';
UPDATE invoices i SET payment_status = 'UNPAID', updated_at = now()
FROM bookings b
WHERE b.id = i.booking_id AND b.booking_code = 'BK-20260526-000011' AND i.payment_status = 'PAID'
  AND NOT EXISTS (SELECT 1 FROM payments p WHERE p.invoice_id = i.id AND p.status = 'SUCCESS');
COMMIT;
