namespace Domain.Enums;

/// <summary>Desde dónde se hizo un cambio del historial.</summary>
public enum OrigenCambioEnum
{
    /// <summary>Proceso interno (seeders, migración de datos de SiGAV 1.0).</summary>
    Sistema = 0,

    /// <summary>App móvil de la unidad.</summary>
    App = 1,

    /// <summary>Front desk (central).</summary>
    Web = 2
}
