using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VideoRetentionPro.Domain.Entities;

namespace VideoRetentionPro.Domain.Interfaces;

/// <summary>
/// Servicio de exportación y generación de reportes ejecutivos y técnicos
/// de cuentas de usuarios de grabadores NVR en formato Microsoft Excel (.xlsx).
/// </summary>
public interface INvrUserExportService
{
    /// <summary>
    /// Genera un libro Excel en memoria con dos hojas:
    /// 1. "Cuentas y Auditoría": detalle tabular de todas las cuentas con permisos, IP de origen y trazabilidad.
    /// 2. "Resumen y Estadísticas": KPIs, cuentas creadas por mes, distribución por rol y por sucursal.
    /// </summary>
    byte[] GenerateExcelReport(
        IEnumerable<NvrUserAccountEntity> users,
        string? storeFilterName = null,
        string? roleFilter = null,
        string? statusFilter = null,
        string? dateFilterDescription = null,
        string? generatedBy = null);

    /// <summary>
    /// Genera y guarda directamente el archivo Excel en la ruta especificada.
    /// </summary>
    Task ExportToFileAsync(
        string filePath,
        IEnumerable<NvrUserAccountEntity> users,
        string? storeFilterName = null,
        string? roleFilter = null,
        string? statusFilter = null,
        string? dateFilterDescription = null,
        string? generatedBy = null,
        CancellationToken ct = default);
}
