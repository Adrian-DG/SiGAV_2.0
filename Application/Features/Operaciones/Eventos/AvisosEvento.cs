using Application.Contracts;
using Application.Contracts.Notificaciones;
using Domain.Entities.Operaciones;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Operaciones.Eventos;

/// <summary>
/// Avisos por SignalR a las unidades cuando la central les entrega un evento (asignación, reasignación, apoyo).
/// Un solo lugar para el texto del aviso y para no fallar si la notificación no sale.
/// </summary>
internal static class AvisosEvento
{
    /// <summary>
    /// El cambio ya quedó guardado: si el aviso falla, las unidades lo ven al refrescar sus eventos
    /// asignados (y la tarea de ubicación se lo recuerda). Devuelve si alguna estaba conectada y se le envió.
    /// </summary>
    public static async Task<bool> NotificarAsync(
        IConexionesUnidades conexiones,
        INotificadorUnidades notificador,
        IReadOnlyCollection<int> unidadIds,
        NotificacionUnidad notificacion,
        CancellationToken cancellationToken)
    {
        if (!unidadIds.Any(conexiones.EstaConectada)) return false;
        try
        {
            await notificador.NotificarUnidadesAsync(unidadIds, notificacion, cancellationToken);
            return true;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>La nueva unidad responsable recibe el evento como asignado; la anterior, que ya no lo atiende.</summary>
    public static async Task<bool> NotificarCambioUnidadAsync(
        IConexionesUnidades conexiones,
        INotificadorUnidades notificador,
        Evento evento,
        int unidadAnteriorId,
        string fichaNueva,
        int agenteId,
        DateTime ahoraUtc,
        string mensajeNueva,
        string mensajeAnterior,
        CancellationToken cancellationToken)
    {
        var principal = evento.UnidadPrincipal.UnidadId;
        var notificada = await NotificarAsync(conexiones, notificador, [principal],
            new NotificacionUnidad(TiposNotificacion.EventoAsignado, $"Evento asignado No. {evento.Id}", mensajeNueva, ahoraUtc, evento.Id, agenteId),
            cancellationToken);

        await NotificarAsync(conexiones, notificador, [unidadAnteriorId],
            new NotificacionUnidad(TiposNotificacion.EventoReasignado, $"Evento No. {evento.Id} a cargo de {fichaNueva}", mensajeAnterior, ahoraUtc, evento.Id),
            cancellationToken);

        return notificada;
    }

    /// <summary>Texto del aviso: los tipos del evento (por nombre) y, si la hay, la dirección.</summary>
    public static string Resumen(IEnumerable<string> tipos, string? direccion)
        => string.Join(", ", tipos.Distinct().Order()) + (direccion is { } d ? $" · {d}" : string.Empty);

    /// <summary><see cref="Resumen"/> de un evento ya guardado.</summary>
    public static async Task<string> ResumenAsync(IReadDbContext db, int eventoId, string? direccion, CancellationToken cancellationToken)
        => Resumen(
            await db.EventoTiposEvento.Where(t => t.EventoId == eventoId).Select(t => t.TipoEvento!.Nombre).ToListAsync(cancellationToken),
            direccion);
}
