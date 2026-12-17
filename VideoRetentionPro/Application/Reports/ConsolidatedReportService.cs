using VideoRetentionPro.Application.Common;
using System;
using System.IO;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using VideoRetentionPro.Domain.Exceptions;
using VideoRetentionPro.Domain.DTOs;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ClosedXML.Excel;



namespace VideoRetentionPro.Application.Reports;

/// <summary>
/// Servicio para gestión de reportes consolidados.
/// Hereda de BaseDbService para acceso seguro a la base de datos en operaciones asíncronas.
/// </summary>
public class ConsolidatedReportService : BaseDbService
{
    private readonly ILogger<ConsolidatedReportService> _logger;

    public ConsolidatedReportService(IServiceScopeFactory scopeFactory, ILogger<ConsolidatedReportService> logger)
        : base(scopeFactory)
    {
        _logger = logger;
    }

    /// <summary>
    /// Consolida los análisis aprobados dentro del rango de fechas especificado en un reporte histórico inmutable.
    /// </summary>
    public async Task<ConsolidatedReportEntity> GenerateConsolidatedReportAsync(
        string name,
        DateTime periodStart,
        DateTime periodEnd,
        string? notes = null,
        string? createdBy = null)
    {
        return await ExecuteWithContextAsync(async context =>
        {
            // Normalizar límites de fecha cubriendo tanto hora local como UTC (AnalysisRun.StartTime usa DateTime.UtcNow)
            var localStartUtc = DateTime.SpecifyKind(periodStart.Date, DateTimeKind.Local).ToUniversalTime();
            var localEndUtc = DateTime.SpecifyKind(periodEnd.Date.AddDays(1).AddTicks(-1), DateTimeKind.Local).ToUniversalTime();
            var actualStart = localStartUtc < periodStart.Date ? localStartUtc : periodStart.Date;
            var rawEnd = periodEnd.Date.AddDays(1).AddTicks(-1);
            var actualEnd = localEndUtc > rawEnd ? localEndUtc : rawEnd;
            
            // Obtener solo análisis APROBADOS del período que no estén consolidados aún
            var approvedAnalysis = await context.AnalysisRuns
                .Include(a => a.Store)
                .Include(a => a.ChannelResults)
                .AsSplitQuery()
                .Where(a => 
                    a.ValidationStatus == "APROBADA" &&
                    a.StartTime >= actualStart &&
                    a.StartTime <= actualEnd &&
                    a.ConsolidatedReportId == null)
                .ToListAsync();
            
            if (!approvedAnalysis.Any())
            {
                var pendingCount = await context.AnalysisRuns
                    .CountAsync(a => a.ValidationStatus == "PENDIENTE_REVISION" && 
                                   a.StartTime >= actualStart && 
                                   a.StartTime <= actualEnd);
                
                if (pendingCount > 0)
                {
                    throw new ValidationException($"No hay análisis APROBADOS, pero tienes {pendingCount} análisis PENDIENTES DE REVISIÓN. " +
                                      "Debes aprobarlos en la pestaña de revisión antes de generar el histórico.");
                }
                
                throw new ValidationException("No hay análisis aprobados en el período seleccionado.");
            }
            
            var allApprovedChannels = approvedAnalysis
                .SelectMany(a => a.ChannelResults)
                .Where(c => c.IsApproved)
                .ToList();

            var evaluatedApproved = allApprovedChannels
                .Where(c => !string.Equals(c.Status, "NO VIDEO", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(c.Status, "NO_VIDEO", StringComparison.OrdinalIgnoreCase))
                .ToList();

            int distinctStores = approvedAnalysis
                .Select(a => a.StoreId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();

            var report = new ConsolidatedReportEntity
            {
                Name = name,
                PeriodStart = periodStart,
                PeriodEnd = periodEnd,
                CreatedAt = DateTime.UtcNow,
                CreatedBy = createdBy,
                Notes = notes,
                TotalStores = distinctStores,
                TotalChannels = allApprovedChannels.Count > 0 ? allApprovedChannels.Count : approvedAnalysis.Sum(a => a.TotalChannels),
                AvgRetentionDays = evaluatedApproved.Count > 0
                    ? evaluatedApproved.Average(c => (double)c.RetentionDays)
                    : (approvedAnalysis.Count > 0 ? approvedAnalysis.Average(a => a.AvgRetentionDays) : 0.0),
                AnalysisRuns = approvedAnalysis
            };
            
            context.ConsolidatedReports.Add(report);
            await context.SaveChangesAsync();
            
            _logger.LogInformation("Histórico consolidado creado: '{Name}' con {Count} tiendas únicas ({Runs} análisis)", 
                name, distinctStores, approvedAnalysis.Count);
            
            return report;
        });
    }

    /// <summary>
    /// Obtiene todos los históricos consolidados
    /// </summary>
    public async Task<List<ConsolidatedReportViewModel>> GetAllConsolidatedReportsAsync()
    {
        return await ExecuteWithContextAsync(async context =>
        {
            var reports = await context.ConsolidatedReports
                .AsNoTracking()
                .OrderByDescending(r => r.CreatedAt)
                .ToListAsync();
            
            return reports.Select(r => new ConsolidatedReportViewModel
            {
                ReportId = r.Id,
                Name = r.Name,
                PeriodStart = r.PeriodStart,
                PeriodEnd = r.PeriodEnd,
                CreatedAt = r.CreatedAt,
                CreatedBy = r.CreatedBy,
                TotalStores = r.TotalStores,
                TotalChannels = r.TotalChannels,
                AvgRetentionDays = r.AvgRetentionDays
            }).ToList();
        });
    }

    /// <summary>
    /// Obtiene un reporte consolidado con sus análisis
    /// </summary>
    public async Task<ConsolidatedReportEntity?> GetConsolidatedReportWithDetailsAsync(int reportId)
    {
        return await ExecuteWithContextAsync(async context =>
        {
            return await context.ConsolidatedReports
                .AsNoTracking()
                .Include(r => r.AnalysisRuns)
                    .ThenInclude(a => a.Store)
                .Include(r => r.AnalysisRuns)
                    .ThenInclude(a => a.ChannelResults)
                .AsSplitQuery() // Evita explosión de joins
                .FirstOrDefaultAsync(r => r.Id == reportId);
        });
    }

    /// <summary>
    /// Exporta el histórico consolidado especificado a un libro Excel (.xlsx).
    /// </summary>
    public async Task ExportToExcelAsync(int reportId, string filePath)
    {
        try
        {
            var report = await GetConsolidatedReportWithDetailsAsync(reportId);

            if (report == null)
            {
                throw new NotFoundException($"Reporte con ID {reportId} no encontrado");
            }

            _logger.LogInformation("Generando reporte consolidado Excel '{ReportName}' en {FilePath}", report.Name, filePath);

            using var workbook = new XLWorkbook();

            var summarySheet = workbook.Worksheets.Add("Resumen");
            AddSummarySheet(summarySheet, report);

            var detailSheet = workbook.Worksheets.Add("Detalle por Canal");
            AddDetailSheet(detailSheet, report);

            workbook.SaveAs(filePath);
            _logger.LogInformation("Reporte consolidado exportado correctamente a {FilePath}", filePath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al exportar reporte consolidado a {FilePath}", filePath);
            throw;
        }
    }

    private void AddSummarySheet(IXLWorksheet sheet, ConsolidatedReportEntity report)
    {
        try 
        {
            // Encabezado del reporte
            sheet.Cell(1, 1).Value = "Histórico Consolidado";
            sheet.Cell(1, 1).Style.Font.Bold = true;
            sheet.Cell(1, 1).Style.Font.FontSize = 16;
            
            sheet.Cell(3, 1).Value = "Nombre:";
            sheet.Cell(3, 2).Value = report.Name;
            
            sheet.Cell(4, 1).Value = "Período:";
            sheet.Cell(4, 2).Value = $"{report.PeriodStart:dd/MM/yyyy} - {report.PeriodEnd:dd/MM/yyyy}";
            
            sheet.Cell(5, 1).Value = "Fecha Generación:";
            sheet.Cell(5, 2).Value = report.CreatedAt;
            
            sheet.Cell(6, 1).Value = "Total Tiendas:";
            sheet.Cell(6, 2).Value = report.TotalStores;
            
            sheet.Cell(7, 1).Value = "Total Canales:";
            sheet.Cell(7, 2).Value = report.TotalChannels;
            
            sheet.Cell(8, 1).Value = "Promedio Retención:";
            sheet.Cell(8, 2).Value = $"{report.AvgRetentionDays:F1} días";
            
            if (!string.IsNullOrEmpty(report.Notes))
            {
                sheet.Cell(10, 1).Value = "Notas:";
                sheet.Cell(10, 2).Value = report.Notes;
            }
            
            // Tabla de tiendas
            int row = 13;
            sheet.Cell(row, 1).Value = "Tienda";
            sheet.Cell(row, 2).Value = "Fecha Análisis";
            sheet.Cell(row, 3).Value = "Canales Válidos";
            sheet.Cell(row, 4).Value = "Total Canales";
            sheet.Cell(row, 5).Value = "Retención Promedio";
            sheet.Cell(row, 6).Value = "Continuidad";
            sheet.Cell(row, 7).Value = "Modo";
            sheet.Cell(row, 8).Value = "Tipo";
            
            var headerRange = sheet.Range(row, 1, row, 8);
            headerRange.Style.Font.Bold = true;
            headerRange.Style.Fill.BackgroundColor = XLColor.LightBlue;
            
            foreach (var analysis in report.AnalysisRuns.OrderBy(a => a.Store?.Name ?? "Desconocida"))
            {
                row++;
                sheet.Cell(row, 1).Value = analysis.Store?.Name ?? "N/A";
                sheet.Cell(row, 2).Value = analysis.StartTime.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
                sheet.Cell(row, 3).Value = analysis.ValidChannels;
                sheet.Cell(row, 4).Value = analysis.TotalChannels;
                sheet.Cell(row, 5).Value = $"{analysis.AvgRetentionDays:F1}d";
                sheet.Cell(row, 6).Value = analysis.AvgContinuityPercentage.HasValue ? $"{analysis.AvgContinuityPercentage.Value:F0}%" : "100%";
                sheet.Cell(row, 7).Value = VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.ToDisplay(analysis.IntegrityMode ?? VideoRetentionPro.Domain.Enums.IntegrityAnalysisMode.SmartContinuity);
                sheet.Cell(row, 8).Value = analysis.AnalysisType;
            }

            sheet.Columns(1, 8).AdjustToContents(1, Math.Min(Math.Max(1, row), 250));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al construir la hoja Resumen del reporte consolidado");
            throw;
        }
    }

    private void AddDetailSheet(IXLWorksheet sheet, ConsolidatedReportEntity report)
    {
        try 
        {
            // Headers con Fecha y Hora separadas para Primer Clip y Último Clip
            sheet.Cell(1, 1).Value = "Tienda";
            sheet.Cell(1, 2).Value = "Fecha Análisis";
            sheet.Cell(1, 3).Value = "Canal";
            sheet.Cell(1, 4).Value = "Nombre Cámara";
            sheet.Cell(1, 5).Value = "Fecha Primer Clip";
            sheet.Cell(1, 6).Value = "Hora Primer Clip";
            sheet.Cell(1, 7).Value = "Fecha Último Clip";
            sheet.Cell(1, 8).Value = "Hora Último Clip";
            sheet.Cell(1, 9).Value = "Días Retención";
            sheet.Cell(1, 10).Value = "Continuidad %";
            sheet.Cell(1, 11).Value = "Días Reales";
            sheet.Cell(1, 12).Value = "Estado";
            sheet.Cell(1, 13).Value = "Integridad / Lagunas";
            sheet.Cell(1, 14).Value = "Método";
            
            var headerRange = sheet.Range(1, 1, 1, 14);
            headerRange.Style.Font.Bold = true;
            headerRange.Style.Fill.BackgroundColor = XLColor.LightBlue;
            
            int row = 2;
            foreach (var analysis in report.AnalysisRuns.OrderBy(a => a.Store?.Name ?? "Desconocida"))
            {
                var storeName = analysis.Store?.Name ?? "N/A";
                var analysisDateText = analysis.StartTime.ToLocalTime().ToString("dd/MM/yyyy");
                
                // Solo exportar canales aprobados
                foreach (var channel in analysis.ChannelResults.Where(c => c.IsApproved).OrderBy(c => c.ChannelNumber))
                {
                    bool hasFirstClip = channel.FirstClipDate.HasValue && channel.FirstClipDate.Value != DateTime.MinValue;
                    bool hasLastClip = channel.LastClipDate.HasValue && channel.LastClipDate.Value != DateTime.MinValue;

                    sheet.Cell(row, 1).Value = storeName;
                    sheet.Cell(row, 2).Value = analysisDateText;
                    sheet.Cell(row, 3).Value = channel.ChannelNumber;
                    sheet.Cell(row, 4).Value = channel.ChannelName ?? "";
                    sheet.Cell(row, 5).Value = hasFirstClip ? channel.FirstClipDate!.Value.ToString("dd/MM/yyyy") : "N/A";
                    sheet.Cell(row, 6).Value = hasFirstClip ? channel.FirstClipDate!.Value.ToString("HH:mm:ss") : "N/A";
                    sheet.Cell(row, 7).Value = hasLastClip ? channel.LastClipDate!.Value.ToString("dd/MM/yyyy") : "N/A";
                    sheet.Cell(row, 8).Value = hasLastClip ? channel.LastClipDate!.Value.ToString("HH:mm:ss") : "N/A";
                    sheet.Cell(row, 9).Value = channel.RetentionDays;
                    sheet.Cell(row, 10).Value = channel.ContinuityPercentage.HasValue ? $"{channel.ContinuityPercentage.Value:F0}%" : "100%";
                    sheet.Cell(row, 11).Value = channel.RecordedDays.HasValue ? channel.RecordedDays.Value : channel.RetentionDays;
                    sheet.Cell(row, 12).Value = channel.Status;
                    sheet.Cell(row, 13).Value = !string.IsNullOrEmpty(channel.DetectedGapsSummary) ? channel.DetectedGapsSummary : (channel.ContinuityStatus ?? "OK");
                    sheet.Cell(row, 14).Value = channel.MethodUsed;
                    row++;
                }
            }

            sheet.Columns(1, 14).AdjustToContents(1, Math.Min(Math.Max(1, row - 1), 250));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error al construir la hoja Detalle del reporte consolidado");
            throw;
        }
    }
}
