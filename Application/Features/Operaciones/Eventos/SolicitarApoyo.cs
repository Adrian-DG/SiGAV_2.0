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

// Apoyo de ambulancia (la unidad alfa de SiGAV 1.0): la unidad en campo la pide a la central
// (SolicitudesAmbulancia.cs) y la central designa una o varias ambulancias con sesión abierta en la
// app. Cada una queda en el evento como apoyo solicitado (con la hora), recibe la notificación, lo ve
// en sus eventos asignados y, al llegar, lo confirma (PATCH /eventos/{id}/llegada-apoyo) o registra
// directamente la atención de sus pacientes (PUT /eventos/{id}/atenciones).

/// <summary>
/// Quién designa la ambulancia: solo la central (front desk con eventos.asignar); la app la pide con
/// SolicitarAmbulanciaCommand. El evento debe estar activo y sin completar.
/// </summary>
internal static class ApoyoAcceso
{
    public static void AsegurarPuedeSolicitar(Evento evento, ICurrentUserService currentUser)
    {
        if (!EventoAcceso.EsWeb(currentUser))
            throw new ForbiddenException("La central designa la ambulancia: desde la app, solicítela con POST /eventos/{id}/solicitud-ambulancia.");
        if (!currentUser.Permisos.Contains(Permisos.EventosAsignar))
            throw new ForbiddenException("Necesita el permiso para asignar eventos para designar una ambulancia.");

        if (!evento.IsActive) throw new ConflictException("El evento está anulado.");
        if (evento.Estado == EstadoEventoEnum.Completado)
            throw new ConflictException("El evento ya fue completado: no se puede solicitar una ambulancia.");
    }
}

// Query: ambulancias con sesión abierta en la app que aún no participan en el evento. Primero las del
// tramo del evento y, dentro de cada grupo, las disponibles.
public record GetAmbulanciasDisponiblesQuery(int EventoId) : IRequest<IReadOnlyList<UnidadDisponibilidadViewModel>>;

public class GetAmbulanciasDisponiblesQueryHandler(
    IEventoRepository eventos,
    IReadDbContext db,
    IConexionesUnidades conexiones,
    ICurrentUserService currentUser,
    TimeProvider timeProvider) : IRequestHandler<GetAmbulanciasDisponiblesQuery, IReadOnlyList<UnidadDisponibilidadViewModel>>
{
    public async Task<IReadOnlyList<UnidadDisponibilidadViewModel>> Handle(GetAmbulanciasDisponiblesQuery request, CancellationToken cancellationToken)
    {
        var evento = await eventos.GetByIdAsync(request.EventoId, cancellationToken)
            ?? throw new NotFoundException("El evento", request.EventoId);
        ApoyoAcceso.AsegurarPuedeSolicitar(evento, currentUser);

        var enElEvento = evento.Unidades.Select(u => u.UnidadId).ToHashSet();
        var unidades = await DisponibilidadUnidades.CalcularAsync(db, conexiones, timeProvider.GetUtcNow().UtcDateTime, null, cancellationToken);

        return unidades
            .Where(u => u.EsAmbulancia && !enElEvento.Contains(u.UnidadId))
            .OrderByDescending(u => evento.TramoId is { } tramoId && u.TramoId == tramoId)
            .ThenByDescending(u => u.Disponible)
            .ThenBy(u => u.Estado)
            .ThenBy(u => u.Ficha)
            .ToList();
    }
}

/// <summary>
/// Pide la ambulancia <see cref="UnidadId"/> como apoyo del evento. <see cref="AgenteId"/>: el agente de la
/// ambulancia que acude; sin indicar, el primero libre (el de la sesión antes que su componente).
/// </summary>
public record SolicitarApoyoEventoCommand(int EventoId, int UnidadId, int? AgenteId = null) : IRequest<SolicitarApoyoResult>;

/// <summary><see cref="Notificada"/>: la ambulancia tenía la app conectada y recibió la notificación.</summary>
public record SolicitarApoyoResult(int EventoId, int UnidadId, string Ficha, int AgenteId, bool Notificada);

