using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MoneyAndBookingIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The new index first: the foreign key needs one of the two at any time
            migrationBuilder.CreateIndex(
                name: "UX_Payments_BookingId",
                table: "Payments",
                column: "BookingId",
                unique: true);

            migrationBuilder.DropIndex(
                name: "IX_Payments_BookingId",
                table: "Payments");

            migrationBuilder.AlterColumn<string>(
                name: "TransactionCode",
                table: "Transactions",
                type: "varchar(50)",
                maxLength: 50,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "longtext");

            migrationBuilder.AlterColumn<string>(
                name: "RefExternalTransactionCode",
                table: "Payments",
                type: "varchar(200)",
                maxLength: 200,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "longtext",
                oldNullable: true);

            migrationBuilder.CreateTable(
                name: "PaymentReceipts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    OrderCode = table.Column<long>(type: "bigint", nullable: false),
                    Reference = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    BookingId = table.Column<Guid>(type: "char(36)", nullable: false),
                    TransactionCode = table.Column<string>(type: "longtext", nullable: false),
                    CreditedToWallet = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentReceipts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PaymentReceipts_TourBookings_BookingId",
                        column: x => x.BookingId,
                        principalTable: "TourBookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "Settlements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    BookingId = table.Column<Guid>(type: "char(36)", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    CommissionRate = table.Column<double>(type: "double", nullable: false),
                    CommissionAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    TransactionCode = table.Column<string>(type: "longtext", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Settlements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Settlements_TourBookings_BookingId",
                        column: x => x.BookingId,
                        principalTable: "TourBookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.InsertData(
                table: "SystemSetting",
                columns: new[] { "Id", "SettingCode", "SettingKey", "SettingValue" },
                values: new object[,]
                {
                    { new Guid("0b1f6f0e-6a53-4f0f-9d0a-6c1b0f7a5e01"), "Refund", "FreeCancellationPeriod", 1L },
                    { new Guid("0b1f6f0e-6a53-4f0f-9d0a-6c1b0f7a5e02"), "Refund", "NonRefundablePeriod", 3L },
                    { new Guid("0b1f6f0e-6a53-4f0f-9d0a-6c1b0f7a5e03"), "Refund", "CancelFee", 30L }
                });

            migrationBuilder.CreateIndex(
                name: "IX_Transactions_TransactionCode",
                table: "Transactions",
                column: "TransactionCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TourBookings_RefCode",
                table: "TourBookings",
                column: "RefCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Payments_RefExternalTransactionCode",
                table: "Payments",
                column: "RefExternalTransactionCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PaymentReceipts_BookingId",
                table: "PaymentReceipts",
                column: "BookingId");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentReceipts_OrderCode_Reference",
                table: "PaymentReceipts",
                columns: new[] { "OrderCode", "Reference" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Settlements_BookingId",
                table: "Settlements",
                column: "BookingId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PaymentReceipts");

            migrationBuilder.DropTable(
                name: "Settlements");

            migrationBuilder.DropIndex(
                name: "IX_Transactions_TransactionCode",
                table: "Transactions");

            migrationBuilder.DropIndex(
                name: "IX_TourBookings_RefCode",
                table: "TourBookings");

            migrationBuilder.DropIndex(
                name: "IX_Payments_RefExternalTransactionCode",
                table: "Payments");

            migrationBuilder.CreateIndex(
                name: "IX_Payments_BookingId",
                table: "Payments",
                column: "BookingId");

            migrationBuilder.DropIndex(
                name: "UX_Payments_BookingId",
                table: "Payments");

            migrationBuilder.DeleteData(
                table: "SystemSetting",
                keyColumn: "Id",
                keyValue: new Guid("0b1f6f0e-6a53-4f0f-9d0a-6c1b0f7a5e01"));

            migrationBuilder.DeleteData(
                table: "SystemSetting",
                keyColumn: "Id",
                keyValue: new Guid("0b1f6f0e-6a53-4f0f-9d0a-6c1b0f7a5e02"));

            migrationBuilder.DeleteData(
                table: "SystemSetting",
                keyColumn: "Id",
                keyValue: new Guid("0b1f6f0e-6a53-4f0f-9d0a-6c1b0f7a5e03"));

            migrationBuilder.AlterColumn<string>(
                name: "TransactionCode",
                table: "Transactions",
                type: "longtext",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "varchar(50)",
                oldMaxLength: 50);

            migrationBuilder.AlterColumn<string>(
                name: "RefExternalTransactionCode",
                table: "Payments",
                type: "longtext",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "varchar(200)",
                oldMaxLength: 200,
                oldNullable: true);
        }
    }
}
