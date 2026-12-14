using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VideoRetentionPro.Migrations
{
    /// <inheritdoc />
    public partial class AddIntegrityAndContinuityFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "ContinuityPercentage",
                table: "ChannelResults",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ContinuityStatus",
                table: "ChannelResults",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DetectedGapsSummary",
                table: "ChannelResults",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastClipDate",
                table: "ChannelResults",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RecordedDays",
                table: "ChannelResults",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "AvgContinuityPercentage",
                table: "AnalysisRuns",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "IntegrityMode",
                table: "AnalysisRuns",
                type: "nvarchar(max)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ContinuityPercentage",
                table: "ChannelResults");

            migrationBuilder.DropColumn(
                name: "ContinuityStatus",
                table: "ChannelResults");

            migrationBuilder.DropColumn(
                name: "DetectedGapsSummary",
                table: "ChannelResults");

            migrationBuilder.DropColumn(
                name: "LastClipDate",
                table: "ChannelResults");

            migrationBuilder.DropColumn(
                name: "RecordedDays",
                table: "ChannelResults");

            migrationBuilder.DropColumn(
                name: "AvgContinuityPercentage",
                table: "AnalysisRuns");

            migrationBuilder.DropColumn(
                name: "IntegrityMode",
                table: "AnalysisRuns");
        }
    }
}
