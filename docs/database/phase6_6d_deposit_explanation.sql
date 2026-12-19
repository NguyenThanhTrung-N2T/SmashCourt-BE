-- =====================================================================================================
-- Phase 6 — Epic 6D, giải thích mức cọc cho khách. Đặc tả: TADSS-Runtime/spec/PHASE6_PLAN_6D-C_RISK_STRATEGY.md Mục 3.6, task T27.
-- Thêm bookings.deposit_explanation: câu tiếng Việt BE soạn từ riskAssessment của TADSS khi cọc bị nâng theo rủi ro của khách
-- (ví dụ "Cọc 80 % (mức thường 50 %) vì bạn có 1 lần không đến hoặc hủy sát giờ, gần nhất ngày 03/11/2026. ..."), ghi cùng transaction ghi quyết định cọc.
-- Câu lưu cố định lúc đặt (ngày tuyệt đối, không "cách đây N ngày"); đơn không bị nâng cọc, đơn tại quầy, đơn cũ: NULL.
--
-- Áp lên: Neon branch `tadss-dev` và DB bản deploy (smashcourt-postgres, 127.0.0.1:15432), tài khoản owner, TRƯỚC khi deploy BE mới:
-- entity BE mới có cột này, chưa có cột thì mọi truy vấn đọc `bookings` lỗi (không chỉ đơn bị nâng cọc). BE bản trước chạy được với cột
-- thừa (cho phép NULL) nên quay về an toàn. Branch `main` (production) cùng đợt với các script Phase 6 khác.
-- Cách chạy:  psql "<chuỗi kết nối>" -v ON_ERROR_STOP=1 -f phase6_6d_deposit_explanation.sql   (hoặc dán vào SQL Editor)
-- Chạy lại được: ADD COLUMN IF NOT EXISTS; COMMENT ghi đè cùng nội dung. Không đổi dữ liệu cũ (mọi dòng cũ NULL, luôn hợp lệ).
-- Kiểm sau khi áp (chỉ đọc): python TADSS-Runtime/tools/database/schema_snapshot.py --target tadss-dev
-- Sau khi áp: bản dump TADSS-Runtime/docs/database/schema_smashcourt.sql trong repo đã cập nhật sẵn đúng nội dung này.
-- Rollback (chỉ khi BE bản trước gói này đang chạy; bản mới cần cột):
--   ALTER TABLE public.bookings DROP COLUMN IF EXISTS deposit_explanation;
-- =====================================================================================================

BEGIN;

ALTER TABLE public.bookings ADD COLUMN IF NOT EXISTS deposit_explanation text;

COMMENT ON COLUMN public.bookings.deposit_explanation IS
    'Câu giải thích vì sao cọc cao hơn mức thường (BE soạn từ riskAssessment lúc đặt sân); NULL khi cọc không bị nâng theo rủi ro';

COMMIT;
