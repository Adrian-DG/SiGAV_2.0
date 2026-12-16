using Application.Contracts;
using Application.Contracts.Notificaciones;
using Application.Exceptions;
using Domain.Entities.Operaciones;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Operaciones.Asignaciones;

/// <summary>
/// Un agente de la unidad y si puede recibir un evento. <see cref="EventoId"/>: el evento del servidor que
/// atiende; <see cref="OcupadoEnDispositivo"/>: atiende uno que la app aún tiene en el dispositivo.
/// </summary>
public record AgenteDisponibilidadViewModel(
    int AgenteId,
    string Nombre,
    string Rango,
    bool EsComponente,
    bool Disponible,
    int? EventoId,
    bool OcupadoEnDispositivo);

/// <summary>
/// Unidad con sesión abierta en la app. <see cref="Disponible"/>: al menos uno de sus agentes (el de la
/// sesión o su componente) no atiende ningún evento. <see cref="ConectadaNotificaciones"/>: tiene la
/// app abierta y conectada al hub, así que recibirá la notificación al momento.
/// <see cref="EventosActivos"/>: eventos de la unidad sin completar (pendientes o en curso).
/// <see cref="EsAmbulancia"/> / <see cref="EsGrua"/>: el nivel de su denominación es de ambulancia (p. ej. la
/// unidad alfa) o de grúa;
/// <see cref="TramoId"/>: el tramo de su denominación.
/// </summary>
public record UnidadDisponibilidadViewModel(
    int UnidadId,
    string Ficha,
    string? Denominacion,
    string? Tramo,
    EstadoPosicionEnum Estado,
    bool ConectadaNotificaciones,
    decimal Latitud,
    decimal Longitud,
    DateTime FechaHoraRecibidaUtc,
    bool Disponible,
    int EventosActivos,
    IReadOnlyList<AgenteDisponibilidadViewModel> Agentes,
    bool EsAmbulancia = false,
    int? TramoId = null,
    bool EsGrua = false);

/// <summary>
/// Qué unidades pueden recibir un evento del call center. Una unidad con sesión abierta en la app
/// (la que no está desconectada) está disponible si su agente no atiende ningún evento sin completar
/// o, si opera con componente, si al menos uno de los dos está libre. Una unidad que da apoyo en un evento
/// (apoyo solicitado o apoyo) no está disponible, aunque su componente esté libre, hasta que se retire.
///
/// Ocupan al agente los eventos del servidor y los que la app tiene en curso en el dispositivo (aún
/// sin enviar), que reporta con su posición cada ~30 s.
/// </summary>
internal static class DisponibilidadUnidades
{
    public static async Task<List<UnidadDisponibilidadViewModel>> CalcularAsync(
        IReadDbContext db,
        IConexionesUnidades conexiones,
        DateTime ahoraUtc,
        int? unidadId,
        CancellationToken cancellationToken)
    {
        var desde = ahoraUtc - UnidadPosicion.UmbralDesconectada;

        var posiciones = db.UnidadPosiciones.Where(p => p.SesionActiva && p.FechaHoraRecibidaUtc > desde && p.Unidad.IsActive);
        if (unidadId is { } id) posiciones = posiciones.Where(p => p.UnidadId == id);

        var filas = await posiciones
            .Select(p => new
            {
                p.UnidadId,
                p.Unidad.Ficha,
                Denominacion = p.Unidad.Denominacion != null ? p.Unidad.Denominacion.Nombre : null,
                Tramo = p.Unidad.Denominacion != null ? p.Unidad.Denominacion.Tramo!.Nombre : null,
                TramoId = p.Unidad.Denominacion != null ? (int?)p.Unidad.Denominacion.TramoId : null,
                EsAmbulancia = p.Unidad.Denominacion != null && p.Unidad.Denominacion.Nivel!.EsAmbulancia,
                EsGrua = p.Unidad.Denominacion != null && p.Unidad.Denominacion.Nivel!.EsGrua,
                p.AgenteId,
                p.Agente.Nombre,
                p.Agente.Apellido,
                p.Agente.Institucion,
                Rango = p.Agente.Rango != null ? p.Agente.Rango.Nombre : null,
                RangoArmada = p.Agente.Rango != null ? p.Agente.Rango.NombreArmada : null,
                p.ComponenteId,
                ComponenteNombre = p.Componente != null ? p.Componente.Nombre : null,
                ComponenteApellido = p.Componente != null ? p.Componente.Apellido : null,
                ComponenteInstitucion = p.Componente != null ? (InstitucionEnum?)p.Componente.Institucion : null,
                ComponenteRango = p.Componente != null && p.Componente.Rango != null ? p.Componente.Rango.Nombre : null,
                ComponenteRangoArmada = p.Componente != null && p.Componente.Rango != null ? p.Componente.Rango.NombreArmada : null,
                p.Ubicacion.Latitud,
                p.Ubicacion.Longitud,
                p.FechaHoraRecibidaUtc,
                p.AgenteOcupadoEnDispositivo,
                p.ComponenteOcupadoEnDispositivo,
                p.SesionActiva,
            })
            .ToListAsync(cancellationToken);

        if (filas.Count == 0) return [];

        var unidadIds = filas.Select(f => f.UnidadId).ToList();
        var ocupaciones = await db.EventoUnidades
            .Where(u => unidadIds.Contains(u.UnidadId) && u.Evento!.IsActive && u.Evento.Estado != EstadoEventoEnum.Completado && u.RetiradaUtc == null)
            .Select(u => new { u.UnidadId, u.AgenteId, u.EventoId, u.Rol })
            .ToListAsync(cancellationToken);
        var porUnidad = ocupaciones.ToLookup(o => o.UnidadId);

        return filas
            .Select(f =>
            {
                var eventos = porUnidad[f.UnidadId].ToList();
                // Una unidad que da apoyo (solicitado o ya en el lugar) queda ocupada completa, con su
                // componente: no recibe otro evento hasta retirarse, sea cual sea su tipo
                var eventoApoyo = eventos.Where(e => e.Rol != RolUnidadEventoEnum.Principal).Select(e => (int?)e.EventoId).Min();
                int? EventoDe(int agenteId) => eventos.Where(e => e.AgenteId == agenteId).Select(e => (int?)e.EventoId).Min() ?? eventoApoyo;

                var agentes = new List<AgenteDisponibilidadViewModel>
                {
                    Agente(f.AgenteId, $"{f.Apellido} {f.Nombre}", f.Institucion == InstitucionEnum.ARD ? f.RangoArmada : f.Rango, false, EventoDe(f.AgenteId), f.AgenteOcupadoEnDispositivo),
                };
                if (f.ComponenteId is { } componenteId)
                    agentes.Add(Agente(
                        componenteId,
                        $"{f.ComponenteApellido} {f.ComponenteNombre}",
                        f.ComponenteInstitucion == InstitucionEnum.ARD ? f.ComponenteRangoArmada : f.ComponenteRango,
                        true,
                        EventoDe(componenteId),
                        f.ComponenteOcupadoEnDispositivo));

                return new UnidadDisponibilidadViewModel(
                    f.UnidadId, f.Ficha, f.Denominacion, f.Tramo,
                    UnidadPosicion.CalcularEstado(f.SesionActiva, f.FechaHoraRecibidaUtc, ahoraUtc),
                    conexiones.EstaConectada(f.UnidadId),
                    f.Latitud, f.Longitud, f.FechaHoraRecibidaUtc,
                    agentes.Any(a => a.Disponible),
                    eventos.Select(e => e.EventoId).Distinct().Count(),
                    agentes,
                    f.EsAmbulancia,
                    f.TramoId,
                    f.EsGrua);
            })
            .OrderByDescending(u => u.Disponible)
            .ThenBy(u => u.Estado)
            .ThenBy(u => u.Ficha)
            .ToList();
    }

