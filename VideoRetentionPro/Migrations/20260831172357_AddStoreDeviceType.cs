using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VideoRetentionPro.Migrations
{
    /// <inheritdoc />
    public partial class AddStoreDeviceType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DeviceType",
                table: "Stores",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DeviceType",
                table: "Stores");
        }
    }
}
