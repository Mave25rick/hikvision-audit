using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VideoRetentionPro.Migrations
{
    /// <inheritdoc />
    public partial class OptimizeIndexesAndUserUniqueness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SecurityAlerts_StoreId",
                table: "SecurityAlerts");

            migrationBuilder.DropIndex(
                name: "IX_NvrUserSessionHistory_StoreId",
                table: "NvrUserSessionHistory");

            migrationBuilder.DropIndex(
                name: "IX_NvrUserAccounts_StoreId",
                table: "NvrUserAccounts");

            migrationBuilder.DropIndex(
                name: "IX_NvrUserAccounts_StoreId_UserName",
                table: "NvrUserAccounts");

            migrationBuilder.DropIndex(
                name: "IX_NvrDevices_StoreId",
                table: "NvrDevices");

            migrationBuilder.DropIndex(
                name: "IX_DiskInventory_StoreId",
                table: "DiskInventory");

            migrationBuilder.DropIndex(
                name: "IX_CameraInventory_StoreId",
                table: "CameraInventory");

            migrationBuilder.CreateIndex(
                name: "IX_SecurityAlerts_StoreId_IsResolved",
                table: "SecurityAlerts",
                columns: new[] { "StoreId", "IsResolved" });

            migrationBuilder.CreateIndex(
                name: "IX_NvrUserSessionHistory_CaptureSource_LastHeartbeatAt",
                table: "NvrUserSessionHistory",
                columns: new[] { "CaptureSource", "LastHeartbeatAt" });

            migrationBuilder.Sql(@"
                ;WITH Ranked AS (
                    SELECT Id, ROW_NUMBER() OVER (
                        PARTITION BY StoreId, LOWER(UserName)
                        ORDER BY IsRetired ASC, LastSeenAt DESC, Id DESC
                    ) AS rn
                    FROM NvrUserAccounts
                )
                DELETE FROM Ranked WHERE rn > 1;
            ");

            migrationBuilder.CreateIndex(
                name: "IX_NvrUserAccounts_StoreId_UserName",
                table: "NvrUserAccounts",
                columns: new[] { "StoreId", "UserName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AnalysisRuns_ValidationStatus_ConsolidatedReportId_StartTime",
                table: "AnalysisRuns",
                columns: new[] { "ValidationStatus", "ConsolidatedReportId", "StartTime" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SecurityAlerts_StoreId_IsResolved",
                table: "SecurityAlerts");

            migrationBuilder.DropIndex(
                name: "IX_NvrUserSessionHistory_CaptureSource_LastHeartbeatAt",
                table: "NvrUserSessionHistory");

            migrationBuilder.DropIndex(
                name: "IX_NvrUserAccounts_StoreId_UserName",
                table: "NvrUserAccounts");

            migrationBuilder.DropIndex(
                name: "IX_AnalysisRuns_ValidationStatus_ConsolidatedReportId_StartTime",
                table: "AnalysisRuns");

            migrationBuilder.CreateIndex(
                name: "IX_SecurityAlerts_StoreId",
                table: "SecurityAlerts",
                column: "StoreId");

            migrationBuilder.CreateIndex(
                name: "IX_NvrUserSessionHistory_StoreId",
                table: "NvrUserSessionHistory",
                column: "StoreId");

            migrationBuilder.CreateIndex(
                name: "IX_NvrUserAccounts_StoreId",
                table: "NvrUserAccounts",
                column: "StoreId");

            migrationBuilder.CreateIndex(
                name: "IX_NvrUserAccounts_StoreId_UserName",
                table: "NvrUserAccounts",
                columns: new[] { "StoreId", "UserName" });

            migrationBuilder.CreateIndex(
                name: "IX_NvrDevices_StoreId",
                table: "NvrDevices",
                column: "StoreId");

            migrationBuilder.CreateIndex(
                name: "IX_DiskInventory_StoreId",
                table: "DiskInventory",
                column: "StoreId");

            migrationBuilder.CreateIndex(
                name: "IX_CameraInventory_StoreId",
                table: "CameraInventory",
                column: "StoreId");
        }
    }
}
