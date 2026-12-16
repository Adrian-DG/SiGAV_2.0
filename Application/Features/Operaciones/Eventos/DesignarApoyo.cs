using Application.Contracts;
using Application.Contracts.Authentication;
using Application.Contracts.Notificaciones;
using Application.Exceptions;
using Application.Features.Operaciones.Asignaciones;
using Domain.Entities.Operaciones;
using Domain.Enums;
using Domain.Repositories;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Operaciones.Eventos;

// Apoyo de ambulancia (la unidad alfa de SiGAV 1.0) o de grúa: la unidad en campo lo pide
// (SolicitudesApoyo.cs) y el front desk designa una o varias unidades de ese tipo con sesión abierta
// en la app: las ambulancias, Prehospitalaria; las grúas, el call center (R5). Cada una queda en el
// evento como apoyo solicitado (con la hora), recibe la notificación, lo ve en sus eventos asignados,
// al llegar lo confirma (PATCH /eventos/{id}/llegada-apoyo) y al terminar se retira
// (PATCH /eventos/{id}/retirar-apoyo). La ambulancia también puede registrar directamente la atención
// de sus pacientes (PUT /eventos/{id}/atenciones).

/// <summary>
/// Quién designa el apoyo: solo front desk, con el permiso de su tipo (ambulancia: prehospitalaria.asignar;
/// grúa: eventos.asignar); la app lo pide con SolicitarApoyoCommand. El evento debe estar activo y sin completar.
/// </summary>
internal static class ApoyoAcceso
{
    public static void AsegurarPuedeDesignar(Evento evento, ICurrentUserService currentUser, TipoApoyoEnum tipo)
    {
        var nombre = TiposApoyo.Nombre(tipo);
        if (!EventoAcceso.EsWeb(currentUser))
            throw new ForbiddenException($"La {nombre} se designa desde el front desk: desde la app, solicítela con POST /eventos/{{id}}/solicitud-apoyo.");
        if (!currentUser.Permisos.Contains(TiposApoyo.PermisoParaDesignar(tipo)))
            throw new ForbiddenException(tipo == TipoApoyoEnum.Grua
                ? "Necesita el permiso para asignar eventos para designar una grúa."
                : "Necesita el permiso para designar ambulancias.");

        if (!evento.IsActive) throw new ConflictException("El evento está anulado.");
        if (evento.Estado == EstadoEventoEnum.Completado)
            throw new ConflictException($"El evento ya fue completado: no se puede designar una {nombre}.");
    }

    public static bool EsDelTipo(UnidadDisponibilidadViewModel unidad, TipoApoyoEnum tipo)
        => tipo == TipoApoyoEnum.Grua ? unidad.EsGrua : unidad.EsAmbulancia;
}

// Query: unidades del tipo de apoyo con sesión abierta en la app que aún no participan en el evento.
// Primero las del tramo del evento y, dentro de cada grupo, las disponibles.
public record GetUnidadesApoyoDisponiblesQuery(int EventoId, TipoApoyoEnum Tipo) : IRequest<IReadOnlyList<UnidadDisponibilidadViewModel>>;

public class GetUnidadesApoyoDisponiblesQueryValidator : AbstractValidator<GetUnidadesApoyoDisponiblesQuery>
{
    public GetUnidadesApoyoDisponiblesQueryValidator()
        => RuleFor(x => x.Tipo).IsInEnum().WithMessage("Indique el tipo de apoyo: ambulancia o grúa.");
}

public class GetUnidadesApoyoDisponiblesQueryHandler(
    IEventoRepository eventos,
    IReadDbContext db,
    IConexionesUnidades conexiones,
    ICurrentUserService currentUser,
    TimeProvider timeProvider) : IRequestHandler<GetUnidadesApoyoDisponiblesQuery, IReadOnlyList<UnidadDisponibilidadViewModel>>
{
    public async Task<IReadOnlyList<UnidadDisponibilidadViewModel>> Handle(GetUnidadesApoyoDisponiblesQuery request, CancellationToken cancellationToken)
    {
        var evento = await eventos.GetByIdAsync(request.EventoId, cancellationToken)
            ?? throw new NotFoundException("El evento", request.EventoId);
        ApoyoAcceso.AsegurarPuedeDesignar(evento, currentUser, request.Tipo);

        var enElEvento = evento.Unidades.Select(u => u.UnidadId).ToHashSet();
        var unidades = await DisponibilidadUnidades.CalcularAsync(db, conexiones, timeProvider.GetUtcNow().UtcDateTime, null, cancellationToken);

        return unidades
            .Where(u => ApoyoAcceso.EsDelTipo(u, request.Tipo) && !enElEvento.Contains(u.UnidadId))
            .OrderByDescending(u => evento.TramoId is { } tramoId && u.TramoId == tramoId)
            .ThenByDescending(u => u.Disponible)
            .ThenBy(u => u.Estado)
            .ThenBy(u => u.Ficha)
            .ToList();
    }
}

/// <summary>
/// Designa la unidad <see cref="UnidadId"/> (ambulancia o grúa: lo define el nivel de su denominación) como
/// apoyo del evento. <see cref="AgenteId"/>: el agente de la unidad que acude; sin indicar, el primero libre
/// (el de la sesión antes que su componente).
/// </summary>
public record DesignarApoyoCommand(int EventoId, int UnidadId, int? AgenteId = null) : IRequest<DesignarApoyoResult>;

/// <summary><see cref="Notificada"/>: la unidad tenía la app conectada y recibió la notificación.</summary>
public record DesignarApoyoResult(int EventoId, int UnidadId, string Ficha, int AgenteId, TipoApoyoEnum Tipo, bool Notificada);

