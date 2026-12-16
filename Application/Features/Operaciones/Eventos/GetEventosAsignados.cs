using Application.Contracts;
using Application.Exceptions;
using Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Operaciones.Eventos;

/// <summary>
/// Evento sin completar de la unidad de la sesión (los que asigna el call center). <see cref="AgenteId"/>:
/// el agente de la unidad que lo atiende (el de la sesión o su componente). Para un apoyo:
/// <see cref="FechaHoraSolicitadoApoyo"/> y <see cref="FechaHoraLlegadaApoyo"/> (null = aún no llega) y
/// <see cref="TipoApoyo"/> (ambulancia o grúa, según el nivel de su denominación; null si no es de apoyo).
/// <see cref="ApoyosPendientes"/>: tipos de apoyo pedidos en el evento que aún no se designan.
/// </summary>
public record EventoAsignadoViewModel(
    int Id,
    EstadoEventoEnum Estado,
    CanalReporteEnum CanalReporte,
    IReadOnlyList<string> Tipos,
    IReadOnlyList<CategoriaEventoEnum> Categorias,
    decimal Latitud,
    decimal Longitud,
    string? Direccion,
    string Municipio,
    string? Tramo,
    string? Comentario,
    DateTime FechaHoraReporte,
    DateTime? FechaHoraLlegada,
    RolUnidadEventoEnum Rol,
    int AgenteId,
    DateTime? FechaHoraSolicitadoApoyo = null,
    DateTime? FechaHoraLlegadaApoyo = null,
    TipoApoyoEnum? TipoApoyo = null,
    IReadOnlyList<TipoApoyoEnum>? ApoyosPendientes = null,
    PrioridadEventoEnum Prioridad = PrioridadEventoEnum.Normal,
    IReadOnlyList<ApoyoEnEventoViewModel>? Apoyos = null,
    /// <summary>La central espera que la unidad confirme que vio el aviso (PATCH /eventos/{id}/recibido).</summary>
    bool AcusePendiente = false,
    /// <summary>Cuándo la unidad marcó que va en camino (PATCH /eventos/{id}/en-camino); null = aún no.</summary>
    DateTime? FechaHoraEnCamino = null);

/// <summary>
/// Unidad de apoyo del evento que no se ha retirado (para la principal: a quién esperar y a quién entregar el
/// evento). <see cref="Llego"/> = ya está en el lugar.
/// </summary>
public record ApoyoEnEventoViewModel(int UnidadId, string Ficha, TipoApoyoEnum? TipoApoyo, bool Llego);

// Query (app): eventos sin completar de la unidad de la sesión, los de mayor prioridad primero y, dentro de
// cada prioridad, los más antiguos. Un apoyo
// solicitado (ambulancia o grúa) lo sigue viendo hasta retirarse, aunque la principal ya lo haya completado
// (como máximo VentanaApoyoTrasCompletar): aún debe registrar la atención.
public record GetEventosAsignadosQuery : IRequest<IReadOnlyList<EventoAsignadoViewModel>>;

public class GetEventosAsignadosQueryHandler(IReadDbContext db, ICurrentUserService currentUser, TimeProvider timeProvider)
    : IRequestHandler<GetEventosAsignadosQuery, IReadOnlyList<EventoAsignadoViewModel>>
{
    public static readonly TimeSpan VentanaApoyoTrasCompletar = TimeSpan.FromHours(12);

    public async Task<IReadOnlyList<EventoAsignadoViewModel>> Handle(GetEventosAsignadosQuery request, CancellationToken cancellationToken)
    {
        var unidadId = EventoAcceso.UnidadDeAlcance(currentUser)
            ?? throw new ForbiddenException("Solo una unidad de la app tiene eventos asignados.");

        var desdeCompletado = timeProvider.GetUtcNow().UtcDateTime - VentanaApoyoTrasCompletar;
        var filas = await db.EventoUnidades
            .Where(u => u.UnidadId == unidadId && u.Evento!.IsActive && u.RetiradaUtc == null)
            .Where(u => u.Evento!.Estado != EstadoEventoEnum.Completado
                || (u.SolicitadoUtc != null && u.Evento.FechaHoraCompletadoUtc >= desdeCompletado))
            .OrderByDescending(u => u.Evento!.Prioridad)
            .ThenBy(u => u.Evento!.FechaHoraReporteUtc)
            .Select(u => new
            {
                u.Evento!.Id,
                u.Evento.Estado,
                u.Evento.Prioridad,
                u.Evento.CanalReporte,
                Tipos = u.Evento.Tipos.Select(t => new { t.TipoEvento!.Nombre, t.TipoEvento.Categoria }).ToList(),
                u.Evento.Ubicacion.Latitud,
                u.Evento.Ubicacion.Longitud,
                u.Evento.Direccion,
                Municipio = u.Evento.Municipio!.Nombre,
                Tramo = u.Evento.Tramo != null ? u.Evento.Tramo.Nombre : null,
                u.Evento.Comentario,
                u.Evento.FechaHoraReporteUtc,
                u.Evento.FechaHoraLlegadaUtc,
                u.Rol,
                u.AgenteId,
                u.SolicitadoUtc,
                u.LlegadaUtc,
                AcusePendiente = u.AvisadaUtc != null && u.RecibidoUtc == null,
                u.EnCaminoUtc,
                EsAmbulancia = u.NivelDenominacion != null && u.NivelDenominacion.EsAmbulancia,
                EsGrua = u.NivelDenominacion != null && u.NivelDenominacion.EsGrua,
                Pendientes = u.Evento.SolicitudesApoyo.Where(s => s.AtendidaUtc == null).Select(s => s.Tipo).ToList(),
                Apoyos = u.Evento.Unidades
                    .Where(o => o.Rol != RolUnidadEventoEnum.Principal && o.RetiradaUtc == null && o.UnidadId != unidadId)
                    .Select(o => new
                    {
                        o.UnidadId,
                        o.Unidad!.Ficha,
                        EsAmbulancia = o.NivelDenominacion != null && o.NivelDenominacion.EsAmbulancia,
                        EsGrua = o.NivelDenominacion != null && o.NivelDenominacion.EsGrua,
                        Llego = o.LlegadaUtc != null
                    })
                    .ToList(),
            })
            .ToListAsync(cancellationToken);

        return filas
            .Select(f => new EventoAsignadoViewModel(
                f.Id, f.Estado, f.CanalReporte,
                f.Tipos.Select(t => t.Nombre).Distinct().OrderBy(n => n).ToList(),
                f.Tipos.Select(t => t.Categoria).Distinct().Order().ToList(),
                f.Latitud, f.Longitud, f.Direccion, f.Municipio, f.Tramo, f.Comentario,
                f.FechaHoraReporteUtc, f.FechaHoraLlegadaUtc, f.Rol, f.AgenteId, f.SolicitadoUtc, f.LlegadaUtc,
                f.Rol == RolUnidadEventoEnum.Principal ? null
                    : f.EsAmbulancia ? TipoApoyoEnum.Ambulancia
                    : f.EsGrua ? TipoApoyoEnum.Grua
                    : null,
                f.Pendientes.Distinct().Order().ToList(),
                f.Prioridad,
                f.Apoyos.Select(a => new ApoyoEnEventoViewModel(
                    a.UnidadId, a.Ficha, a.EsAmbulancia ? TipoApoyoEnum.Ambulancia : a.EsGrua ? TipoApoyoEnum.Grua : null, a.Llego)).ToList(),
                f.AcusePendiente,
                f.EnCaminoUtc))
            .ToList();
    }
}
