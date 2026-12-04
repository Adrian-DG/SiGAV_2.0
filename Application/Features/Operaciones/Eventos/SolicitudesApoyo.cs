using Application.Contracts;
using Application.Contracts.Authentication;
using Application.Contracts.Notificaciones;
using Application.Exceptions;
using Domain.Entities.Operaciones;
using Domain.Enums;
using Domain.Repositories;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Application.Features.Operaciones.Eventos;

// Pedido de apoyo (ambulancia o grúa). La unidad que llega primero (normalmente la vial) evalúa la
// situación y lo pide desde la app. Quien puede designar ese tipo de apoyo recibe el aviso en tiempo
// real (MonitoreoHub, tipo solicitudes-apoyo): la ambulancia, Prehospitalaria (prehospitalaria.asignar);
// la grúa, el call center R5 (eventos.asignar). Designar la unidad (DesignarApoyoCommand) marca el
// pedido como atendido.

/// <summary>Pedido de apoyo en el detalle del evento. AtendidaUtc null = pendiente.</summary>
public record SolicitudApoyoViewModel(
    int Id,
    TipoApoyoEnum Tipo,
    DateTime SolicitadaUtc,
    int UnidadId,
    string Ficha,
    int AgenteId,
    string Agente,
    int? CantidadPacientes,
    string? Comentario,
    DateTime? AtendidaUtc);

