using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VideoRetentionPro.Migrations
{
    /// <inheritdoc />
    public partial class AddStoreGroups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Location",
                table: "Stores");

            migrationBuilder.AddColumn<int>(
                name: "GroupId",
                table: "Stores",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "StoreGroups",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Name = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    Description = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StoreGroups", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Stores_GroupId",
                table: "Stores",
                column: "GroupId");

            migrationBuilder.CreateIndex(
                name: "IX_StoreGroups_Name",
                table: "StoreGroups",
                column: "Name",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Stores_StoreGroups_GroupId",
                table: "Stores",
                column: "GroupId",
                principalTable: "StoreGroups",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Stores_StoreGroups_GroupId",
                table: "Stores");

            migrationBuilder.DropTable(
                name: "StoreGroups");

            migrationBuilder.DropIndex(
                name: "IX_Stores_GroupId",
                table: "Stores");

            migrationBuilder.DropColumn(
                name: "GroupId",
                table: "Stores");

            migrationBuilder.AddColumn<string>(
                name: "Location",
                table: "Stores",
                type: "nvarchar(max)",
                nullable: true);
        }
    }
}
