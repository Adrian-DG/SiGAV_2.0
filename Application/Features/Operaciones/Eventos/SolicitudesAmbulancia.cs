using Application.Common;
using Application.Contracts;
using Application.Contracts.Authentication;
using Application.Contracts.Notificaciones;
using Application.Exceptions;
using Domain.Entities.Operaciones;
using Domain.Repositories;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Application.Features.Operaciones.Eventos;

// Pedido de ambulancia a la central. La unidad que llega primero (normalmente la vial) evalúa la
// situación y, si hay heridos, la pide desde la app. La central recibe el aviso en tiempo real
// (MonitoreoHub, tipo solicitudes-ambulancia), coordina con el personal y designa una o varias
// ambulancias (SolicitarApoyoEventoCommand), lo que marca el pedido como atendido.

/// <summary>Pedido de ambulancia en el detalle del evento. AtendidaUtc null = pendiente.</summary>
public record SolicitudAmbulanciaViewModel(
    int Id,
    DateTime SolicitadaUtc,
    int UnidadId,
    string Ficha,
    int AgenteId,
    string Agente,
    int? CantidadPacientes,
    string? Comentario,
    DateTime? AtendidaUtc);

/// <summary>Pedido pendiente para la central, con lo necesario para ubicar el evento sin abrirlo.</summary>
public record SolicitudAmbulanciaPendienteViewModel(
    int Id,
    int EventoId,
    DateTime SolicitadaUtc,
    int UnidadId,
    string Ficha,
    string Agente,
    int? CantidadPacientes,
    string? Comentario,
    string? Direccion,
    string Municipio,
    string Provincia,
    string? Tramo,
    decimal Latitud,
    decimal Longitud,
    IReadOnlyList<string> Tipos);

// ---------------------------------------------------------------- App: pedir la ambulancia

/// <summary>
/// La unidad que participa en el evento (activo y sin completar) pide una ambulancia a la central.
/// 409 si ya hay un pedido pendiente.
/// </summary>
public record SolicitarAmbulanciaCommand(int EventoId, int? CantidadPacientes = null, string? Comentario = null)
    : IRequest<SolicitudAmbulanciaViewModel>;

public class SolicitarAmbulanciaCommandValidator : AbstractValidator<SolicitarAmbulanciaCommand>
{
    public SolicitarAmbulanciaCommandValidator()
    {
        RuleFor(x => x.CantidadPacientes)
            .InclusiveBetween(1, SolicitudAmbulancia.MaxPacientes)
            .WithMessage($"La cantidad de pacientes debe estar entre 1 y {SolicitudAmbulancia.MaxPacientes}.");
        RuleFor(x => x.Comentario)
            .MaximumLength(SolicitudAmbulancia.ComentarioMaxLength)
            .WithMessage($"El comentario no puede superar {SolicitudAmbulancia.ComentarioMaxLength} caracteres.");
    }
}

public class SolicitarAmbulanciaCommandHandler(
    IEventoRepository eventos,
    IReadDbContext db,
    IMonitorTiempoReal monitor,
    ICurrentUserService currentUser,
    IUnitOfWork uow,
    TimeProvider timeProvider,
    ILogger<SolicitarAmbulanciaCommandHandler> logger) : IRequestHandler<SolicitarAmbulanciaCommand, SolicitudAmbulanciaViewModel>
{
    public async Task<SolicitudAmbulanciaViewModel> Handle(SolicitarAmbulanciaCommand request, CancellationToken cancellationToken)
    {
        if (EventoAcceso.EsWeb(currentUser))
            throw new ForbiddenException("La ambulancia la pide la unidad en campo desde la app; la central la designa directamente.");

        var evento = await eventos.GetByIdAsync(request.EventoId, cancellationToken)
            ?? throw new NotFoundException("El evento", request.EventoId);
        // 404 si la unidad no participa
        EventoAcceso.AsegurarParticipa(evento, currentUser);
        if (!evento.IsActive) throw new ConflictException("El evento está anulado.");
        if (evento.Estado == Domain.Enums.EstadoEventoEnum.Completado)
            throw new ConflictException("El evento ya fue completado: no se puede solicitar una ambulancia.");
        if (evento.SolicitudesAmbulancia.Any(s => s.Pendiente))
            throw new ConflictException("Ya se pidió una ambulancia para este evento: la central la está gestionando.");

        var unidadId = EventoAcceso.UnidadDeAlcance(currentUser)!.Value;
        var participacion = evento.Unidades.First(u => u.UnidadId == unidadId);

        var ahoraUtc = timeProvider.GetUtcNow().UtcDateTime;
        var solicitud = evento.SolicitarAmbulancia(unidadId, participacion.AgenteId, ahoraUtc, request.CantidadPacientes, request.Comentario);
        await uow.SaveChangesAsync(cancellationToken);

        // Best effort: el pedido ya quedó guardado y la central lo ve en la lista de pendientes
        try
        {
            await monitor.PublicarAsync(
                new CambioTiempoReal(TiposCambioTiempoReal.SolicitudesAmbulancia, [evento.Id], ahoraUtc), cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "No se pudo avisar a la central del pedido de ambulancia del evento {EventoId}", evento.Id);
        }

        var nombres = await db.Unidades
            .Where(u => u.Id == unidadId)
            .Select(u => new
            {
                u.Ficha,
                Agente = db.Agentes.Where(a => a.Id == participacion.AgenteId).Select(a => a.Nombre + " " + a.Apellido).FirstOrDefault(),
            })
            .FirstOrDefaultAsync(cancellationToken);

        return new SolicitudAmbulanciaViewModel(
            solicitud.Id, solicitud.SolicitadaUtc, unidadId, nombres?.Ficha ?? string.Empty, solicitud.AgenteId,
            nombres?.Agente ?? string.Empty, solicitud.CantidadPacientes, solicitud.Comentario, solicitud.AtendidaUtc);
    }
}