    /// <summary>
    /// La unidad que recibirá un evento, con sus agentes. 409 si no tiene sesión abierta en la app;
    /// <paramref name="paraQue"/> completa el mensaje (p. ej. "recibir eventos").
    /// </summary>
    public static async Task<UnidadDisponibilidadViewModel> ObtenerAsync(
        IReadDbContext db,
        IConexionesUnidades conexiones,
        DateTime ahoraUtc,
        int unidadId,
        string paraQue,
        CancellationToken cancellationToken)
        => (await CalcularAsync(db, conexiones, ahoraUtc, unidadId, cancellationToken)).FirstOrDefault()
           ?? throw new ConflictException($"La unidad no tiene una sesión abierta en la app: no puede {paraQue}.");

    /// <summary>
    /// El agente que atenderá el evento: el indicado, si opera la unidad y está libre, o el primero libre (el de
    /// la sesión antes que su componente). <paramref name="unidadTexto"/>: cómo se nombra la unidad en los
    /// mensajes (p. ej. "unidad A-123", "ambulancia B-45"); <paramref name="sinLibres"/>: mensaje si no queda
    /// ninguno libre. <paramref name="eventoPropio"/>: un agente ocupado en este mismo evento sí puede recibirlo
    /// (reasignar a una unidad que ya participa).
    /// </summary>
    public static AgenteDisponibilidadViewModel ElegirAgente(
        UnidadDisponibilidadViewModel unidad,
        int? agenteId,
        string unidadTexto,
        string? sinLibres = null,
        int? eventoPropio = null)
    {
        if (agenteId is null)
            return unidad.Agentes.FirstOrDefault(a => a.Disponible)
                ?? throw new ConflictException(sinLibres ?? $"La {unidadTexto} no tiene agentes disponibles: todos atienden un evento.");

        var agente = unidad.Agentes.FirstOrDefault(a => a.AgenteId == agenteId)
            ?? throw new ConflictException($"El agente indicado no opera la {unidadTexto} en esta sesión.");
        if (!agente.Disponible && (eventoPropio is null || agente.EventoId != eventoPropio))
            throw new ConflictException((agente.EventoId is { } eventoId
                ? $"{agente.Rango} {agente.Nombre} ya atiende el evento No. {eventoId}."
                : $"{agente.Rango} {agente.Nombre} ya atiende un evento registrado en la app.").Trim());
        return agente;
    }

    private static AgenteDisponibilidadViewModel Agente(int agenteId, string nombre, string? rango, bool esComponente, int? eventoId, bool ocupadoEnDispositivo)
        => new(agenteId, nombre, rango ?? string.Empty, esComponente, eventoId is null && !ocupadoEnDispositivo, eventoId, ocupadoEnDispositivo);
}
