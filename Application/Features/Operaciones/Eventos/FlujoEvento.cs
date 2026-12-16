using Application.Contracts;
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

// Flujo del evento después de registrarlo: la espera del apoyo (grúa o ambulancia) mientras la unidad da
// seguridad, el paso del evento a otra unidad (traspaso en campo o reasignación de la central) y la
// prioridad fijada por la central. Cada cambio queda en el historial del evento (lo escribe el dominio).

// ---------------------------------------------------------------- Espera de apoyo

// Command: la unidad principal da seguridad en el lugar mientras llega el apoyo que pidió
// (En curso → En espera de apoyo). 409 si no hay apoyo en camino.
public record MarcarEnEsperaApoyoCommand(int EventoId) : IRequest;

public class MarcarEnEsperaApoyoCommandHandler(
    IEventoRepository eventos,
    ICurrentUserService currentUser,
    IUnitOfWork uow,
    TimeProvider timeProvider) : IRequestHandler<MarcarEnEsperaApoyoCommand, Unit>
{
    public async Task<Unit> Handle(MarcarEnEsperaApoyoCommand request, CancellationToken cancellationToken)
    {
        var evento = await eventos.GetByIdAsync(request.EventoId, cancellationToken)
            ?? throw new NotFoundException("El evento", request.EventoId);
        EventoAcceso.AsegurarPuedeOperar(evento, currentUser);

        evento.MarcarEnEsperaApoyo(timeProvider.GetUtcNow().UtcDateTime);

        await uow.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

// Command: la unidad principal retoma la atención sin esperar más (En espera de apoyo → En curso).
// Al llegar el apoyo esto ocurre solo.
public record ReanudarAtencionCommand(int EventoId, string? Motivo = null) : IRequest;

public class ReanudarAtencionCommandValidator : AbstractValidator<ReanudarAtencionCommand>
{
    public ReanudarAtencionCommandValidator()
        => RuleFor(x => x.Motivo).MaximumLength(Domain.Entities.Historico.EventoHistorial.MotivoMaxLength)
            .WithMessage($"El motivo no puede exceder {Domain.Entities.Historico.EventoHistorial.MotivoMaxLength} caracteres.");
}

public class ReanudarAtencionCommandHandler(
    IEventoRepository eventos,
    ICurrentUserService currentUser,
    IUnitOfWork uow,
    TimeProvider timeProvider) : IRequestHandler<ReanudarAtencionCommand, Unit>
{
    public async Task<Unit> Handle(ReanudarAtencionCommand request, CancellationToken cancellationToken)
    {
        var evento = await eventos.GetByIdAsync(request.EventoId, cancellationToken)
            ?? throw new NotFoundException("El evento", request.EventoId);
        EventoAcceso.AsegurarPuedeOperar(evento, currentUser);

        evento.ReanudarAtencion(timeProvider.GetUtcNow().UtcDateTime, request.Motivo);

        await uow.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

// ---------------------------------------------------------------- Cambio de unidad responsable

/// <summary>Resultado de pasar el evento a otra unidad. <see cref="Notificada"/>: la nueva recibió el aviso al momento.</summary>
public record CambioUnidadEventoResult(int EventoId, int UnidadId, string Ficha, int AgenteId, EstadoEventoEnum Estado, bool Notificada);

// Command: la unidad principal entrega el evento a una unidad de apoyo que ya está en el lugar (p. ej. la
// ambulancia que trasladará a los heridos), que pasa a ser la principal y lo cerrará. La que entrega queda
// como apoyo retirado. También desde el front desk.
public record TraspasarEventoCommand(int EventoId, int UnidadId) : IRequest<CambioUnidadEventoResult>;

public class TraspasarEventoCommandValidator : AbstractValidator<TraspasarEventoCommand>
{
    public TraspasarEventoCommandValidator()
        => RuleFor(x => x.UnidadId).GreaterThan(0).WithMessage("Indique la unidad que recibe el evento.");
}

public class TraspasarEventoCommandHandler(
    IEventoRepository eventos,
    IUnidadRepository unidades,
    ICurrentUserService currentUser,
    IConexionesUnidades conexiones,
    INotificadorUnidades notificador,
    IUnitOfWork uow,
    TimeProvider timeProvider) : IRequestHandler<TraspasarEventoCommand, CambioUnidadEventoResult>
{
    public async Task<CambioUnidadEventoResult> Handle(TraspasarEventoCommand request, CancellationToken cancellationToken)
    {
        var evento = await eventos.GetByIdAsync(request.EventoId, cancellationToken)
            ?? throw new NotFoundException("El evento", request.EventoId);
        EventoAcceso.AsegurarPuedeOperar(evento, currentUser);

        var participacion = evento.Unidades.FirstOrDefault(u => u.UnidadId == request.UnidadId)
            ?? throw new ConflictException("La unidad indicada no participa en el evento: solo se entrega a un apoyo que ya llegó.");
        var unidad = await unidades.GetConDenominacionAsync(request.UnidadId, cancellationToken)
            ?? throw new NotFoundException("La unidad", request.UnidadId);

        var anterior = evento.UnidadPrincipal.UnidadId;
        var ahoraUtc = timeProvider.GetUtcNow().UtcDateTime;
        evento.CambiarUnidadPrincipal(unidad, participacion.AgenteId, ahoraUtc, traspaso: true);

        await uow.SaveChangesAsync(cancellationToken);

        var notificada = await AvisosEvento.NotificarCambioUnidadAsync(
            conexiones, notificador, evento, anterior, unidad.Ficha, participacion.AgenteId, ahoraUtc,
            $"Le entregaron el evento No. {evento.Id}: su unidad es ahora la responsable y lo cierra.",
            $"El evento No. {evento.Id} quedó a cargo de {unidad.Ficha}.",
            cancellationToken);

        return new CambioUnidadEventoResult(evento.Id, unidad.Id, unidad.Ficha, participacion.AgenteId, evento.Estado, notificada);
    }
}

// Command (front desk, eventos.asignar): la central pasa el evento a otra unidad (p. ej. de una motorizada
// a una móvil), con motivo. Si la nueva no está en el lugar, el evento vuelve a pendiente hasta que llegue.
// La nueva debe tener sesión abierta en la app y un agente libre, salvo que ya participe en el evento.
public record ReasignarEventoCommand(int EventoId, int UnidadId, string Motivo, int? AgenteId = null) : IRequest<CambioUnidadEventoResult>;

public class ReasignarEventoCommandValidator : AbstractValidator<ReasignarEventoCommand>
{
    public ReasignarEventoCommandValidator()
    {
        RuleFor(x => x.UnidadId).GreaterThan(0).WithMessage("Indique la unidad que recibe el evento.");
        RuleFor(x => x.AgenteId).GreaterThan(0).When(x => x.AgenteId.HasValue).WithMessage("El agente no es válido.");
        RuleFor(x => x.Motivo)
            .NotEmpty().WithMessage("Indique el motivo de la reasignación.")
            .MaximumLength(Domain.Entities.Historico.EventoHistorial.MotivoMaxLength)
            .WithMessage($"El motivo no puede exceder {Domain.Entities.Historico.EventoHistorial.MotivoMaxLength} caracteres.");
    }
}

public class ReasignarEventoCommandHandler(
    IEventoRepository eventos,
    IUnidadRepository unidades,
    IReadDbContext db,
    ICurrentUserService currentUser,
    IConexionesUnidades conexiones,
    INotificadorUnidades notificador,
    IUnitOfWork uow,
    TimeProvider timeProvider) : IRequestHandler<ReasignarEventoCommand, CambioUnidadEventoResult>
{
    public async Task<CambioUnidadEventoResult> Handle(ReasignarEventoCommand request, CancellationToken cancellationToken)
    {
        if (!EventoAcceso.EsWeb(currentUser))
            throw new ForbiddenException("La reasignación la hace el centro de operaciones; desde la app, entregue el evento al apoyo que llegó.");

        var evento = await eventos.GetByIdAsync(request.EventoId, cancellationToken)
            ?? throw new NotFoundException("El evento", request.EventoId);
        if (!evento.IsActive) throw new ConflictException("El evento está anulado.");
        if (evento.Estado == EstadoEventoEnum.Completado)
            throw new ConflictException("El evento ya fue completado: no se puede reasignar.");

        var ahoraUtc = timeProvider.GetUtcNow().UtcDateTime;
        // La unidad se lee antes que la disponibilidad: su versión de asignación es la que se compara al guardar
        var unidad = await unidades.GetConDenominacionAsync(request.UnidadId, cancellationToken)
            ?? throw new NotFoundException("La unidad", request.UnidadId);
        var agenteId = await ElegirAgenteAsync(evento, request, ahoraUtc, cancellationToken);

        var anterior = evento.UnidadPrincipal.UnidadId;
        evento.CambiarUnidadPrincipal(unidad, agenteId, ahoraUtc, traspaso: false, request.Motivo);
        // La nueva responsable debe confirmar que vio la reasignación (aunque antes fuera apoyo del evento)
        evento.EsperarAcuse(unidad.Id, ahoraUtc);
        unidad.RegistrarAsignacion();

        try
        {
            await uow.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyException)
        {
            throw new ConflictException($"La unidad {unidad.Ficha} acaba de recibir otro evento o este evento cambió. Actualice y vuelva a intentar.");
        }

        var notificada = await AvisosEvento.NotificarCambioUnidadAsync(
            conexiones, notificador, evento, anterior, unidad.Ficha, agenteId, ahoraUtc,
            evento.Estado == EstadoEventoEnum.Pendiente
                ? $"El centro de operaciones le reasignó el evento No. {evento.Id}: diríjase al lugar."
                : $"El centro de operaciones le reasignó el evento No. {evento.Id}: su unidad es ahora la responsable.",
            $"El centro de operaciones pasó el evento No. {evento.Id} a {unidad.Ficha}: ya no debe atenderlo. Motivo: {request.Motivo.Trim()}",
            cancellationToken);

        return new CambioUnidadEventoResult(evento.Id, unidad.Id, unidad.Ficha, agenteId, evento.Estado, notificada);
    }

    /// <summary>
    /// Si la unidad sigue en el evento (p. ej. un apoyo en el lugar), su agente; si no, el indicado o el
    /// primero libre, como al asignar un evento.
    /// </summary>
    private async Task<int> ElegirAgenteAsync(Evento evento, ReasignarEventoCommand request, DateTime ahoraUtc, CancellationToken cancellationToken)
    {
        if (evento.Unidades.FirstOrDefault(u => u.UnidadId == request.UnidadId && u.RetiradaUtc is null) is { } participa
            && (request.AgenteId is null || request.AgenteId == participa.AgenteId))
            return participa.AgenteId;

        var disponibilidad = (await DisponibilidadUnidades.CalcularAsync(db, conexiones, ahoraUtc, request.UnidadId, cancellationToken))
            .FirstOrDefault()
            ?? throw new ConflictException("La unidad no tiene una sesión abierta en la app: no puede recibir el evento.");

        if (request.AgenteId is { } agenteId)
        {
            var agente = disponibilidad.Agentes.FirstOrDefault(a => a.AgenteId == agenteId)
                ?? throw new ConflictException($"El agente indicado no opera la unidad {disponibilidad.Ficha} en esta sesión.");
            if (!agente.Disponible && agente.EventoId != evento.Id)
                throw new ConflictException((agente.EventoId is { } otro
                    ? $"{agente.Rango} {agente.Nombre} ya atiende el evento No. {otro}."
                    : $"{agente.Rango} {agente.Nombre} ya atiende un evento registrado en la app.").Trim());
            return agente.AgenteId;
        }

        return (disponibilidad.Agentes.FirstOrDefault(a => a.Disponible)
            ?? throw new ConflictException($"La unidad {disponibilidad.Ficha} no tiene agentes disponibles: todos atienden un evento.")).AgenteId;
    }
}

// ---------------------------------------------------------------- Prioridad

// Command (front desk, eventos.asignar): la central fija la prioridad del evento; desde entonces la regla
// automática (heridos, ambulancia, accidente) ya no la cambia.
public record CambiarPrioridadEventoCommand(int EventoId, PrioridadEventoEnum Prioridad, string? Motivo = null) : IRequest;

public class CambiarPrioridadEventoCommandValidator : AbstractValidator<CambiarPrioridadEventoCommand>
{
    public CambiarPrioridadEventoCommandValidator()
    {
        RuleFor(x => x.Prioridad).IsInEnum().WithMessage("La prioridad no es válida.");
        RuleFor(x => x.Motivo).MaximumLength(Domain.Entities.Historico.EventoHistorial.MotivoMaxLength)
            .WithMessage($"El motivo no puede exceder {Domain.Entities.Historico.EventoHistorial.MotivoMaxLength} caracteres.");
    }
}

public class CambiarPrioridadEventoCommandHandler(
    IEventoRepository eventos,
    ICurrentUserService currentUser,
    IConexionesUnidades conexiones,
    INotificadorUnidades notificador,
    IUnitOfWork uow,
    TimeProvider timeProvider) : IRequestHandler<CambiarPrioridadEventoCommand, Unit>
{
    public async Task<Unit> Handle(CambiarPrioridadEventoCommand request, CancellationToken cancellationToken)
    {
        if (!EventoAcceso.EsWeb(currentUser))
            throw new ForbiddenException("La prioridad la fija el centro de operaciones.");

        var evento = await eventos.GetByIdAsync(request.EventoId, cancellationToken)
            ?? throw new NotFoundException("El evento", request.EventoId);
        if (!evento.IsActive) throw new ConflictException("El evento está anulado.");

        var anterior = evento.Prioridad;
        var ahoraUtc = timeProvider.GetUtcNow().UtcDateTime;
        evento.CambiarPrioridad(request.Prioridad, ahoraUtc, request.Motivo);

        await uow.SaveChangesAsync(cancellationToken);

        // Las unidades que aún lo atienden lo ven reordenado
        if (anterior != evento.Prioridad && evento.Estado != EstadoEventoEnum.Completado)
            await AvisosEvento.NotificarAsync(
                conexiones, notificador,
                evento.Unidades.Where(u => u.RetiradaUtc is null).Select(u => u.UnidadId).ToList(),
                new NotificacionUnidad(
                    TiposNotificacion.PrioridadCambiada,
                    $"Prioridad {PrioridadesEvento.Nombre(evento.Prioridad)} · evento No. {evento.Id}",
                    "El centro de operaciones cambió la prioridad del evento.",
                    ahoraUtc,
                    evento.Id),
                cancellationToken);

        return Unit.Value;
    }
}

public static class PrioridadesEvento
{
    public static string Nombre(PrioridadEventoEnum prioridad) => prioridad switch
    {
        PrioridadEventoEnum.Critica => "crítica",
        PrioridadEventoEnum.Alta => "alta",
        _ => "normal"
    };
}

// ---------------------------------------------------------------- Avisos

internal static class AvisosEvento
{
    /// <summary>
    /// El cambio ya quedó guardado: si el aviso falla, las unidades lo ven al refrescar sus eventos
    /// asignados. Devuelve si alguna estaba conectada y se le envió.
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
}

// ---------------------------------------------------------------- Servicio de grúa

// Command (app): la grúa de apoyo registra el vehículo que remolcó y a dónde lo llevó (la foto se sube aparte
// como evidencia). Si era un apoyo solicitado, confirma su llegada. Se admite con el evento completado.
// Idempotente por requestId: el reenvío devuelve el mismo servicio con EsDuplicado.
public record RegistrarServicioGruaCommand(
    int EventoId,
    string? Placa,
    string? Vehiculo,
    string Destino,
    string? Comentario = null,
    Guid? RequestId = null) : IRequest<ServicioGruaResult>;

public record ServicioGruaResult(int Id, int EventoId, DateTime RegistradoUtc, bool EsDuplicado = false);

public class RegistrarServicioGruaCommandValidator : AbstractValidator<RegistrarServicioGruaCommand>
{
    public RegistrarServicioGruaCommandValidator()
    {
        RuleFor(x => x).Must(x => !string.IsNullOrWhiteSpace(x.Placa) || !string.IsNullOrWhiteSpace(x.Vehiculo))
            .WithName("Placa").WithMessage("Indique la placa o la descripción del vehículo remolcado.");
        RuleFor(x => x.Placa).MaximumLength(ServicioGrua.PlacaMaxLength)
            .WithMessage($"La placa no puede superar {ServicioGrua.PlacaMaxLength} caracteres.");
        RuleFor(x => x.Vehiculo).MaximumLength(ServicioGrua.VehiculoMaxLength)
            .WithMessage($"La descripción del vehículo no puede superar {ServicioGrua.VehiculoMaxLength} caracteres.");
        RuleFor(x => x.Destino)
            .NotEmpty().WithMessage("Indique a dónde se llevó el vehículo.")
            .MaximumLength(ServicioGrua.DestinoMaxLength).WithMessage($"El destino no puede superar {ServicioGrua.DestinoMaxLength} caracteres.");
        RuleFor(x => x.Comentario).MaximumLength(ServicioGrua.ComentarioMaxLength)
            .WithMessage($"El comentario no puede superar {ServicioGrua.ComentarioMaxLength} caracteres.");
    }
}

public class RegistrarServicioGruaCommandHandler(
    IEventoRepository eventos,
    IReadDbContext db,
    ICurrentUserService currentUser,
    IUnitOfWork uow,
    TimeProvider timeProvider) : IRequestHandler<RegistrarServicioGruaCommand, ServicioGruaResult>
{
    public async Task<ServicioGruaResult> Handle(RegistrarServicioGruaCommand request, CancellationToken cancellationToken)
    {
        var unidadId = EventoAcceso.UnidadDeAlcance(currentUser)
            ?? throw new ForbiddenException("El servicio de grúa lo registra la grúa desde la app.");

        if (request.RequestId is { } clave
            && await db.ServiciosGrua.Where(s => s.RequestId == clave).Select(s => new { s.Id, s.EventoId, s.RegistradoUtc })
                .FirstOrDefaultAsync(cancellationToken) is { } previo)
            return new ServicioGruaResult(previo.Id, previo.EventoId, previo.RegistradoUtc, EsDuplicado: true);

        var evento = await eventos.GetByIdAsync(request.EventoId, cancellationToken)
            ?? throw new NotFoundException("El evento", request.EventoId);
        EventoAcceso.AsegurarParticipa(evento, currentUser);
        if (!evento.IsActive) throw new ConflictException("El evento está anulado.");

        var esGrua = await db.Unidades
            .Where(u => u.Id == unidadId)
            .Select(u => u.Denominacion != null && u.Denominacion.Nivel != null && u.Denominacion.Nivel.EsGrua)
            .FirstOrDefaultAsync(cancellationToken);
        if (!esGrua) throw new ForbiddenException("Solo una grúa registra el servicio de remolque.");

        var servicio = evento.RegistrarServicioGrua(
            unidadId, request.Placa, request.Vehiculo, request.Destino, request.Comentario,
            timeProvider.GetUtcNow().UtcDateTime, request.RequestId);

        await uow.SaveChangesAsync(cancellationToken);
        return new ServicioGruaResult(servicio.Id, evento.Id, servicio.RegistradoUtc);
    }
}
