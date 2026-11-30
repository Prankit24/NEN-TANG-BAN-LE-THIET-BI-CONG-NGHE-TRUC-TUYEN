using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace EMua.Models.Database;

[Table("HinhAnhDanhGia")]
[Index("MaDanhGia", Name = "IX_HinhAnhDanhGia_MaDanhGia")]
public partial class HinhAnhDanhGia
{
    [Key]
    public int MaHinhAnh { get; set; }

    public int MaDanhGia { get; set; }

    [Required]
    [StringLength(500)]
    public string DuongDanAnh { get; set; } = null!;

    [StringLength(500)]
    public string? ThumbnailUrl { get; set; }

    [StringLength(300)]
    public string? StorageKey { get; set; }

    public int ThuTu { get; set; }

    [Column(TypeName = "timestamp without time zone")]
    public DateTime NgayTao { get; set; }

    [ForeignKey("MaDanhGia")]
    [InverseProperty("HinhAnhDanhGias")]
    public virtual DanhGiaSanPham MaDanhGiaNavigation { get; set; } = null!;
}
