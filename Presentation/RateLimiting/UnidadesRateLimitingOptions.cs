using System.ComponentModel.DataAnnotations;

namespace Presentation.RateLimiting;

/// <summary>
/// Límites de solicitudes de las unidades (sesión móvil), sección "RateLimiting:Unidades". Cada unidad tiene
/// su propio cupo (partición por el claim unidadId del token); las sesiones web y las anónimas no se limitan.
/// En un contenedor: p. ej. la variable de entorno RateLimiting__Unidades__TokenLimit.
/// </summary>
public class UnidadesRateLimitingOptions
{
    public const string SectionName = "RateLimiting:Unidades";

    /// <summary>Desactiva el limitador por completo (diagnóstico). Por defecto activo.</summary>
    public bool Enabled { get; set; } = true;

    // Límite general (token bucket): admite ráfagas (envío de varios eventos con evidencias) y luego
    // un ritmo sostenido.

    /// <summary>Solicitudes que una unidad puede hacer de golpe (tamaño de la ráfaga).</summary>
    [Range(1, 10_000)] public int TokenLimit { get; set; } = 60;

    /// <summary>Solicitudes que se recuperan en cada <see cref="ReplenishmentPeriodSeconds"/>.</summary>
    [Range(1, 10_000)] public int TokensPerPeriod { get; set; } = 10;

    /// <summary>Cada cuántos segundos se recuperan <see cref="TokensPerPeriod"/> solicitudes.</summary>
    [Range(1, 3_600)] public int ReplenishmentPeriodSeconds { get; set; } = 10;

    // Reporte de posición (POST api/unidades/posicion): la app lo envía cada ~30 s.

    /// <summary>Reportes de posición permitidos por unidad dentro de <see cref="PosicionWindowSeconds"/>.</summary>
    [Range(1, 1_000)] public int PosicionPermitLimit { get; set; } = 6;

    /// <summary>Ventana (deslizante) del límite de posición, en segundos.</summary>
    [Range(1, 3_600)] public int PosicionWindowSeconds { get; set; } = 60;
}
