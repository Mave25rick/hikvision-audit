using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VideoRetentionPro.Migrations
{
    /// <inheritdoc />
    public partial class AddNvrUserSessionHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "NvrUserSessionHistory",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    StoreId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    UserName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    UserLevel = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    RemoteIp = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    LoginTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LogoutTime = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastHeartbeatAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    DurationMinutes = table.Column<int>(type: "int", nullable: true),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    CaptureSource = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NvrUserSessionHistory", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NvrUserSessionHistory_Stores_StoreId",
                        column: x => x.StoreId,
                        principalTable: "Stores",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NvrUserSessionHistory_LoginTime",
                table: "NvrUserSessionHistory",
                column: "LoginTime");

            migrationBuilder.CreateIndex(
                name: "IX_NvrUserSessionHistory_StoreId",
                table: "NvrUserSessionHistory",
                column: "StoreId");

            migrationBuilder.CreateIndex(
                name: "IX_NvrUserSessionHistory_StoreId_UserName_IsActive",
                table: "NvrUserSessionHistory",
                columns: new[] { "StoreId", "UserName", "IsActive" });

            migrationBuilder.CreateIndex(
                name: "IX_NvrUserSessionHistory_StoreId_UserName_LoginTime",
                table: "NvrUserSessionHistory",
                columns: new[] { "StoreId", "UserName", "LoginTime" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NvrUserSessionHistory");
        }
    }
}
