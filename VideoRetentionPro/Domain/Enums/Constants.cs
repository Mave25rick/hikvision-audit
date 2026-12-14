using System;

namespace VideoRetentionPro.Domain.Enums;

/// <summary>
/// Constantes centralizadas para estados, métodos de búsqueda y categorías.
/// Evita hardcodear strings en múltiples lugares de la aplicación.
/// </summary>
public static class ChannelStatus
{
    public const string OK = "OK";
    public const string NoVideo = "NO VIDEO";
    public const string NoRecordings = "Sin grabaciones";
    public const string ConnectionError = "Connection Error";
    public const string ProcessingError = "Processing Error";
    public const string AnalysisError = "Error de análisis";
    public const string SuspiciousDate = "Fecha sospechosa";
    public const string ClockResetError = "Error de reloj resetado";
    public const string RecordingStopped = "Grabación detenida";
    public const string GapsDetected = "Con lagunas";
}

/// <summary>
/// Modos de análisis para la verificación de continuidad e integridad de grabaciones.
/// </summary>
public static class IntegrityAnalysisMode
{
    public const string Fast = "Fast";
    public const string SmartContinuity = "SmartContinuity";
    public const string DeepAudit = "DeepAudit";

    public const string DisplayFast = "Rápido (Antigüedad)";
    public const string DisplaySmartContinuity = "Continuidad Inteligente (Recomendado)";
    public const string DisplayDeepAudit = "Auditoría Profunda (Día a Día)";

    public static string ToDisplay(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode)) return DisplaySmartContinuity;
        if (string.Equals(mode, Fast, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(mode, DisplayFast, StringComparison.OrdinalIgnoreCase))
            return DisplayFast;
        if (string.Equals(mode, DeepAudit, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(mode, DisplayDeepAudit, StringComparison.OrdinalIgnoreCase) ||
            mode.Contains("Profunda", StringComparison.OrdinalIgnoreCase) ||
            mode.Contains("Día a Día", StringComparison.OrdinalIgnoreCase) ||
            mode.Contains("Dia a Dia", StringComparison.OrdinalIgnoreCase))
            return DisplayDeepAudit;
        return DisplaySmartContinuity;
    }

    public static string FromDisplay(string? display)
    {
        if (string.IsNullOrWhiteSpace(display)) return SmartContinuity;
        if (string.Equals(display, DisplayFast, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(display, Fast, StringComparison.OrdinalIgnoreCase))
            return Fast;
        if (string.Equals(display, DisplayDeepAudit, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(display, DeepAudit, StringComparison.OrdinalIgnoreCase) ||
            display.Contains("Profunda", StringComparison.OrdinalIgnoreCase) ||
            display.Contains("Día a Día", StringComparison.OrdinalIgnoreCase) ||
            display.Contains("Dia a Dia", StringComparison.OrdinalIgnoreCase))
            return DeepAudit;
        return SmartContinuity;
    }
}

/// <summary>
/// Estados descriptivos de continuidad del canal.
/// </summary>
public static class ContinuityStatus
{
    public const string Continuous = "Continua (100%)";
    public const string Good = "Buena (>90%)";
    public const string GapsDetected = "Con lagunas";
    public const string CriticalGaps = "Lagunas críticas (<75%)";
    public const string Stopped = "Grabación detenida";
    public const string Unknown = "No evaluada";
}


/// <summary>
/// Constantes para métodos de búsqueda utilizados en el análisis de grabaciones.
/// </summary>
public static class SearchMethods
{
    public const string RangeSearchWide = "búsqueda-rango-amplio";
    public const string BinarySearch = "búsqueda-binaria";
    public const string MonthlySearchComplete = "búsqueda-mensual-completa";
    public const string ActiveCycleBisection = "bisección-ciclo-activo";
    public const string ActiveCycleOrphanSkipped = "ciclo-activo (clip aislado omitido)";
    public const string ExtendedRangeBisection = "bisección-rango-extendido";
    public const string NoResults = "sin-resultados";
    
    public static string GetMonthlySearch(DateTime date) => $"mensual-{date:yyyy-MM}";
}

/// <summary>
/// Categorías de retención de grabaciones para clasificación y reportes.
/// </summary>
public static class RetentionCategory
{
    public const string LessThanWeek = "Menos de 1 semana";
    public const string OneToFourWeeks = "1-4 semanas";
    public const string OneToThreeMonths = "1-3 meses";
    public const string ThreeToSixMonths = "3-6 meses";
    public const string SixToTwelveMonths = "6-12 meses";
    public const string OneToTwoYears = "1-2 años";
    public const string MoreThanTwoYears = "Más de 2 años";

    /// <summary>
    /// Obtiene la categoría de retención basada en días.
    /// </summary>
    public static string GetCategory(int days)
    {
        return days switch
        {
            < 7 => LessThanWeek,
            < 30 => OneToFourWeeks,
            < 90 => OneToThreeMonths,
            < 180 => ThreeToSixMonths,
            < 365 => SixToTwelveMonths,
            < 730 => OneToTwoYears,
            _ => MoreThanTwoYears
        };
    }
}

/// <summary>
/// Constantes de validación de fechas de retención.
/// </summary>
public static class RetentionValidation
{
    /// <summary>
    /// Máximo número de días razonables de retención (10 años).
    /// </summary>
    public const int MaxReasonableDays = 3650;

    /// <summary>
    /// Fecha mínima válida para grabaciones (1 de enero del 2000).
    /// </summary>
    public static readonly DateTime MinValidDate = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// Valida que el período de retención esté dentro de rangos razonables.
    /// </summary>
    public static bool IsValidRetentionPeriod(int retentionDays)
    {
        return retentionDays >= 0 && retentionDays <= MaxReasonableDays;
    }

    /// <summary>
    /// Valida que una fecha de grabación esté dentro de rangos razonables.
    /// </summary>
    public static bool IsValidRecordingDate(DateTime date)
    {
        var maxValidDate = DateTime.UtcNow.AddDays(1);

        if (date < MinValidDate)
            return false;

        if (date > maxValidDate)
            return false;

        return true;
    }
}