// ---------------------------------------------------------------- Central: pedidos pendientes

/// <summary>Pedidos de ambulancia sin atender de eventos activos, los más antiguos primero (front desk con eventos.asignar).</summary>
public record GetSolicitudesAmbulanciaPendientesQuery : IRequest<IReadOnlyList<SolicitudAmbulanciaPendienteViewModel>>;

public class GetSolicitudesAmbulanciaPendientesQueryHandler(IReadDbContext db, ICurrentUserService currentUser)
    : IRequestHandler<GetSolicitudesAmbulanciaPendientesQuery, IReadOnlyList<SolicitudAmbulanciaPendienteViewModel>>
{
    public async Task<IReadOnlyList<SolicitudAmbulanciaPendienteViewModel>> Handle(GetSolicitudesAmbulanciaPendientesQuery request, CancellationToken cancellationToken)
    {
        if (!EventoAcceso.EsWeb(currentUser) || !currentUser.Permisos.Contains(Permisos.EventosAsignar))
            throw new ForbiddenException("Necesita el permiso para asignar eventos para ver los pedidos de ambulancia.");

        var filas = await (
                from s in db.SolicitudesAmbulancia
                join e in db.Eventos on s.EventoId equals e.Id
                where s.AtendidaUtc == null && e.IsActive && e.Estado != Domain.Enums.EstadoEventoEnum.Completado
                orderby s.SolicitadaUtc
                select new
                {
                    s.Id,
                    s.EventoId,
                    s.SolicitadaUtc,
                    s.UnidadId,
                    Ficha = db.Unidades.Where(u => u.Id == s.UnidadId).Select(u => u.Ficha).FirstOrDefault(),
                    Agente = db.Agentes.Where(a => a.Id == s.AgenteId).Select(a => a.Nombre + " " + a.Apellido).FirstOrDefault(),
                    s.CantidadPacientes,
                    s.Comentario,
                    e.Direccion,
                    Municipio = e.Municipio!.Nombre,
                    Provincia = e.Municipio!.Provincia!.Nombre,
                    Tramo = e.Tramo != null ? e.Tramo.Nombre : null,
                    e.Ubicacion.Latitud,
                    e.Ubicacion.Longitud,
                })
            .ToListAsync(cancellationToken);

        var eventoIds = filas.Select(f => f.EventoId).Distinct().ToList();
        var tipos = eventoIds.Count == 0
            ? []
            : await db.EventoTiposEvento
                .Where(t => eventoIds.Contains(t.EventoId))
                .Select(t => new { t.EventoId, t.TipoEvento!.Nombre })
                .Distinct()
                .ToListAsync(cancellationToken);

        return filas
            .Select(f => new SolicitudAmbulanciaPendienteViewModel(
                f.Id, f.EventoId, f.SolicitadaUtc, f.UnidadId, f.Ficha ?? string.Empty, f.Agente ?? string.Empty,
                f.CantidadPacientes, f.Comentario, f.Direccion, f.Municipio, f.Provincia, f.Tramo, f.Latitud, f.Longitud,
                tipos.Where(t => t.EventoId == f.EventoId).Select(t => t.Nombre).Order().ToList()))
            .ToList();
    }
}
