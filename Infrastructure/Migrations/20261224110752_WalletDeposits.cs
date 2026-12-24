using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class WalletDeposits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "BookingId",
                table: "PaymentReceipts",
                type: "char(36)",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "char(36)");

            migrationBuilder.AddColumn<Guid>(
                name: "DepositRequestId",
                table: "PaymentReceipts",
                type: "char(36)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "OrderCodes",
                columns: table => new
                {
                    Code = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderCodes", x => x.Code);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            // Before the foreign key, which needs the codes of the bookings that already exist
            migrationBuilder.Sql("INSERT INTO `OrderCodes` (`Code`) SELECT `RefCode` FROM `TourBookings`;");

            migrationBuilder.CreateTable(
                name: "DepositRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    UserId = table.Column<string>(type: "varchar(255)", nullable: false),
                    OrderCode = table.Column<long>(type: "bigint", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    ReceivedAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    PaymentLinkId = table.Column<string>(type: "longtext", nullable: true),
                    CheckoutUrl = table.Column<string>(type: "longtext", nullable: true),
                    ExpiresAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    IsDeleted = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CreatedBy = table.Column<string>(type: "longtext", nullable: true),
                    LastModified = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    LastModifiedBy = table.Column<string>(type: "longtext", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DepositRequests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DepositRequests_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DepositRequests_OrderCodes_OrderCode",
                        column: x => x.OrderCode,
                        principalTable: "OrderCodes",
                        principalColumn: "Code",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentReceipts_DepositRequestId",
                table: "PaymentReceipts",
                column: "DepositRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_DepositRequests_OrderCode",
                table: "DepositRequests",
                column: "OrderCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DepositRequests_UserId_CreatedAt",
                table: "DepositRequests",
                columns: new[] { "UserId", "CreatedAt" });

            migrationBuilder.AddForeignKey(
                name: "FK_PaymentReceipts_DepositRequests_DepositRequestId",
                table: "PaymentReceipts",
                column: "DepositRequestId",
                principalTable: "DepositRequests",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_TourBookings_OrderCodes_RefCode",
                table: "TourBookings",
                column: "RefCode",
                principalTable: "OrderCodes",
                principalColumn: "Code",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PaymentReceipts_DepositRequests_DepositRequestId",
                table: "PaymentReceipts");

            migrationBuilder.DropForeignKey(
                name: "FK_TourBookings_OrderCodes_RefCode",
                table: "TourBookings");

            migrationBuilder.DropTable(
                name: "DepositRequests");

            migrationBuilder.DropTable(
                name: "OrderCodes");

            migrationBuilder.DropIndex(
                name: "IX_PaymentReceipts_DepositRequestId",
                table: "PaymentReceipts");

            migrationBuilder.DropColumn(
                name: "DepositRequestId",
                table: "PaymentReceipts");

            migrationBuilder.AlterColumn<Guid>(
                name: "BookingId",
                table: "PaymentReceipts",
                type: "char(36)",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "char(36)",
                oldNullable: true);
        }
    }
}