public class SolicitarApoyoEventoCommandValidator : AbstractValidator<SolicitarApoyoEventoCommand>
{
    public SolicitarApoyoEventoCommandValidator()
    {
        RuleFor(x => x.UnidadId).GreaterThan(0).WithMessage("Seleccione la ambulancia.");
        RuleFor(x => x.AgenteId).GreaterThan(0).When(x => x.AgenteId.HasValue).WithMessage("El agente no es válido.");
    }
}

public class SolicitarApoyoEventoCommandHandler(
    IEventoRepository eventos,
    IUnidadRepository unidades,
    IReadDbContext db,
    IConexionesUnidades conexiones,
    INotificadorUnidades notificador,
    ICurrentUserService currentUser,
    IUnitOfWork uow,
    TimeProvider timeProvider) : IRequestHandler<SolicitarApoyoEventoCommand, SolicitarApoyoResult>
{
    public async Task<SolicitarApoyoResult> Handle(SolicitarApoyoEventoCommand request, CancellationToken cancellationToken)
    {
        var ahoraUtc = timeProvider.GetUtcNow().UtcDateTime;

        var evento = await eventos.GetByIdAsync(request.EventoId, cancellationToken)
            ?? throw new NotFoundException("El evento", request.EventoId);
        ApoyoAcceso.AsegurarPuedeSolicitar(evento, currentUser);
        if (evento.Unidades.Any(u => u.UnidadId == request.UnidadId))
            throw new ConflictException("La unidad ya participa en el evento.");

        var disponibilidad = (await DisponibilidadUnidades.CalcularAsync(db, conexiones, ahoraUtc, request.UnidadId, cancellationToken))
            .FirstOrDefault()
            ?? throw new ConflictException("La ambulancia no tiene una sesión abierta en la app: no puede recibir la solicitud.");
        if (!disponibilidad.EsAmbulancia)
            throw new ConflictException($"La unidad {disponibilidad.Ficha} no es una ambulancia.");

        AgenteDisponibilidadViewModel agente;
        if (request.AgenteId is { } agenteId)
        {
            agente = disponibilidad.Agentes.FirstOrDefault(a => a.AgenteId == agenteId)
                ?? throw new ConflictException($"El agente indicado no opera la ambulancia {disponibilidad.Ficha} en esta sesión.");
            if (!agente.Disponible)
                throw new ConflictException((agente.EventoId is { } otro
                    ? $"{agente.Rango} {agente.Nombre} ya atiende el evento No. {otro}."
                    : $"{agente.Rango} {agente.Nombre} ya atiende un evento registrado en la app.").Trim());
        }
        else
        {
            agente = disponibilidad.Agentes.FirstOrDefault(a => a.Disponible)
                ?? throw new ConflictException($"La ambulancia {disponibilidad.Ficha} no está disponible: su personal atiende otro evento.");
        }

        var unidad = await unidades.GetConDenominacionAsync(request.UnidadId, cancellationToken)
            ?? throw new NotFoundException("La unidad", request.UnidadId);

        evento.AgregarUnidadApoyo(unidad, agente.AgenteId, ahoraUtc, yaLlego: false);
        await uow.SaveChangesAsync(cancellationToken);

        var tipos = await db.EventoTiposEvento
            .Where(t => t.EventoId == evento.Id)
            .Select(t => t.TipoEvento!.Nombre)
            .Distinct()
            .OrderBy(n => n)
            .ToListAsync(cancellationToken);
        var mensaje = string.Join(", ", tipos) + (evento.Direccion is { } direccion ? $" · {direccion}" : string.Empty);

        var notificada = await NotificarAsync(
            unidad.Id,
            new NotificacionUnidad(TiposNotificacion.ApoyoSolicitado, $"Ambulancia solicitada · evento No. {evento.Id}", mensaje, ahoraUtc, evento.Id, agente.AgenteId),
            cancellationToken);

        return new SolicitarApoyoResult(evento.Id, unidad.Id, unidad.Ficha, agente.AgenteId, notificada);
    }

    /// <summary>La solicitud ya quedó guardada: si la notificación falla, la ambulancia la ve en sus eventos asignados.</summary>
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
