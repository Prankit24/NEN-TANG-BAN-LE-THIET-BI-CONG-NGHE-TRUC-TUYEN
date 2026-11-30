using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace EMua.Migrations
{
    /// <inheritdoc />
    public partial class AddReviewImagesOrderDetailAndCompletionDate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ngayhoanthanh",
                schema: "public",
                table: "donhang",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "binhluan",
                schema: "public",
                table: "danhgiasanpham",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(255)",
                oldMaxLength: 255,
                oldNullable: true);

            migrationBuilder.AddColumn<int>(
                name: "machitietdonhang",
                schema: "public",
                table: "danhgiasanpham",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ngaychinhsua",
                schema: "public",
                table: "danhgiasanpham",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "hinhanhdanhgia",
                schema: "public",
                columns: table => new
                {
                    mahinhanh = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    madanhgia = table.Column<int>(type: "integer", nullable: false),
                    duongdananh = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    thumbnailurl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    storagekey = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    thutu = table.Column<int>(type: "integer", nullable: false),
                    ngaytao = table.Column<DateTime>(type: "timestamp without time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_hinhanhdanhgia", x => x.mahinhanh);
                    table.ForeignKey(
                        name: "FK_HinhAnhDanhGia_DanhGia",
                        column: x => x.madanhgia,
                        principalSchema: "public",
                        principalTable: "danhgiasanpham",
                        principalColumn: "madanhgia",
                        onDelete: ReferentialAction.Cascade);
                });

            // Backfill ngayhoanthanh từ lịch sử vận chuyển đáng tin cậy (không dùng ngaydat)
            migrationBuilder.Sql(@"
                UPDATE public.donhang d
                SET ngayhoanthanh = sub.completed_at
                FROM (
                    SELECT madonhang, MAX(thoigian) AS completed_at
                    FROM public.lichsuvanchuyen
                    WHERE trangthai IN ('Đã hoàn thành', 'Đã giao', 'Hoàn thành', 'Giao hàng thành công', 'Đã giao hàng')
                    GROUP BY madonhang
                ) sub
                WHERE d.madonhang = sub.madonhang
                  AND d.ngayhoanthanh IS NULL;
            ");

            // Backfill machitietdonhang cho đánh giá lịch sử khi xác định được chính xác đơn + sản phẩm
            migrationBuilder.Sql(@"
                WITH matched AS (
                    SELECT dg.madanhgia,
                           MIN(ct.machitietdonhang) AS matched_ct_id
                    FROM public.danhgiasanpham dg
                    JOIN public.chitietdonhang ct ON ct.madonhang = dg.madonhang
                    JOIN public.bienthesanpham bt ON bt.mabienthe = ct.mabienthe
                    WHERE dg.madonhang IS NOT NULL
                      AND dg.masanpham IS NOT NULL
                      AND bt.masanpham = dg.masanpham
                      AND dg.machitietdonhang IS NULL
                    GROUP BY dg.madanhgia
                ),
                unique_matched AS (
                    SELECT madanhgia, matched_ct_id,
                           ROW_NUMBER() OVER (PARTITION BY matched_ct_id ORDER BY madanhgia) AS rn
                    FROM matched
                )
                UPDATE public.danhgiasanpham dg
                SET machitietdonhang = um.matched_ct_id
                FROM unique_matched um
                WHERE dg.madanhgia = um.madanhgia
                  AND um.rn = 1;
            ");

            migrationBuilder.DropIndex(
                name: "UQ_DanhGia_User_Product",
                schema: "public",
                table: "danhgiasanpham");

            migrationBuilder.CreateIndex(
                name: "IX_danhgiasanpham_manguoidung",
                schema: "public",
                table: "danhgiasanpham",
                column: "manguoidung");

            migrationBuilder.CreateIndex(
                name: "UQ_DanhGia_OrderDetail",
                schema: "public",
                table: "danhgiasanpham",
                column: "machitietdonhang",
                unique: true,
                filter: "machitietdonhang IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_HinhAnhDanhGia_MaDanhGia",
                schema: "public",
                table: "hinhanhdanhgia",
                column: "madanhgia");

            migrationBuilder.AddForeignKey(
                name: "FK_DanhGia_ChiTietDonHang",
                schema: "public",
                table: "danhgiasanpham",
                column: "machitietdonhang",
                principalSchema: "public",
                principalTable: "chitietdonhang",
                principalColumn: "machitietdonhang",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_DanhGia_ChiTietDonHang",
                schema: "public",
                table: "danhgiasanpham");

            migrationBuilder.DropTable(
                name: "hinhanhdanhgia",
                schema: "public");

            migrationBuilder.DropIndex(
                name: "IX_danhgiasanpham_manguoidung",
                schema: "public",
                table: "danhgiasanpham");

            migrationBuilder.DropIndex(
                name: "UQ_DanhGia_OrderDetail",
                schema: "public",
                table: "danhgiasanpham");

            migrationBuilder.DropColumn(
                name: "ngayhoanthanh",
                schema: "public",
                table: "donhang");

            migrationBuilder.DropColumn(
                name: "machitietdonhang",
                schema: "public",
                table: "danhgiasanpham");

            migrationBuilder.DropColumn(
                name: "ngaychinhsua",
                schema: "public",
                table: "danhgiasanpham");

            migrationBuilder.AlterColumn<string>(
                name: "binhluan",
                schema: "public",
                table: "danhgiasanpham",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(1000)",
                oldMaxLength: 1000,
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "UQ_DanhGia_User_Product",
                schema: "public",
                table: "danhgiasanpham",
                columns: new[] { "manguoidung", "masanpham" },
                unique: true,
                filter: "manguoidung IS NOT NULL AND masanpham IS NOT NULL");
        }
    }
}
