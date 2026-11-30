-- ============================================================================
-- EMUA - REVIEW PHASE 2: ROLLBACK SCRIPT (POSTGRESQL / SUPABASE)
-- CHÚ Ý: Rollback binhluan về 255 ký tự sẽ cắt bớt nội dung > 255 ký tự nếu có.
--        Xóa bảng hinhanhdanhgia chỉ xóa metadata DB; cần dọn prefix reviews/ trên
--        Supabase Storage riêng nếu rollback hoàn toàn.
-- ============================================================================

BEGIN;

DROP TABLE IF EXISTS public.hinhanhdanhgia;

ALTER TABLE public.danhgiasanpham
    DROP CONSTRAINT IF EXISTS "FK_DanhGia_ChiTietDonHang";

DROP INDEX IF EXISTS public."UQ_DanhGia_OrderDetail";
DROP INDEX IF EXISTS public."IX_danhgiasanpham_manguoidung";

ALTER TABLE public.danhgiasanpham
    DROP COLUMN IF EXISTS machitietdonhang,
    DROP COLUMN IF EXISTS ngaychinhsua;

-- Cắt an toàn nếu đã có bình luận > 255 ký tự trước khi thu hẹp cột
UPDATE public.danhgiasanpham
SET binhluan = LEFT(binhluan, 255)
WHERE LENGTH(binhluan) > 255;

ALTER TABLE public.danhgiasanpham
    ALTER COLUMN binhluan TYPE character varying(255);

-- Chỉ khôi phục UQ_DanhGia_User_Product nếu chưa có bản ghi trùng (manguoidung, masanpham)
-- CREATE UNIQUE INDEX IF NOT EXISTS "UQ_DanhGia_User_Product"
--     ON public.danhgiasanpham (manguoidung, masanpham)
--     WHERE manguoidung IS NOT NULL AND masanpham IS NOT NULL;

ALTER TABLE public.donhang
    DROP COLUMN IF EXISTS ngayhoanthanh;

COMMIT;
