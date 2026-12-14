using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VideoRetentionPro.Migrations
{
    /// <inheritdoc />
    public partial class AddNvrUserManagementAndAlerts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "NvrUserAccounts",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    StoreId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    NvrUserId = table.Column<int>(type: "int", nullable: false),
                    UserName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    UserLevel = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Priority = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    AllowedChannels = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    AllowPlayback = table.Column<bool>(type: "bit", nullable: false),
                    AllowLive = table.Column<bool>(type: "bit", nullable: false),
                    AllowLogSearch = table.Column<bool>(type: "bit", nullable: false),
                    FirstDetectedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastSeenAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedAtOnDevice = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedByDeviceUser = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    CreatedFromIp = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    IsAuthorized = table.Column<bool>(type: "bit", nullable: false),
                    IsRetired = table.Column<bool>(type: "bit", nullable: false),
                    Notes = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NvrUserAccounts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NvrUserAccounts_Stores_StoreId",
                        column: x => x.StoreId,
                        principalTable: "Stores",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SecurityAlerts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    StoreId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    AlertType = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Severity = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    DetectedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    IsResolved = table.Column<bool>(type: "bit", nullable: false),
                    ResolvedBy = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    ResolvedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ResolutionNotes = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SecurityAlerts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SecurityAlerts_Stores_StoreId",
                        column: x => x.StoreId,
                        principalTable: "Stores",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NvrUserAccounts_StoreId",
                table: "NvrUserAccounts",
                column: "StoreId");

            migrationBuilder.CreateIndex(
                name: "IX_NvrUserAccounts_StoreId_UserName",
                table: "NvrUserAccounts",
                columns: new[] { "StoreId", "UserName" });

            migrationBuilder.CreateIndex(
                name: "IX_SecurityAlerts_DetectedAt",
                table: "SecurityAlerts",
                column: "DetectedAt");

            migrationBuilder.CreateIndex(
                name: "IX_SecurityAlerts_IsResolved",
                table: "SecurityAlerts",
                column: "IsResolved");

            migrationBuilder.CreateIndex(
                name: "IX_SecurityAlerts_StoreId",
                table: "SecurityAlerts",
                column: "StoreId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NvrUserAccounts");

            migrationBuilder.DropTable(
                name: "SecurityAlerts");
        }
    }
}
