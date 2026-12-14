using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Domain.DTOs;
using System;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Exceptions;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace VideoRetentionPro.Domain.Interfaces;

/// <summary>
/// Interfaz para el análisis de retención de grabaciones en tiendas con NVRs Hikvision.
/// Maneja el procesamiento de tiendas individuales y la coordinación del análisis.
/// </summary>
public interface IRetentionAnalyzer
{
    /// <summary>
    /// Analiza una tienda específica y devuelve los resultados junto con la salida formateada.
    /// Útil para procesamiento en paralelo donde se requiere control de la salida.
    /// </summary>
    /// <param name="store">Configuración de la tienda a analizar</param>
    /// <param name="storeIndex">Índice de la tienda en el procesamiento (para tracking)</param>
    /// <param name="totalStores">Total de tiendas a procesar (para tracking)</param>
    /// <param name="cancellationToken">Token para cancelar la operación</param>
    /// <returns>Tupla con resultados de análisis y salida formateada como string</returns>
    Task<(List<VideoRetentionPro.Domain.ValueObjects.ChannelResult> results, string output)> AnalyzeStoreWithBufferedOutputAsync(
        StoreEntity store, int storeIndex, int totalStores, 
        CancellationToken cancellationToken = default, 
        IProgress<AnalysisProgressUpdate>? progress = null);
}