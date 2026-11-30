using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace EMua.Models.Database;

[Table("DanhGiaSanPham")]
public partial class DanhGiaSanPham
{
    [Key]
    public int MaDanhGia { get; set; }

    public int? MaNguoiDung { get; set; }

    public int? MaSanPham { get; set; }

    public int? SoLuongSao { get; set; }

    [StringLength(1000)]
    public string? BinhLuan { get; set; }

    public int? MaDonHang { get; set; }

    public int? MaChiTietDonHang { get; set; }

    [Column(TypeName = "timestamp without time zone")]
    public DateTime? NgayDanhGia { get; set; }

    [Column(TypeName = "timestamp without time zone")]
    public DateTime? NgayChinhSua { get; set; }

    public bool? TrangThai { get; set; }

    [StringLength(255)]
    public string? LyDoAn { get; set; }

    [StringLength(500)]
    public string? GhiChuKiemDuyet { get; set; }

    public int? MaNguoiKiemDuyet { get; set; }

    [StringLength(100)]
    public string? TenNguoiKiemDuyet { get; set; }

    [Column(TypeName = "timestamp without time zone")]
    public DateTime? NgayKiemDuyet { get; set; }

    public virtual ICollection<HinhAnhDanhGia> HinhAnhDanhGias { get; set; } = new List<HinhAnhDanhGia>();

    public virtual ICollection<LichSuKiemDuyetDanhGia> LichSuKiemDuyets { get; set; } = new List<LichSuKiemDuyetDanhGia>();

    [ForeignKey("MaChiTietDonHang")]
    [InverseProperty("DanhGiaSanPhams")]
    public virtual ChiTietDonHang? MaChiTietDonHangNavigation { get; set; }

    [ForeignKey("MaDonHang")]
    [InverseProperty("DanhGiaSanPhams")]
    public virtual DonHang? MaDonHangNavigation { get; set; }

    [ForeignKey("MaNguoiDung")]
    [InverseProperty("DanhGiaSanPhams")]
    public virtual NguoiDung? MaNguoiDungNavigation { get; set; }

    [ForeignKey("MaSanPham")]
    [InverseProperty("DanhGiaSanPhams")]
    public virtual SanPham? MaSanPhamNavigation { get; set; }
}