public class DesignarApoyoCommandValidator : AbstractValidator<DesignarApoyoCommand>
{
    public DesignarApoyoCommandValidator()
    {
        RuleFor(x => x.UnidadId).GreaterThan(0).WithMessage("Seleccione la unidad de apoyo.");
        RuleFor(x => x.AgenteId).GreaterThan(0).When(x => x.AgenteId.HasValue).WithMessage("El agente no es válido.");
    }
}

public class DesignarApoyoCommandHandler(
    IEventoRepository eventos,
    IUnidadRepository unidades,
    IReadDbContext db,
    IConexionesUnidades conexiones,
    INotificadorUnidades notificador,
    ICurrentUserService currentUser,
    IUnitOfWork uow,
    TimeProvider timeProvider) : IRequestHandler<DesignarApoyoCommand, DesignarApoyoResult>
{
    public async Task<DesignarApoyoResult> Handle(DesignarApoyoCommand request, CancellationToken cancellationToken)
    {
        var ahoraUtc = timeProvider.GetUtcNow().UtcDateTime;

        var evento = await eventos.GetByIdAsync(request.EventoId, cancellationToken)
            ?? throw new NotFoundException("El evento", request.EventoId);
        if (!EventoAcceso.EsWeb(currentUser))
            throw new ForbiddenException("El apoyo se designa desde el front desk: desde la app, solicítelo con POST /eventos/{id}/solicitud-apoyo.");

        // La unidad se lee antes que la disponibilidad: su versión de asignación es la que se compara al guardar
        var unidad = await unidades.GetConDenominacionAsync(request.UnidadId, cancellationToken)
            ?? throw new NotFoundException("La unidad", request.UnidadId);

        var disponibilidad = (await DisponibilidadUnidades.CalcularAsync(db, conexiones, ahoraUtc, request.UnidadId, cancellationToken))
            .FirstOrDefault()
            ?? throw new ConflictException("La unidad no tiene una sesión abierta en la app: no puede recibir la solicitud.");
        TipoApoyoEnum tipo = disponibilidad.EsAmbulancia ? TipoApoyoEnum.Ambulancia
            : disponibilidad.EsGrua ? TipoApoyoEnum.Grua
            : throw new ConflictException($"La unidad {disponibilidad.Ficha} no es una ambulancia ni una grúa.");
        var nombre = TiposApoyo.Nombre(tipo);

        ApoyoAcceso.AsegurarPuedeDesignar(evento, currentUser, tipo);
        if (evento.Unidades.Any(u => u.UnidadId == request.UnidadId))
            throw new ConflictException("La unidad ya participa en el evento.");

        AgenteDisponibilidadViewModel agente;
        if (request.AgenteId is { } agenteId)
        {
            agente = disponibilidad.Agentes.FirstOrDefault(a => a.AgenteId == agenteId)
                ?? throw new ConflictException($"El agente indicado no opera la {nombre} {disponibilidad.Ficha} en esta sesión.");
            if (!agente.Disponible)
                throw new ConflictException((agente.EventoId is { } otro
                    ? $"{agente.Rango} {agente.Nombre} ya atiende el evento No. {otro}."
                    : $"{agente.Rango} {agente.Nombre} ya atiende un evento registrado en la app.").Trim());
        }
        else
        {
            agente = disponibilidad.Agentes.FirstOrDefault(a => a.Disponible)
                ?? throw new ConflictException($"La {nombre} {disponibilidad.Ficha} no está disponible: su personal atiende otro evento.");
        }

        evento.AgregarUnidadApoyo(unidad, agente.AgenteId, ahoraUtc, yaLlego: false, tipo);
        // El apoyo designado debe confirmar desde la app que vio el aviso (o marcar «Llegué»)
        evento.EsperarAcuse(unidad.Id, ahoraUtc);
        unidad.RegistrarAsignacion();
        try
        {
            await uow.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyException)
        {
            throw new ConflictException($"La {nombre} {unidad.Ficha} acaba de recibir otro evento. Actualice la lista y vuelva a intentar.");
        }

        var tipos = await db.EventoTiposEvento
            .Where(t => t.EventoId == evento.Id)
            .Select(t => t.TipoEvento!.Nombre)
            .Distinct()
            .OrderBy(n => n)
            .ToListAsync(cancellationToken);
        var mensaje = string.Join(", ", tipos) + (evento.Direccion is { } direccion ? $" · {direccion}" : string.Empty);

        var notificada = await NotificarAsync(
            unidad.Id,
            new NotificacionUnidad(TiposNotificacion.ApoyoSolicitado, $"{TiposApoyo.Titulo(tipo)} solicitada · evento No. {evento.Id}", mensaje, ahoraUtc, evento.Id, agente.AgenteId),
            cancellationToken);

        // La unidad principal (la que pidió el apoyo) sabe qué unidad va en camino
        var principal = evento.UnidadPrincipal;
        await NotificarAsync(
            principal.UnidadId,
            new NotificacionUnidad(
                TiposNotificacion.ApoyoDesignado,
                $"{TiposApoyo.Titulo(tipo)} designada · evento No. {evento.Id}",
                $"La {nombre} {unidad.Ficha} va en camino al lugar.",
                ahoraUtc,
                evento.Id,
                principal.AgenteId),
            cancellationToken);

        return new DesignarApoyoResult(evento.Id, unidad.Id, unidad.Ficha, agente.AgenteId, tipo, notificada);
    }

    /// <summary>La designación ya quedó guardada: si la notificación falla, la unidad la ve en sus eventos asignados.</summary>
    private async Task<bool> NotificarAsync(int unidadId, NotificacionUnidad notificacion, CancellationToken cancellationToken)
    {
        if (!conexiones.EstaConectada(unidadId)) return false;
        try
        {
            await notificador.NotificarUnidadesAsync([unidadId], notificacion, cancellationToken);
            return true;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }
}
