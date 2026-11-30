using System;
using System.Collections.Generic;
using EMua.Models.Database;
using EMua.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace EMua.Data;

public partial class EMuaDbContext : DbContext
{
    public EMuaDbContext()
    {
    }

    public EMuaDbContext(DbContextOptions<EMuaDbContext> options)
        : base(options)
    {
    }

    public virtual DbSet<BaoCao> BaoCaos { get; set; }
    public virtual DbSet<BienTheSanPham> BienTheSanPhams { get; set; }
    public virtual DbSet<ChiTietDonHang> ChiTietDonHangs { get; set; }
    public virtual DbSet<ChiTietGioHang> ChiTietGioHangs { get; set; }
    public virtual DbSet<CuocHoiThoaiAi> CuocHoiThoaiAis { get; set; }
    public virtual DbSet<DanhGiaSanPham> DanhGiaSanPhams { get; set; }
    public virtual DbSet<HinhAnhDanhGia> HinhAnhDanhGias { get; set; }
    public virtual DbSet<LichSuKiemDuyetDanhGia> LichSuKiemDuyetDanhGias { get; set; }
    public virtual DbSet<DanhMucSanPham> DanhMucSanPhams { get; set; }
    public virtual DbSet<DonHang> DonHangs { get; set; }
    public virtual DbSet<HoaDon> HoaDons { get; set; }
    public virtual DbSet<KhuyenMai> KhuyenMais { get; set; }
    public virtual DbSet<LichSuVanChuyen> LichSuVanChuyens { get; set; }
    public virtual DbSet<NguoiDung> NguoiDungs { get; set; }
    public virtual DbSet<EmailVerification> EmailVerifications { get; set; } = null!;
    public virtual DbSet<PhanQuyen> PhanQuyens { get; set; }
    public virtual DbSet<SanPham> SanPhams { get; set; }
    public virtual DbSet<SanPhamHinhAnh> SanPhamHinhAnhs { get; set; }
    public virtual DbSet<ThanhToan> ThanhToans { get; set; }
    public virtual DbSet<ThuongHieu> ThuongHieus { get; set; }
    public virtual DbSet<TinNhanAi> TinNhanAis { get; set; }
    public virtual DbSet<TuCam> TuCams { get; set; }
    public virtual DbSet<YeuThich> YeuThiches { get; set; }
    public virtual DbSet<PhieuNhapHang> PhieuNhapHangs { get; set; }
    public virtual DbSet<ChiTietPhieuNhapHang> ChiTietPhieuNhapHangs { get; set; }
    public virtual DbSet<ChiTietHoaDon> ChiTietHoaDons { get; set; }
    public virtual DbSet<NhaCungCap> NhaCungCaps { get; set; }
    public virtual DbSet<BaoGiaNhapHang> BaoGiaNhapHangs { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<BaoCao>(entity =>
        {
            entity.HasKey(e => e.MaBaoCao)
                .HasName("PK__BaoCao__25A9188CF7650BAA");
        });

        modelBuilder.Entity<BienTheSanPham>(entity =>
        {
            entity.HasKey(e => e.MaBienThe)
                .HasName("PK__BienTheS__3987CEF598B5B7D6");

            entity.Property(e => e.TrangThai)
                .HasDefaultValue("Còn hàng");

            entity.HasOne(d => d.MaSanPhamNavigation)
                .WithMany(p => p.BienTheSanPhams)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_BienTheSanPham_SanPham");
        });

        modelBuilder.Entity<ChiTietDonHang>(entity =>
        {
            entity.HasKey(e => e.MaChiTietDonHang)
                .HasName("PK__ChiTietD__835ED13B4D53BB16");

            entity.HasOne(d => d.MaBienTheNavigation)
                .WithMany(p => p.ChiTietDonHangs)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_ChiTietDonHang_BienThe");

            entity.HasOne(d => d.MaDonHangNavigation)
                .WithMany(p => p.ChiTietDonHangs)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_CTDH_DonHang");
        });

        modelBuilder.Entity<ChiTietGioHang>(entity =>
        {
            entity.HasKey(e => e.MaChiTietGioHang)
                .HasName("PK__ChiTietG__BBF4749877F09C5C");

            entity.Property(e => e.NgayThem)
                .HasDefaultValueSql("CURRENT_TIMESTAMP");

            entity.Property(e => e.SoLuong)
                .HasDefaultValue(1);

            entity.HasOne(d => d.MaBienTheNavigation)
                .WithMany(p => p.ChiTietGioHangs)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_ChiTietGioHang_BienThe");

            entity.HasOne(d => d.MaNguoiDungNavigation)
                .WithMany(p => p.ChiTietGioHangs)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_ChiTietGioHang_NguoiDung");
        });

        modelBuilder.Entity<CuocHoiThoaiAi>(entity =>
        {
            entity.HasKey(e => e.MaCuocHoiThoai)
                .HasName("PK__CuocHoiT__3707D875B03839C0");

            entity.Property(e => e.NgayTao)
                .HasDefaultValueSql("CURRENT_TIMESTAMP");

            entity.HasOne(d => d.MaNguoiDungNavigation)
                .WithMany(p => p.CuocHoiThoaiAis)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_CuocHoiThoaiAI_NguoiDung");
        });

        modelBuilder.Entity<DanhGiaSanPham>(entity =>
        {
            entity.HasKey(e => e.MaDanhGia)
                .HasName("PK__DanhGiaS__AA9515BFCBF70C5B");

            entity.HasIndex(
                    e => e.MaChiTietDonHang,
                    "UQ_DanhGia_OrderDetail")
                .IsUnique()
                .HasFilter("machitietdonhang IS NOT NULL");

            entity.Property(e => e.BinhLuan)
                .HasMaxLength(1000);

            entity.Property(e => e.NgayDanhGia)
                .HasDefaultValueSql("CURRENT_TIMESTAMP");

            entity.Property(e => e.NgayChinhSua)
                .HasColumnType("timestamp without time zone");

            entity.Property(e => e.TrangThai)
                .HasDefaultValue(true);

            entity.HasOne(d => d.MaChiTietDonHangNavigation)
                .WithMany(p => p.DanhGiaSanPhams)
                .HasForeignKey(d => d.MaChiTietDonHang)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("FK_DanhGia_ChiTietDonHang");

            entity.HasOne(d => d.MaDonHangNavigation)
                .WithMany(p => p.DanhGiaSanPhams)
                .HasConstraintName("FK_DanhGia_DonHang");

            entity.HasOne(d => d.MaNguoiDungNavigation)
                .WithMany(p => p.DanhGiaSanPhams)
                .HasConstraintName("FK_DG_NguoiDung");

            entity.HasOne(d => d.MaSanPhamNavigation)
                .WithMany(p => p.DanhGiaSanPhams)
                .HasConstraintName("FK_DG_SanPham");
        });

        modelBuilder.Entity<DanhMucSanPham>(entity =>
        {
            entity.HasKey(e => e.MaDanhMuc)
                .HasName("PK__DanhMucS__B37508871346CE70");
        });

        modelBuilder.Entity<DonHang>(entity =>
        {
            entity.HasKey(e => e.MaDonHang)
                .HasName("PK__DonHang__129584AD88A83EF4");

            entity.Property(e => e.TrangThaiDonHang)
                .HasDefaultValue("Chờ xử lý");
            entity.HasIndex(e => new { e.MaNguoiDung, e.YeuCauDatHang })
                .HasDatabaseName("IX_donhang_checkoutrequest")
                .IsUnique().HasFilter("yeucaudathang IS NOT NULL");


            entity.HasOne(d => d.MaKhuyenMaiNavigation)
                .WithMany(p => p.DonHangs)
                .HasConstraintName("FK_DonHang_KhuyenMai");

            entity.HasOne(d => d.MaNguoiDungNavigation)
                .WithMany(p => p.DonHangs)
                .HasConstraintName("FK_DonHang_NguoiDung");
        });

        modelBuilder.Entity<HoaDon>(entity =>
        {
            entity.HasKey(e => e.MaHoaDon)
                .HasName("PK__HoaDon__835ED13BE1E4A10D");

            entity.Property(e => e.NgayLapHoaDon)
                .HasDefaultValueSql("CURRENT_TIMESTAMP");

            entity.Property(e => e.TrangThaiHoaDon)
                .HasDefaultValue("Đã lập");

            entity.HasOne(d => d.MaDonHangNavigation)
                .WithOne(p => p.HoaDon)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_HoaDon_DonHang");

            entity.HasOne(d => d.MaNguoiLapNavigation)
                .WithMany(p => p.HoaDons)
                .HasForeignKey(d => d.MaNguoiLap)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ChiTietHoaDon>(entity =>
        {
            entity.HasKey(e => e.MaChiTietHoaDon);

            entity.HasOne(d => d.MaHoaDonNavigation)
                .WithMany(p => p.ChiTietHoaDons)
                .HasForeignKey(d => d.MaHoaDon)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<KhuyenMai>(entity =>
        {
            entity.HasKey(e => e.MaKhuyenMai)
                .HasName("PK__KhuyenMa__6F56B3BD8771E9E5");

            entity.Property(e => e.TrangThai)
                .HasDefaultValue(true);
        });

        modelBuilder.Entity<LichSuVanChuyen>(entity =>
        {
            entity.HasKey(e => e.MaLichSu)
                .HasName("PK__LichSuVa__C443222A60038AB5");

            entity.Property(e => e.ThoiGian)
                .HasDefaultValueSql("CURRENT_TIMESTAMP");

            entity.HasOne(d => d.MaDonHangNavigation)
                .WithMany(p => p.LichSuVanChuyens)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_LichSuVanChuyen_DonHang");
        });

        modelBuilder.Entity<NguoiDung>(entity =>
        {
            entity.HasKey(e => e.MaNguoiDung)
                .HasName("PK__NguoiDun__C539D76221D1D8FC");

            entity.HasIndex(e => e.Email, "UQ_NguoiDung_Email")
                .IsUnique()
                .HasFilter("email IS NOT NULL");

            entity.HasIndex(
                    e => e.TenDangNhap,
                    "UQ_NguoiDung_TenDangNhap")
                .IsUnique()
                .HasFilter("tendangnhap IS NOT NULL");

            entity.Property(e => e.MaQuyen)
                .HasDefaultValue(3);

            entity.Property(e => e.NgayTao)
                .HasDefaultValueSql("CURRENT_TIMESTAMP");

            entity.Property(e => e.TrangThai)
                .HasDefaultValue(true);

            entity.HasOne(d => d.MaQuyenNavigation)
                .WithMany(p => p.NguoiDungs)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_NguoiDung_PhanQuyen");
        });

        modelBuilder.Entity<PhanQuyen>(entity =>
        {
            entity.HasKey(e => e.MaQuyen)
                .HasName("PK__PhanQuye__1D4B7ED47D31A58F");
        });

        modelBuilder.Entity<SanPham>(entity =>
        {
            entity.HasKey(e => e.MaSanPham)
                .HasName("PK__SanPham__FAC7442D8E7CBCF5");

            entity.Property(e => e.TrangThaiSanPham)
                .HasDefaultValue("Còn hàng");

            entity.HasOne(d => d.MaDanhMucNavigation)
                .WithMany(p => p.SanPhams)
                .HasConstraintName("FK_SanPham_DanhMuc");

            entity.HasOne(d => d.MaThuongHieuNavigation)
                .WithMany(p => p.SanPhams)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_SanPham_ThuongHieu");
        });

        modelBuilder.Entity<SanPhamHinhAnh>(entity =>
        {
            entity.HasKey(e => e.MaAnh)
                .HasName("PK__SanPhamH__356240DF6D083CA7");

            entity.Property(e => e.ThuTu)
                .HasDefaultValue(1);

            entity.HasOne(d => d.MaSanPhamNavigation)
                .WithMany(p => p.SanPhamHinhAnhs)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_SanPhamHinhAnh_SanPham");
        });

        modelBuilder.Entity<ThanhToan>(entity =>
        {
            entity.HasKey(e => e.MaThanhToan)
                .HasName("PK__ThanhToa__D4B25844E085DA97");

            entity.Property(e => e.NgayTao)
                .HasDefaultValueSql("CURRENT_TIMESTAMP");

            entity.Property(e => e.TrangThai)
                .HasDefaultValue("Chờ thanh toán");

            entity.HasOne(d => d.MaDonHangNavigation)
                .WithMany(p => p.ThanhToans)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_ThanhToan_DonHang");
        });

        modelBuilder.Entity<ThuongHieu>(entity =>
        {
            entity.HasKey(e => e.MaThuongHieu)
                .HasName("PK__ThuongHi__A3733E2C0EF3AC57");

            entity.Property(e => e.TrangThai)
                .HasDefaultValue(true);
        });

        modelBuilder.Entity<TinNhanAi>(entity =>
        {
            entity.HasKey(e => e.MaTinNhan)
                .HasName("PK__TinNhanA__E5B3062ACADFFD71");

            entity.Property(e => e.NgayGui)
                .HasDefaultValueSql("CURRENT_TIMESTAMP");

            entity.HasOne(d => d.MaCuocHoiThoaiNavigation)
                .WithMany(p => p.TinNhanAis)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_TinNhanAI_CuocHoiThoai");
        });

        modelBuilder.Entity<TuCam>(entity =>
        {
            entity.HasKey(e => e.MaTuCam)
                .HasName("PK__TuCam__B89513110632111A");

            entity.Property(e => e.NgayTao)
                .HasDefaultValueSql("CURRENT_TIMESTAMP");

            entity.Property(e => e.TrangThai)
                .HasDefaultValue(true);
        });

        modelBuilder.Entity<YeuThich>(entity =>
        {
            entity.HasKey(e => e.MaYeuThich)
                .HasName("PK__YeuThich__B9007E4CB6025510");

            entity.Property(e => e.NgayThem)
                .HasDefaultValueSql("CURRENT_TIMESTAMP");

            entity.HasOne(d => d.MaNguoiDungNavigation)
                .WithMany(p => p.YeuThiches)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_YeuThich_NguoiDung");

            entity.HasOne(d => d.MaSanPhamNavigation)
                .WithMany(p => p.YeuThiches)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_YeuThich_SanPham");
        });

        // Bảng này được tạo thủ công bằng SQL với tên PascalCase có dấu ngoặc kép.
        modelBuilder.Entity<EmailVerification>(entity =>
        {
            entity.ToTable("EmailVerifications", "public");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("Id").ValueGeneratedOnAdd();
            entity.Property(x => x.UserId).HasColumnName("UserId");
            entity.Property(x => x.Email).HasColumnName("Email").HasMaxLength(320).IsRequired();
            entity.Property(x => x.TokenHash).HasColumnName("TokenHash").HasMaxLength(64).IsRequired();
            entity.Property(x => x.ExpiresAtUtc).HasColumnName("ExpiresAtUtc");
            entity.Property(x => x.VerifiedAtUtc).HasColumnName("VerifiedAtUtc");
            entity.Property(x => x.CreatedAtUtc).HasColumnName("CreatedAtUtc");
            entity.HasIndex(x => x.TokenHash).IsUnique();
            entity.HasIndex(x => x.UserId);
            entity.HasOne<NguoiDung>().WithMany().HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<NhaCungCap>(entity =>
        {
            entity.ToTable("NhaCungCap", "public");
            entity.HasKey(e => e.MaNhaCungCap);
            entity.Property(e => e.MaNhaCungCap).HasColumnName("MaNhaCungCap");
            entity.Property(e => e.TenNhaCungCap).HasColumnName("TenNhaCungCap");
            entity.Property(e => e.MaSoThue).HasColumnName("MaSoThue");
            entity.Property(e => e.SoDienThoai).HasColumnName("SoDienThoai");
            entity.Property(e => e.Email).HasColumnName("Email");
            entity.Property(e => e.DiaChi).HasColumnName("DiaChi");
            entity.Property(e => e.NguoiLienHe).HasColumnName("NguoiLienHe");
            entity.Property(e => e.GhiChu).HasColumnName("GhiChu");
            entity.Property(e => e.TrangThai).HasColumnName("TrangThai");
            entity.Property(e => e.NgayTao).HasColumnName("NgayTao");
        });

        modelBuilder.Entity<BaoGiaNhapHang>(entity =>
        {
            entity.ToTable("BaoGiaNhapHang", "public");
            entity.HasKey(e => e.MaBaoGia);
            entity.Property(e => e.MaBaoGia).HasColumnName("MaBaoGia");
            entity.Property(e => e.MaNhaCungCap).HasColumnName("MaNhaCungCap");
            entity.Property(e => e.MaBienThe).HasColumnName("MaBienThe");
            entity.Property(e => e.SoLuongToiThieu).HasColumnName("SoLuongToiThieu");
            entity.Property(e => e.DonGiaChuaThue).HasColumnName("DonGiaChuaThue");
            entity.Property(e => e.ThueSuatVat).HasColumnName("ThueSuatVat");
            entity.Property(e => e.TienThueVat).HasColumnName("TienThueVat");
            entity.Property(e => e.DonGiaSauThue).HasColumnName("DonGiaSauThue");
            entity.Property(e => e.ChietKhau).HasColumnName("ChietKhau");
            entity.Property(e => e.ChiPhiVanChuyenUocTinh).HasColumnName("ChiPhiVanChuyenUocTinh");
            entity.Property(e => e.NgayHieuLuc).HasColumnName("NgayHieuLuc");
            entity.Property(e => e.NgayHetHan).HasColumnName("NgayHetHan");
            entity.Property(e => e.TrangThai).HasColumnName("TrangThai");
            entity.Property(e => e.GhiChu).HasColumnName("GhiChu");
            entity.Property(e => e.NgayCapNhat).HasColumnName("NgayCapNhat");
            entity.HasOne(d => d.MaNhaCungCapNavigation)
                .WithMany(p => p.BaoGiaNhapHangs)
                .HasForeignKey(d => d.MaNhaCungCap)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(d => d.MaBienTheNavigation)
                .WithMany()
                .HasForeignKey(d => d.MaBienThe)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PhieuNhapHang>(entity =>
        {
            entity.ToTable("PhieuNhapHang", "public");
            entity.HasKey(e => e.MaPhieuNhap);
            entity.Property(e => e.MaPhieuNhap).HasColumnName("MaPhieuNhap");
            entity.Property(e => e.MaChungTu).HasColumnName("MaChungTu");
            entity.Property(e => e.MaNhaCungCap).HasColumnName("MaNhaCungCap");
            entity.Property(e => e.NhaCungCap).HasColumnName("NhaCungCap");
            entity.Property(e => e.LyDoNhap).HasColumnName("LyDoNhap");
            entity.Property(e => e.DienGiai).HasColumnName("DienGiai");
            entity.Property(e => e.TrangThai).HasColumnName("TrangThai");
            entity.Property(e => e.MaNguoiTao).HasColumnName("MaNguoiTao");
            entity.Property(e => e.NgayTao).HasColumnName("NgayTao");
            entity.Property(e => e.MaNguoiDuyet).HasColumnName("MaNguoiDuyet");
            entity.Property(e => e.NgayDuyet).HasColumnName("NgayDuyet");
            entity.Property(e => e.LyDoTuChoi).HasColumnName("LyDoTuChoi");
            entity.Property(e => e.GhiChu).HasColumnName("GhiChu");
            entity.Property(e => e.TongTienDuKien).HasColumnName("TongTienDuKien");
            entity.Property(e => e.TienHangChuaThue).HasColumnName("TienHangChuaThue");
            entity.Property(e => e.TienThueVat).HasColumnName("TienThueVat");
            entity.Property(e => e.ChiPhiVanChuyen).HasColumnName("ChiPhiVanChuyen");
            entity.Property(e => e.ChiPhiKhac).HasColumnName("ChiPhiKhac");
            entity.Property(e => e.ChietKhau).HasColumnName("ChietKhau");
            entity.Property(e => e.NgayNhapKho).HasColumnName("NgayNhapKho");
            entity.Property(e => e.MaNguoiNhapKho).HasColumnName("MaNguoiNhapKho");
            entity.HasIndex(e => e.MaChungTu).IsUnique();
            entity.HasOne(d => d.MaNhaCungCapNavigation)
                .WithMany(p => p.PhieuNhapHangs)
                .HasForeignKey(d => d.MaNhaCungCap)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(d => d.MaNguoiTaoNavigation)
                .WithMany()
                .HasForeignKey(d => d.MaNguoiTao)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(d => d.MaNguoiDuyetNavigation)
                .WithMany()
                .HasForeignKey(d => d.MaNguoiDuyet)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(d => d.MaNguoiNhapKhoNavigation)
                .WithMany()
                .HasForeignKey(d => d.MaNguoiNhapKho)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ChiTietPhieuNhapHang>(entity =>
        {
            entity.ToTable("ChiTietPhieuNhapHang", "public");
            entity.HasKey(e => e.MaChiTietPhieuNhap);
            entity.Property(e => e.MaChiTietPhieuNhap).HasColumnName("MaChiTietPhieuNhap");
            entity.Property(e => e.MaPhieuNhap).HasColumnName("MaPhieuNhap");
            entity.Property(e => e.MaBienThe).HasColumnName("MaBienThe");
            entity.Property(e => e.SoLuongNhap).HasColumnName("SoLuongNhap");
            entity.Property(e => e.DonGiaNhapDuKien).HasColumnName("DonGiaNhapDuKien");
            entity.Property(e => e.DonGiaChuaThue).HasColumnName("DonGiaChuaThue");
            entity.Property(e => e.ThueSuatVat).HasColumnName("ThueSuatVat");
            entity.Property(e => e.TienThueVat).HasColumnName("TienThueVat");
            entity.Property(e => e.DonGiaSauThue).HasColumnName("DonGiaSauThue");
            entity.Property(e => e.ChietKhau).HasColumnName("ChietKhau");
            entity.Property(e => e.ThanhTien).HasColumnName("ThanhTien");
            entity.Property(e => e.GhiChu).HasColumnName("GhiChu");
            entity.HasOne(d => d.MaPhieuNhapNavigation)
                .WithMany(p => p.ChiTietPhieuNhapHangs)
                .HasForeignKey(d => d.MaPhieuNhap)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(d => d.MaBienTheNavigation)
                .WithMany()
                .HasForeignKey(d => d.MaBienThe)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // ── HinhAnhDanhGia ───────────────────────────────────────────────────
        modelBuilder.Entity<HinhAnhDanhGia>(entity =>
        {
            entity.HasKey(e => e.MaHinhAnh);

            entity.Property(e => e.DuongDanAnh)
                .IsRequired()
                .HasMaxLength(500);

            entity.Property(e => e.ThumbnailUrl)
                .HasMaxLength(500);

            entity.Property(e => e.StorageKey)
                .HasMaxLength(300);

            entity.Property(e => e.NgayTao)
                .HasColumnType("timestamp without time zone")
                .HasDefaultValueSql("CURRENT_TIMESTAMP");

            entity.HasOne(d => d.MaDanhGiaNavigation)
                .WithMany(p => p.HinhAnhDanhGias)
                .HasForeignKey(d => d.MaDanhGia)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_HinhAnhDanhGia_DanhGia");
        });

        // ── LichSuKiemDuyetDanhGia ────────────────────────────────────────────
        modelBuilder.Entity<LichSuKiemDuyetDanhGia>(entity =>
        {
            entity.HasKey(e => e.MaLichSu);

            entity.Property(e => e.HanhDong)
                .IsRequired()
                .HasMaxLength(50)
                .HasDefaultValue("Ẩn");

            entity.Property(e => e.LyDoViPham)
                .IsRequired()
                .HasMaxLength(255);

            entity.Property(e => e.GhiChuChiTiet)
                .HasMaxLength(500);

            entity.Property(e => e.TenNguoiKiemDuyet)
                .HasMaxLength(100);

            entity.Property(e => e.NgayThucHien)
                .HasColumnType("timestamp without time zone")
                .HasDefaultValueSql("now()");

            entity.HasOne(d => d.DanhGiaNavigation)
                .WithMany(p => p.LichSuKiemDuyets)
                .HasForeignKey(d => d.MaDanhGia)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_LichSuKiemDuyet_DanhGia");

            entity.HasOne(d => d.NguoiKiemDuyetNavigation)
                .WithMany()
                .HasForeignKey(d => d.MaNguoiKiemDuyet)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("FK_LichSuKiemDuyet_NguoiDung");
        });

        // ── Các cột kiểm duyệt bổ sung trong DanhGiaSanPham ─────────────────
        modelBuilder.Entity<DanhGiaSanPham>(entity =>
        {
            entity.Property(e => e.LyDoAn).HasMaxLength(255);
            entity.Property(e => e.GhiChuKiemDuyet).HasMaxLength(500);
            entity.Property(e => e.TenNguoiKiemDuyet).HasMaxLength(100);
            entity.Property(e => e.NgayKiemDuyet)
                .HasColumnType("timestamp without time zone");
        });

        // ── Performance indexes ───────────────────────────────────────────────
        // SanPham: lọc theo danh mục và trạng thái (index MaThuongHieu đã có qua [Index] attribute)
        modelBuilder.Entity<SanPham>(entity =>
        {
            entity.HasIndex(e => e.MaDanhMuc)
                .HasDatabaseName("IX_SanPham_MaDanhMuc");
            entity.HasIndex(e => e.TrangThaiSanPham)
                .HasDatabaseName("IX_SanPham_TrangThai");
        });

        // DonHang: lọc theo trạng thái, ngày đặt, người dùng
        modelBuilder.Entity<DonHang>(entity =>
        {
            entity.HasIndex(e => e.TrangThaiDonHang)
                .HasDatabaseName("IX_DonHang_TrangThai");
            entity.HasIndex(e => e.NgayDat)
                .HasDatabaseName("IX_DonHang_NgayDat");
            entity.HasIndex(e => e.MaNguoiDung)
                .HasDatabaseName("IX_DonHang_MaNguoiDung");
        });

        // HoaDon: lọc theo ngày lập và trạng thái
        modelBuilder.Entity<HoaDon>(entity =>
        {
            entity.HasIndex(e => e.NgayLapHoaDon)
                .HasDatabaseName("IX_HoaDon_NgayLap");
            entity.HasIndex(e => e.TrangThaiHoaDon)
                .HasDatabaseName("IX_HoaDon_TrangThai");
        });
        // ─────────────────────────────────────────────────────────────────────

        OnModelCreatingPartial(modelBuilder);

        // PostgreSQL: tên bảng/cột trong database đã chuyển thành chữ thường.
        // Áp dụng sau khi khai báo tất cả entity và OnModelCreatingPartial.
        // CHỈ dùng khi đã kiểm tra các bảng/cột tương ứng trong PostgreSQL
        // thực sự dùng tên chữ thường (không đổi tên bảng trong database).
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            var originalTableName = entityType.GetTableName();
            if (string.IsNullOrWhiteSpace(originalTableName))
                continue;

            // Giữ nguyên tên bảng/cột có phân biệt chữ hoa đã tạo bằng SQL.
            if (entityType.ClrType == typeof(EmailVerification) ||
                entityType.ClrType == typeof(PhieuNhapHang) ||
                entityType.ClrType == typeof(ChiTietPhieuNhapHang) ||
                entityType.ClrType == typeof(NhaCungCap) ||
                entityType.ClrType == typeof(BaoGiaNhapHang))
                continue;

            // Lấy mapping cột từ tên bảng gốc trước khi thay đổi metadata.
            var originalTable = StoreObjectIdentifier.Table(
                originalTableName,
                entityType.GetSchema());

            foreach (var property in entityType.GetProperties())
            {
                var originalColumnName = property.GetColumnName(originalTable);
                if (!string.IsNullOrWhiteSpace(originalColumnName))
                {
                    property.SetColumnName(
                        originalColumnName.ToLowerInvariant());
                }
            }

            entityType.SetSchema("public");
            entityType.SetTableName(originalTableName.ToLowerInvariant());
        }
    }

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder);
}