/// <summary>Pedido pendiente para quien lo designa, con lo necesario para ubicar el evento sin abrirlo.</summary>
public record SolicitudApoyoPendienteViewModel(
    int Id,
    TipoApoyoEnum Tipo,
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

/// <summary>Quién designa cada tipo de apoyo y cómo se nombra en los mensajes.</summary>
internal static class TiposApoyo
{
    /// <summary>La ambulancia la designa Prehospitalaria; la grúa, el call center (R5).</summary>
    public static string PermisoParaDesignar(TipoApoyoEnum tipo) => tipo switch
    {
        TipoApoyoEnum.Ambulancia => Permisos.PrehospitalariaAsignar,
        TipoApoyoEnum.Grua => Permisos.EventosAsignar,
        _ => throw new ArgumentOutOfRangeException(nameof(tipo)),
    };

    public static IReadOnlyList<TipoApoyoEnum> QuePuedeDesignar(ICurrentUserService currentUser)
        => !EventoAcceso.EsWeb(currentUser)
            ? []
            : Enum.GetValues<TipoApoyoEnum>().Where(t => currentUser.Permisos.Contains(PermisoParaDesignar(t))).ToList();

    public static string Nombre(TipoApoyoEnum tipo) => tipo == TipoApoyoEnum.Grua ? "grúa" : "ambulancia";

    /// <summary>"Ambulancia" / "Grúa", para títulos.</summary>
    public static string Titulo(TipoApoyoEnum tipo) => tipo == TipoApoyoEnum.Grua ? "Grúa" : "Ambulancia";
}

// ---------------------------------------------------------------- App: pedir el apoyo

/// <summary>
/// La unidad que participa en el evento (activo y sin completar) pide apoyo: ambulancia (con la cantidad
/// de pacientes, opcional) o grúa. 409 si ya hay un pedido pendiente de ese tipo.
/// </summary>
public record SolicitarApoyoCommand(int EventoId, TipoApoyoEnum Tipo, int? CantidadPacientes = null, string? Comentario = null)
    : IRequest<SolicitudApoyoViewModel>;

public class SolicitarApoyoCommandValidator : AbstractValidator<SolicitarApoyoCommand>
{
    public SolicitarApoyoCommandValidator()
    {
        RuleFor(x => x.Tipo).IsInEnum().WithMessage("Indique el tipo de apoyo: ambulancia o grúa.");
        RuleFor(x => x.CantidadPacientes)
            .InclusiveBetween(1, SolicitudApoyo.MaxPacientes)
            .WithMessage($"La cantidad de pacientes debe estar entre 1 y {SolicitudApoyo.MaxPacientes}.");
        RuleFor(x => x.CantidadPacientes)
            .Null()
            .When(x => x.Tipo == TipoApoyoEnum.Grua)
            .WithMessage("La cantidad de pacientes solo se indica al pedir una ambulancia.");
        RuleFor(x => x.Comentario)
            .MaximumLength(SolicitudApoyo.ComentarioMaxLength)
            .WithMessage($"El comentario no puede superar {SolicitudApoyo.ComentarioMaxLength} caracteres.");
    }
}

public class SolicitarApoyoCommandHandler(
    IEventoRepository eventos,
    IReadDbContext db,
    IMonitorTiempoReal monitor,
    ICurrentUserService currentUser,
    IUnitOfWork uow,
    TimeProvider timeProvider,
    ILogger<SolicitarApoyoCommandHandler> logger) : IRequestHandler<SolicitarApoyoCommand, SolicitudApoyoViewModel>
{
    public async Task<SolicitudApoyoViewModel> Handle(SolicitarApoyoCommand request, CancellationToken cancellationToken)
    {
        if (EventoAcceso.EsWeb(currentUser))
            throw new ForbiddenException("El apoyo lo pide la unidad en campo desde la app; desde el front desk se designa directamente.");

        var nombre = TiposApoyo.Nombre(request.Tipo);
        var evento = await eventos.GetByIdAsync(request.EventoId, cancellationToken)
            ?? throw new NotFoundException("El evento", request.EventoId);
        // 404 si la unidad no participa
        EventoAcceso.AsegurarParticipa(evento, currentUser);
        if (!evento.IsActive) throw new ConflictException("El evento está anulado.");
        if (evento.Estado == EstadoEventoEnum.Completado)
            throw new ConflictException($"El evento ya fue completado: no se puede solicitar una {nombre}.");
        if (evento.SolicitudesApoyo.Any(s => s.Pendiente && s.Tipo == request.Tipo))
            throw new ConflictException($"Ya se pidió una {nombre} para este evento: se está gestionando.");

        var unidadId = EventoAcceso.UnidadDeAlcance(currentUser)!.Value;
        var participacion = evento.Unidades.First(u => u.UnidadId == unidadId);

        var ahoraUtc = timeProvider.GetUtcNow().UtcDateTime;
        var solicitud = evento.SolicitarApoyo(request.Tipo, unidadId, participacion.AgenteId, ahoraUtc, request.CantidadPacientes, request.Comentario);
        await uow.SaveChangesAsync(cancellationToken);

        // Best effort: el pedido ya quedó guardado y quien lo designa lo ve en la lista de pendientes
        try
        {
            await monitor.PublicarAsync(
                new CambioTiempoReal(TiposCambioTiempoReal.SolicitudesApoyo, [evento.Id], ahoraUtc), cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "No se pudo avisar del pedido de {Tipo} del evento {EventoId}", request.Tipo, evento.Id);
        }

        var nombres = await db.Unidades
            .Where(u => u.Id == unidadId)
            .Select(u => new
            {
                u.Ficha,
                Agente = db.Agentes.Where(a => a.Id == participacion.AgenteId).Select(a => a.Nombre + " " + a.Apellido).FirstOrDefault(),
            })
            .FirstOrDefaultAsync(cancellationToken);

        return new SolicitudApoyoViewModel(
            solicitud.Id, solicitud.Tipo, solicitud.SolicitadaUtc, unidadId, nombres?.Ficha ?? string.Empty, solicitud.AgenteId,
            nombres?.Agente ?? string.Empty, solicitud.CantidadPacientes, solicitud.Comentario, solicitud.AtendidaUtc);
    }
}

// ---------------------------------------------------------------- Front desk: pedidos pendientes

/// <summary>
/// Pedidos de apoyo sin atender de eventos activos que el usuario puede designar (ambulancias con
/// prehospitalaria.asignar, grúas con eventos.asignar), los más antiguos primero.
/// </summary>
public record GetSolicitudesApoyoPendientesQuery : IRequest<IReadOnlyList<SolicitudApoyoPendienteViewModel>>;

public class GetSolicitudesApoyoPendientesQueryHandler(IReadDbContext db, ICurrentUserService currentUser)
    : IRequestHandler<GetSolicitudesApoyoPendientesQuery, IReadOnlyList<SolicitudApoyoPendienteViewModel>>
{
    public async Task<IReadOnlyList<SolicitudApoyoPendienteViewModel>> Handle(GetSolicitudesApoyoPendientesQuery request, CancellationToken cancellationToken)
    {
        var tiposVisibles = TiposApoyo.QuePuedeDesignar(currentUser);
        if (tiposVisibles.Count == 0)
            throw new ForbiddenException("Necesita el permiso para designar ambulancias o asignar eventos para ver los pedidos de apoyo.");

        var filas = await (
                from s in db.SolicitudesApoyo
                join e in db.Eventos on s.EventoId equals e.Id
                where s.AtendidaUtc == null && tiposVisibles.Contains(s.Tipo) && e.IsActive && e.Estado != EstadoEventoEnum.Completado
                orderby s.SolicitadaUtc
                select new
                {
                    s.Id,
                    s.Tipo,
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
            .Select(f => new SolicitudApoyoPendienteViewModel(
                f.Id, f.Tipo, f.EventoId, f.SolicitadaUtc, f.UnidadId, f.Ficha ?? string.Empty, f.Agente ?? string.Empty,
                f.CantidadPacientes, f.Comentario, f.Direccion, f.Municipio, f.Provincia, f.Tramo, f.Latitud, f.Longitud,
                tipos.Where(t => t.EventoId == f.EventoId).Select(t => t.Nombre).Order().ToList()))
            .ToList();
    }
}
