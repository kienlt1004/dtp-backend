using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CompanyReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RejectionReason",
                table: "Companies",
                type: "varchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ResubmissionExpiresAt",
                table: "Companies",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResubmissionTokenHash",
                table: "Companies",
                type: "varchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReviewedAt",
                table: "Companies",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReviewedBy",
                table: "Companies",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Status",
                table: "Companies",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.UpdateData(
                table: "Companies",
                keyColumn: "Id",
                keyValue: new Guid("05c05958-13b0-4f94-be71-cf5ae1c56540"),
                columns: new[] { "RejectionReason", "ResubmissionExpiresAt", "ResubmissionTokenHash", "ReviewedAt", "ReviewedBy", "Status" },
                values: new object[] { null, null, null, null, null, 0 });

            migrationBuilder.UpdateData(
                table: "Companies",
                keyColumn: "Id",
                keyValue: new Guid("5a476a66-36c4-4c5d-af85-2177d1638e49"),
                columns: new[] { "RejectionReason", "ResubmissionExpiresAt", "ResubmissionTokenHash", "ReviewedAt", "ReviewedBy", "Status" },
                values: new object[] { null, null, null, null, null, 0 });

            migrationBuilder.UpdateData(
                table: "Companies",
                keyColumn: "Id",
                keyValue: new Guid("db155d3b-db8f-4c20-bdc9-afaccf4df307"),
                columns: new[] { "RejectionReason", "ResubmissionExpiresAt", "ResubmissionTokenHash", "ReviewedAt", "ReviewedBy", "Status" },
                values: new object[] { null, null, null, null, null, 0 });

            migrationBuilder.CreateIndex(
                name: "IX_Companies_ResubmissionTokenHash",
                table: "Companies",
                column: "ResubmissionTokenHash",
                unique: true);

            // After the seed data above, because a seeded company may have got its licence since
            migrationBuilder.Sql("UPDATE `Companies` SET `Status` = 1 WHERE `Licensed` = 1");

            migrationBuilder.DropColumn(
                name: "Licensed",
                table: "Companies");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Companies_ResubmissionTokenHash",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "RejectionReason",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "ResubmissionExpiresAt",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "ResubmissionTokenHash",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "ReviewedAt",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "ReviewedBy",
                table: "Companies");

            migrationBuilder.AddColumn<bool>(
                name: "Licensed",
                table: "Companies",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.UpdateData(
                table: "Companies",
                keyColumn: "Id",
                keyValue: new Guid("05c05958-13b0-4f94-be71-cf5ae1c56540"),
                column: "Licensed",
                value: false);

            migrationBuilder.UpdateData(
                table: "Companies",
                keyColumn: "Id",
                keyValue: new Guid("5a476a66-36c4-4c5d-af85-2177d1638e49"),
                column: "Licensed",
                value: false);

            migrationBuilder.UpdateData(
                table: "Companies",
                keyColumn: "Id",
                keyValue: new Guid("db155d3b-db8f-4c20-bdc9-afaccf4df307"),
                column: "Licensed",
                value: false);

            migrationBuilder.Sql("UPDATE `Companies` SET `Licensed` = 1 WHERE `Status` = 1");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "Companies");
        }
    }
}
