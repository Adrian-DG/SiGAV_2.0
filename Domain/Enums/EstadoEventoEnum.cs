namespace Domain.Enums;

/// <summary>
/// Ciclo de vida del evento (EstatusAsistencia en SiGAV 1.0, mismos valores del 1 al 3). Los valores
/// nuevos se agregan al final para no cambiar los existentes.
/// </summary>
public enum EstadoEventoEnum
{
    /// <summary>Registrado (p. ej. por el centro de operaciones) y aún no atendido.</summary>
    Pendiente = 1,

    /// <summary>La unidad llegó y lo está atendiendo.</summary>
    EnCurso = 2,

    Completado = 3,

    /// <summary>
    /// La unidad ya tomó los datos y da seguridad en el lugar mientras llega el apoyo pedido (grúa o
    /// ambulancia). Vuelve a en curso cuando llega el apoyo.
    /// </summary>
    EnEsperaApoyo = 4
}
