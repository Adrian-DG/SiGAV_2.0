namespace Domain.Enums;

/// <summary>
/// Urgencia del evento para la central. Se calcula sola al registrarlo (ver
/// <see cref="Entities.Operaciones.Evento.AplicarPrioridadAutomatica"/>) y la central puede cambiarla.
/// </summary>
public enum PrioridadEventoEnum
{
    /// <summary>Asistencia (neumático, combustible, mecánica…).</summary>
    Normal = 1,

    /// <summary>Accidente sin heridos reportados.</summary>
    Alta = 2,

    /// <summary>Hay heridos o se pidió ambulancia.</summary>
    Critica = 3
}
