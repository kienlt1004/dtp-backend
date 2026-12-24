using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class FixSystemSettingValue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SettingCharValue",
                table: "SystemSetting");

            migrationBuilder.DropColumn(
                name: "SettingDecimalValue",
                table: "SystemSetting");

            migrationBuilder.DropColumn(
                name: "SettingDoubleValue",
                table: "SystemSetting");

            migrationBuilder.DropColumn(
                name: "SettingIntegerValue",
                table: "SystemSetting");

            migrationBuilder.AddColumn<long>(
                name: "SettingValue",
                table: "SystemSetting",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SettingValue",
                table: "SystemSetting");

            migrationBuilder.AddColumn<string>(
                name: "SettingCharValue",
                table: "SystemSetting",
                type: "longtext",
                nullable: false);

            migrationBuilder.AddColumn<string>(
                name: "SettingDecimalValue",
                table: "SystemSetting",
                type: "longtext",
                nullable: false);

            migrationBuilder.AddColumn<string>(
                name: "SettingDoubleValue",
                table: "SystemSetting",
                type: "longtext",
                nullable: false);

            migrationBuilder.AddColumn<string>(
                name: "SettingIntegerValue",
                table: "SystemSetting",
                type: "longtext",
                nullable: false);
        }
    }
}
