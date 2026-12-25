using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FacilityOps.Api.Data.MigrationsSqlServer
{
    /// <inheritdoc />
    public partial class CozulmeZamani : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "CozulmeZamani",
                table: "Arizalar",
                type: "datetime2",
                nullable: true);

            // Zaten çözülmüş kayıtların çözüm anı işlem geçmişinden doldurulur (2 = Çözüldü).
            migrationBuilder.Sql(
                "UPDATE Arizalar SET CozulmeZamani = (SELECT MAX(g.Zaman) FROM ArizaGecmisleri g " +
                "WHERE g.ArizaId = Arizalar.Id AND g.YeniDurum = 2) WHERE Durum IN (2, 3);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CozulmeZamani",
                table: "Arizalar");
        }
    }
}
