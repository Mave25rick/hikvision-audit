using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.Extensions.Logging;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Interfaces;

namespace VideoRetentionPro.Application.Security;

/// <summary>
/// Implementación de INvrUserExportService utilizando ClosedXML para
/// generar reportes ejecutivos y técnicos de auditoría de identidades NVR.
/// </summary>
public class NvrUserExportService : INvrUserExportService
{
    private readonly ILogger<NvrUserExportService> _logger;

    public NvrUserExportService(ILogger<NvrUserExportService> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public byte[] GenerateExcelReport(
        IEnumerable<NvrUserAccountEntity> users,
        string? storeFilterName = null,
        string? roleFilter = null,
        string? statusFilter = null,
        string? dateFilterDescription = null,
        string? generatedBy = null)
    {
        var usersList = users?.ToList() ?? new List<NvrUserAccountEntity>();

        using var workbook = new XLWorkbook();

        // 1. Hoja principal: Detalle de Cuentas y Auditoría
        BuildDetailsSheet(workbook, usersList, storeFilterName, roleFilter, statusFilter, dateFilterDescription, generatedBy);

        // 2. Hoja secundaria: Resumen Ejecutivo y Estadísticas (incluyendo cuentas creadas por mes)
        BuildSummarySheet(workbook, usersList, storeFilterName, roleFilter, statusFilter, dateFilterDescription, generatedBy);

        using var memoryStream = new MemoryStream();
        workbook.SaveAs(memoryStream);
        return memoryStream.ToArray();
    }

    /// <inheritdoc />
    public async Task ExportToFileAsync(
        string filePath,
        IEnumerable<NvrUserAccountEntity> users,
        string? storeFilterName = null,
        string? roleFilter = null,
        string? statusFilter = null,
        string? dateFilterDescription = null,
        string? generatedBy = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("La ruta de archivo no puede ser nula o vacía.", nameof(filePath));

        var usersList = users as List<NvrUserAccountEntity> ?? users?.ToList() ?? new List<NvrUserAccountEntity>();

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            using var workbook = new XLWorkbook();
            BuildDetailsSheet(workbook, usersList, storeFilterName, roleFilter, statusFilter, dateFilterDescription, generatedBy);
            BuildSummarySheet(workbook, usersList, storeFilterName, roleFilter, statusFilter, dateFilterDescription, generatedBy);
            using var fileStream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None);
            workbook.SaveAs(fileStream);
        }, ct);

        _logger.LogInformation("Reporte de auditoría de usuarios NVR exportado exitosamente a {path} ({count} cuentas)", filePath, usersList.Count);
    }

    #region Hoja 1: Detalle de Cuentas

    /// <summary>
    /// Construye la hoja principal con el inventario detallado de cuentas, permisos por canal y trazabilidad.
    /// </summary>
    private void BuildDetailsSheet(
        IXLWorkbook workbook,
        List<NvrUserAccountEntity> users,
        string? storeFilterName,
        string? roleFilter,
        string? statusFilter,
        string? dateFilterDescription,
        string? generatedBy)
    {
        var ws = workbook.Worksheets.Add("Cuentas y Auditoría");
        ws.ShowGridLines = true;

        var headerColor = XLColor.FromHtml("#1E293B"); // Slate 800 corporativo
        var accentColor = XLColor.FromHtml("#0284C7"); // Sky 600

        // Banner de título
        ws.Cell(1, 1).Value = "AUDITORÍA CENTRAL DE IDENTIDADES Y CUENTAS NVR";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        ws.Cell(1, 1).Style.Font.FontColor = headerColor;

        string subheader = $"Generado: {DateTime.Now:dd/MM/yyyy HH:mm:ss} | Por: {generatedBy ?? "Administrador"} " +
                           $"| Sucursal: {storeFilterName ?? "Todas"} | Rol: {roleFilter ?? "Todos"} " +
                           $"| Estado: {statusFilter ?? "Todos"} | Período: {dateFilterDescription ?? "Todas las fechas"} " +
                           $"| Total Registros: {users.Count}";

        ws.Cell(2, 1).Value = subheader;
        ws.Cell(2, 1).Style.Font.Italic = true;
        ws.Cell(2, 1).Style.Font.FontSize = 9;
        ws.Cell(2, 1).Style.Font.FontColor = XLColor.FromHtml("#64748B");

        // Encabezados de tabla
        int headerRow = 4;
        var headers = new[]
        {
            "Sucursal / Tienda",
            "IP Grabador",
            "ID NVR",
            "Nombre de Usuario",
            "Nivel / Rol",
            "Estado de Identidad",
            "Canales Permitidos",
            "En Vivo",
            "Reproducción",
            "Logs",
            "Fecha Creación NVR",
            "Creado por (NVR)",
            "IP Origen Creación",
            "Detectado en Auditoría",
            "Última Vez Visto",
            "Notas / Observaciones"
        };

        for (int i = 0; i < headers.Length; i++)
        {
            var cell = ws.Cell(headerRow, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontSize = 10;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Fill.BackgroundColor = headerColor;
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        }
        ws.Row(headerRow).Height = 24;

        // Filas de datos
        int row = headerRow + 1;
        var zebraBg = XLColor.FromHtml("#F8FAFC");
        var authorizedBg = XLColor.FromHtml("#DCFCE7"); // Verde suave
        var authorizedFg = XLColor.FromHtml("#15803D");
        var suspiciousBg = XLColor.FromHtml("#FEE2E2"); // Rojo suave
        var suspiciousFg = XLColor.FromHtml("#B91C1C");
        var retiredBg = XLColor.FromHtml("#F1F5F9"); // Gris suave
        var retiredFg = XLColor.FromHtml("#64748B");

        foreach (var u in users)
        {
            ws.Cell(row, 1).Value = u.Store?.Name ?? u.StoreId;
            ws.Cell(row, 2).Value = u.Store?.Ip ?? "";
            ws.Cell(row, 3).Value = u.NvrUserId;
            ws.Cell(row, 4).Value = u.UserName;
            ws.Cell(row, 4).Style.Font.Bold = true;
            ws.Cell(row, 5).Value = u.UserLevel;

            // Estado con badge
            var statusCell = ws.Cell(row, 6);
            if (u.IsRetired)
            {
                statusCell.Value = "Retirado";
                statusCell.Style.Fill.BackgroundColor = retiredBg;
                statusCell.Style.Font.FontColor = retiredFg;
            }
            else if (u.IsAuthorized)
            {
                statusCell.Value = "Autorizado";
                statusCell.Style.Fill.BackgroundColor = authorizedBg;
                statusCell.Style.Font.FontColor = authorizedFg;
                statusCell.Style.Font.Bold = true;
            }
            else
            {
                statusCell.Value = "Usuario Temporal";
                statusCell.Style.Fill.BackgroundColor = suspiciousBg;
                statusCell.Style.Font.FontColor = suspiciousFg;
                statusCell.Style.Font.Bold = true;
            }
            statusCell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

            ws.Cell(row, 7).Value = FormatChannels(u.AllowedChannels, u.UserLevel);
            ws.Cell(row, 8).Value = u.AllowLive ? "Sí" : "No";
            ws.Cell(row, 9).Value = u.AllowPlayback ? "Sí" : "No";
            ws.Cell(row, 10).Value = u.AllowLogSearch ? "Sí" : "No";

            // Centrar permisos booleanos
            ws.Range(row, 8, row, 10).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

            // Fechas (nunca mezclar fecha de creación en grabador con fecha de detección de auditoría)
            bool isFactoryAdmin = u.NvrUserId == 1 ||
                                  string.Equals(u.UserName, "admin", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(u.UserName, "administrator", StringComparison.OrdinalIgnoreCase);

            ws.Cell(row, 11).Value = u.CreatedAtOnDevice.HasValue
                ? u.CreatedAtOnDevice.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm")
                : (isFactoryAdmin ? "Cuenta de fábrica" : "Sin log en NVR");
            ws.Cell(row, 11).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

            ws.Cell(row, 12).Value = string.IsNullOrWhiteSpace(u.CreatedByDeviceUser) ? "-" : u.CreatedByDeviceUser;
            ws.Cell(row, 13).Value = string.IsNullOrWhiteSpace(u.CreatedFromIp) ? "-" : u.CreatedFromIp;

            ws.Cell(row, 14).Value = u.FirstDetectedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
            ws.Cell(row, 14).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

            ws.Cell(row, 15).Value = u.LastSeenAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
            ws.Cell(row, 15).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

            ws.Cell(row, 16).Value = u.Notes ?? "";

            // Zebra banding en celdas normales
            if (row % 2 == 0)
            {
                for (int col = 1; col <= headers.Length; col++)
                {
                    if (col != 6) // Preservar color de estado
                    {
                        ws.Cell(row, col).Style.Fill.BackgroundColor = zebraBg;
                    }
                }
            }

            row++;
        }

        // Bordes finos
        if (users.Count > 0)
        {
            var dataRange = ws.Range(headerRow, 1, row - 1, headers.Length);
            dataRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
            dataRange.Style.Border.InsideBorderColor = XLColor.FromHtml("#E2E8F0");
            dataRange.Style.Border.OutsideBorder = XLBorderStyleValues.Medium;
            dataRange.Style.Border.OutsideBorderColor = headerColor;

            // Auto-filtro en la cabecera
            ws.Range(headerRow, 1, row - 1, headers.Length).SetAutoFilter();
        }

        // Autoajustar anchos de columnas
        ws.Columns(1, headers.Length).AdjustToContents(10, 45);
    }

    private static string FormatChannels(string allowedChannels, string userLevel)
    {
        if (string.Equals(userLevel, "Administrator", StringComparison.OrdinalIgnoreCase) || allowedChannels == "*")
            return "Todas (*)";
        if (string.IsNullOrWhiteSpace(allowedChannels) || allowedChannels == "0" || allowedChannels.Equals("none", StringComparison.OrdinalIgnoreCase))
            return "Sin cámaras";
        return allowedChannels;
    }

    #endregion

    #region Hoja 2: Resumen y Estadísticas

    /// <summary>
    /// Construye la hoja ejecutiva con métricas agregadas por estado, evolución mensual, rol y sucursal.
    /// </summary>
    private void BuildSummarySheet(
        IXLWorkbook workbook,
        List<NvrUserAccountEntity> users,
        string? storeFilterName,
        string? roleFilter,
        string? statusFilter,
        string? dateFilterDescription,
        string? generatedBy)
    {
        var ws = workbook.Worksheets.Add("Resumen y Estadísticas");
        ws.ShowGridLines = true;

        var headerColor = XLColor.FromHtml("#1E293B"); // Slate 800
        var subHeaderColor = XLColor.FromHtml("#334155"); // Slate 700
        var accentBlue = XLColor.FromHtml("#2563EB"); // Blue 600

        // Título del reporte ejecutivo
        ws.Cell(1, 1).Value = "RESUMEN EJECUTIVO DE IDENTIDADES CCTV";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        ws.Cell(1, 1).Style.Font.FontColor = headerColor;

        ws.Cell(2, 1).Value = $"Fecha de Emisión: {DateTime.Now:dd/MM/yyyy HH:mm:ss} | Generado por: {generatedBy ?? "Administrador Central"}";
        ws.Cell(2, 1).Style.Font.Italic = true;
        ws.Cell(2, 1).Style.Font.FontSize = 9;
        ws.Cell(2, 1).Style.Font.FontColor = XLColor.FromHtml("#64748B");

        // Bloque de Parámetros y Filtros
        int row = 4;
        ws.Cell(row, 1).Value = "PARÁMETROS DEL REPORTE";
        ws.Cell(row, 1).Style.Font.Bold = true;
        ws.Cell(row, 1).Style.Font.FontSize = 10;
        ws.Cell(row, 1).Style.Font.FontColor = subHeaderColor;
        row++;

        void AddParamRow(string label, string value)
        {
            ws.Cell(row, 1).Value = label;
            ws.Cell(row, 1).Style.Font.Bold = true;
            ws.Cell(row, 1).Style.Font.FontColor = XLColor.FromHtml("#475569");
            ws.Cell(row, 2).Value = value;
            ws.Cell(row, 2).Style.Font.FontColor = XLColor.FromHtml("#1E293B");
            row++;
        }

        AddParamRow("Sucursal Evaluada:", storeFilterName ?? "Todas las Sucursales");
        AddParamRow("Filtro de Rol:", roleFilter ?? "Todos los Roles");
        AddParamRow("Filtro de Estado:", statusFilter ?? "Todas las Cuentas");
        AddParamRow("Criterio Temporal:", dateFilterDescription ?? "Todas las fechas registradas");
        AddParamRow("Total Cuentas Analizadas:", users.Count.ToString("N0"));
        AddParamRow("Total Sucursales Involucradas:", users.Select(u => u.StoreId).Distinct().Count().ToString("N0"));

        // Sección 1: Resumen por estado de identidad
        row += 2;
        ws.Cell(row, 1).Value = "1. DISTRIBUCIÓN POR ESTADO DE IDENTIDAD";
        ws.Cell(row, 1).Style.Font.Bold = true;
        ws.Cell(row, 1).Style.Font.FontSize = 11;
        ws.Cell(row, 1).Style.Font.FontColor = subHeaderColor;
        row++;

        int totalAll = users.Count;
        int countAuthorized = users.Count(u => u.IsAuthorized && !u.IsRetired);
        int countSuspicious = users.Count(u => !u.IsAuthorized && !u.IsRetired);
        int countRetired = users.Count(u => u.IsRetired);
        int totalActive = countAuthorized + countSuspicious;

        var statHeaders = new[] { "Estado de la Cuenta", "Cantidad", "% del Total" };
        for (int i = 0; i < statHeaders.Length; i++)
        {
            var c = ws.Cell(row, i + 1);
            c.Value = statHeaders[i];
            c.Style.Font.Bold = true;
            c.Style.Font.FontColor = XLColor.White;
            c.Style.Fill.BackgroundColor = subHeaderColor;
            c.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        }
        row++;

        void AddStatRow(string label, int count, XLColor? textColor = null, bool bold = false)
        {
            ws.Cell(row, 1).Value = label;
            if (bold) ws.Cell(row, 1).Style.Font.Bold = true;
            if (textColor != null) ws.Cell(row, 1).Style.Font.FontColor = textColor;

            ws.Cell(row, 2).Value = count;
            ws.Cell(row, 2).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            if (bold) ws.Cell(row, 2).Style.Font.Bold = true;

            double pct = totalAll > 0 ? (double)count / totalAll : 0.0;
            ws.Cell(row, 3).Value = pct;
            ws.Cell(row, 3).Style.NumberFormat.Format = "0.0%";
            ws.Cell(row, 3).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            if (bold) ws.Cell(row, 3).Style.Font.Bold = true;

            row++;
        }

        AddStatRow("Cuentas Autorizadas (Lista Blanca)", countAuthorized, XLColor.FromHtml("#15803D"), true);
        AddStatRow("Usuarios Temporales (No Homologados)", countSuspicious, XLColor.FromHtml("#B91C1C"), true);
        AddStatRow("Cuentas Retiradas / Borradas", countRetired, XLColor.FromHtml("#64748B"));
        AddStatRow("Total Cuentas Activas", totalActive, null, true);
        AddStatRow("Gran Total Analizado", totalAll, null, true);

        // Sección 2: Evolución mensual de cuentas
        row += 2;
        ws.Cell(row, 1).Value = "2. CUENTAS CREADAS POR MES (CREACIÓN REAL EN NVR VS DETECCIÓN EN AUDITORÍA)";
        ws.Cell(row, 1).Style.Font.Bold = true;
        ws.Cell(row, 1).Style.Font.FontSize = 11;
        ws.Cell(row, 1).Style.Font.FontColor = subHeaderColor;
        row++;

        var monthHeaders = new[] { "Período (Año-Mes)", "Mes", "Total Cuentas", "Con Log Creación NVR", "Sin Log (Por Detección)", "Autorizadas", "Temporales", "Retiradas", "% del Total" };
        for (int i = 0; i < monthHeaders.Length; i++)
        {
            var c = ws.Cell(row, i + 1);
            c.Value = monthHeaders[i];
            c.Style.Font.Bold = true;
            c.Style.Font.FontColor = XLColor.White;
            c.Style.Fill.BackgroundColor = subHeaderColor;
            c.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        }
        row++;

        var monthlyGroups = users
            .GroupBy(u =>
            {
                var dt = (u.CreatedAtOnDevice ?? u.FirstDetectedAt).ToLocalTime();
                return new { Year = dt.Year, Month = dt.Month };
            })
            .OrderByDescending(g => g.Key.Year)
            .ThenByDescending(g => g.Key.Month)
            .ToList();

        if (monthlyGroups.Count == 0)
        {
            ws.Cell(row, 1).Value = "No hay registros disponibles para el criterio seleccionado.";
            ws.Range(row, 1, row, monthHeaders.Length).Merge().Style.Font.Italic = true;
            row++;
        }
        else
        {
            var culture = new CultureInfo("es-ES");
            int denom = totalAll;
            foreach (var mg in monthlyGroups)
            {
                var sampleDate = new DateTime(mg.Key.Year, mg.Key.Month, 1);
                string periodCode = sampleDate.ToString("yyyy-MM");
                string monthName = sampleDate.ToString("MMMM yyyy", culture);

                int mTotal = mg.Count();
                int mExactCreation = mg.Count(u => u.CreatedAtOnDevice.HasValue);
                int mFallbackDetection = mTotal - mExactCreation;
                int mAuth = mg.Count(u => u.IsAuthorized && !u.IsRetired);
                int mSusp = mg.Count(u => !u.IsAuthorized && !u.IsRetired);
                int mRet = mg.Count(u => u.IsRetired);
                double mPct = denom > 0 ? (double)mTotal / denom : 0.0;

                ws.Cell(row, 1).Value = periodCode;
                ws.Cell(row, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                ws.Cell(row, 1).Style.Font.Bold = true;

                ws.Cell(row, 2).Value = monthName;

                ws.Cell(row, 3).Value = mTotal;
                ws.Cell(row, 3).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                ws.Cell(row, 3).Style.Font.Bold = true;

                ws.Cell(row, 4).Value = mExactCreation;
                ws.Cell(row, 4).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;

                ws.Cell(row, 5).Value = mFallbackDetection;
                ws.Cell(row, 5).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                ws.Cell(row, 5).Style.Font.FontColor = XLColor.FromHtml("#64748B");

                ws.Cell(row, 6).Value = mAuth;
                ws.Cell(row, 6).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                ws.Cell(row, 6).Style.Font.FontColor = XLColor.FromHtml("#15803D");

                ws.Cell(row, 7).Value = mSusp;
                ws.Cell(row, 7).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                ws.Cell(row, 7).Style.Font.FontColor = XLColor.FromHtml("#B91C1C");

                ws.Cell(row, 8).Value = mRet;
                ws.Cell(row, 8).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                ws.Cell(row, 8).Style.Font.FontColor = XLColor.FromHtml("#64748B");

                ws.Cell(row, 9).Value = mPct;
                ws.Cell(row, 9).Style.NumberFormat.Format = "0.0%";
                ws.Cell(row, 9).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;

                row++;
            }
        }

        // Sección 3: Distribución por rol
        row += 2;
        ws.Cell(row, 1).Value = "3. DISTRIBUCIÓN POR ROL / NIVEL DE PRIVILEGIO";
        ws.Cell(row, 1).Style.Font.Bold = true;
        ws.Cell(row, 1).Style.Font.FontSize = 11;
        ws.Cell(row, 1).Style.Font.FontColor = subHeaderColor;
        row++;

        var roleHeaders = new[] { "Rol / Nivel", "Total Cuentas", "Autorizadas", "Temporales", "% del Total" };
        for (int i = 0; i < roleHeaders.Length; i++)
        {
            var c = ws.Cell(row, i + 1);
            c.Value = roleHeaders[i];
            c.Style.Font.Bold = true;
            c.Style.Font.FontColor = XLColor.White;
            c.Style.Fill.BackgroundColor = subHeaderColor;
            c.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        }
        row++;

        var roleGroups = users
            .GroupBy(u => string.IsNullOrWhiteSpace(u.UserLevel) ? "Sin Rol" : u.UserLevel)
            .OrderByDescending(g => g.Count())
            .ToList();

        foreach (var rg in roleGroups)
        {
            int rTotal = rg.Count();
            int rAuth = rg.Count(u => u.IsAuthorized && !u.IsRetired);
            int rSusp = rg.Count(u => !u.IsAuthorized && !u.IsRetired);
            double rPct = totalAll > 0 ? (double)rTotal / totalAll : 0.0;

            ws.Cell(row, 1).Value = rg.Key;
            ws.Cell(row, 1).Style.Font.Bold = true;

            ws.Cell(row, 2).Value = rTotal;
            ws.Cell(row, 2).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;

            ws.Cell(row, 3).Value = rAuth;
            ws.Cell(row, 3).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            ws.Cell(row, 3).Style.Font.FontColor = XLColor.FromHtml("#15803D");

            ws.Cell(row, 4).Value = rSusp;
            ws.Cell(row, 4).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            if (rSusp > 0)
            {
                ws.Cell(row, 4).Style.Font.FontColor = XLColor.FromHtml("#B91C1C");
                ws.Cell(row, 4).Style.Font.Bold = true;
            }

            ws.Cell(row, 5).Value = rPct;
            ws.Cell(row, 5).Style.NumberFormat.Format = "0.0%";
            ws.Cell(row, 5).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;

            row++;
        }

        // Sección 4: Resumen por sucursal
        row += 2;
        ws.Cell(row, 1).Value = "4. RESUMEN POR SUCURSAL / GRABADOR";
        ws.Cell(row, 1).Style.Font.Bold = true;
        ws.Cell(row, 1).Style.Font.FontSize = 11;
        ws.Cell(row, 1).Style.Font.FontColor = subHeaderColor;
        row++;

        var storeHeaders = new[] { "Sucursal", "IP Grabador", "Total Cuentas", "Autorizadas", "Temporales", "Retiradas" };
        for (int i = 0; i < storeHeaders.Length; i++)
        {
            var c = ws.Cell(row, i + 1);
            c.Value = storeHeaders[i];
            c.Style.Font.Bold = true;
            c.Style.Font.FontColor = XLColor.White;
            c.Style.Fill.BackgroundColor = subHeaderColor;
            c.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        }
        row++;

        var storeGroups = users
            .GroupBy(u => u.Store?.Name ?? u.StoreId)
            .OrderBy(g => g.Key)
            .ToList();

        foreach (var sg in storeGroups)
        {
            var first = sg.First();
            int sTotal = sg.Count();
            int sAuth = sg.Count(u => u.IsAuthorized && !u.IsRetired);
            int sSusp = sg.Count(u => !u.IsAuthorized && !u.IsRetired);
            int sRet = sg.Count(u => u.IsRetired);

            ws.Cell(row, 1).Value = sg.Key;
            ws.Cell(row, 1).Style.Font.Bold = true;

            ws.Cell(row, 2).Value = first.Store?.Ip ?? "-";

            ws.Cell(row, 3).Value = sTotal;
            ws.Cell(row, 3).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;

            ws.Cell(row, 4).Value = sAuth;
            ws.Cell(row, 4).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            ws.Cell(row, 4).Style.Font.FontColor = XLColor.FromHtml("#15803D");

            ws.Cell(row, 5).Value = sSusp;
            ws.Cell(row, 5).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            if (sSusp > 0)
            {
                ws.Cell(row, 5).Style.Font.FontColor = XLColor.FromHtml("#B91C1C");
                ws.Cell(row, 5).Style.Font.Bold = true;
            }

            ws.Cell(row, 6).Value = sRet;
            ws.Cell(row, 6).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            ws.Cell(row, 6).Style.Font.FontColor = XLColor.FromHtml("#64748B");

            row++;
        }

        ws.Columns(1, 7).AdjustToContents(10, 45);
    }

    #endregion
}
