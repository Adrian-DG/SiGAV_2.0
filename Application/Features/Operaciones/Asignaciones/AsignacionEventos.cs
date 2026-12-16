using Application.Common;
using Application.Contracts;
using Application.Contracts.Notificaciones;
using Application.Exceptions;
using Application.Features.Operaciones.Eventos;
using Domain.Entities.Operaciones;
using Domain.Enums;
using Domain.Repositories;
using Domain.ValueObjects;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Operaciones.Asignaciones;

// Query: unidades con sesión abierta en la app y si pueden recibir un evento (disponibles primero).
public record GetUnidadesDisponiblesQuery : IRequest<IReadOnlyList<UnidadDisponibilidadViewModel>>;

public class GetUnidadesDisponiblesQueryHandler(IReadDbContext db, IConexionesUnidades conexiones, TimeProvider timeProvider)
    : IRequestHandler<GetUnidadesDisponiblesQuery, IReadOnlyList<UnidadDisponibilidadViewModel>>
{
    public async Task<IReadOnlyList<UnidadDisponibilidadViewModel>> Handle(GetUnidadesDisponiblesQuery request, CancellationToken cancellationToken)
        => await DisponibilidadUnidades.CalcularAsync(db, conexiones, timeProvider.GetUtcNow().UtcDateTime, null, cancellationToken);
}

/// <summary>
/// Evento creado por el call center y asignado a una unidad disponible. Queda pendiente: la unidad lo
/// ve en la app (GET /eventos/asignados) y recibe una notificación si está conectada.
/// <see cref="AgenteId"/>: el agente de la unidad que lo atiende; sin indicar, el primero libre
/// (el de la sesión antes que su componente).
/// <see cref="RequestId"/>: clave que genera el front desk por envío del formulario; un reintento (doble
/// clic, respuesta perdida) devuelve el evento ya creado en lugar de crear otro.
/// <see cref="FechaHoraReporteUtc"/>: cuándo llegó el reporte (el front desk envía cuándo abrió el formulario,
/// es decir, cuándo atendió la llamada); sin indicar, la hora de guardado. Así el tiempo de despacho
/// (reporte → asignación) incluye el tiempo en tomar los datos.
/// </summary>
public record AsignarEventoCommand(
    decimal Latitud,
    decimal Longitud,
    int MunicipioId,
    IReadOnlyList<int> TipoEventoIds,
    int UnidadId,
    int? AgenteId = null,
    int? TramoId = null,
    string? Direccion = null,
    string? Comentario = null,
    CanalReporteEnum CanalReporte = CanalReporteEnum.CallCenter,
    Guid? RequestId = null,
    DateTime? FechaHoraReporteUtc = null) : IRequest<AsignarEventoResult>;

/// <summary>
/// <see cref="Notificada"/>: la unidad tenía la app conectada y se le envió la notificación.
/// <see cref="EsDuplicado"/>: reintento con un <c>requestId</c> ya usado; es el evento creado antes
/// (no se vuelve a notificar: <see cref="Notificada"/> indica si la unidad está conectada ahora).
/// </summary>
public record AsignarEventoResult(int Id, int UnidadId, int AgenteId, bool Notificada, bool EsDuplicado = false);

public class AsignarEventoCommandValidator : AbstractValidator<AsignarEventoCommand>
{
    private const int MaxTipos = 20;

    /// <summary>
    /// Un formulario abierto más tiempo que esto no es un reporte en curso: para registrar uno viejo se corrige
    /// la hora después (corrección con motivo, que queda en el historial).
    /// </summary>
    public static readonly TimeSpan AntiguedadMaximaReporte = TimeSpan.FromHours(12);

    public AsignarEventoCommandValidator(IReadDbContext db, TimeProvider timeProvider)
    {
        RuleFor(x => x.Latitud).InclusiveBetween(-90, 90).WithMessage("La latitud debe estar entre -90 y 90.");
        RuleFor(x => x.Longitud).InclusiveBetween(-180, 180).WithMessage("La longitud debe estar entre -180 y 180.");
        RuleFor(x => x.MunicipioId)
            .GreaterThan(0).WithMessage("El municipio es requerido.")
            .MustAsync((id, ct) => db.Municipios.ExisteActivoAsync(id, ct)).WithMessage("El municipio especificado no existe.");
        RuleFor(x => x.TramoId!.Value)
            .MustAsync((id, ct) => db.Tramos.ExisteActivoAsync(id, ct)).WithMessage("El tramo especificado no existe.")
            .When(x => x.TramoId is > 0);
        RuleFor(x => x.TipoEventoIds)
            .NotEmpty().WithMessage("Seleccione al menos un tipo de evento.")
            .Must(t => t is null || t.Count <= MaxTipos).WithMessage($"No se pueden indicar más de {MaxTipos} tipos de evento.")
            .MustAsync((ids, ct) => db.TiposEvento.ExistenActivosAsync(ids, ct))
            .WithMessage("Uno o más tipos de evento no existen.");
        RuleFor(x => x.UnidadId).GreaterThan(0).WithMessage("Seleccione la unidad que atenderá el evento.");
        RuleFor(x => x.AgenteId).GreaterThan(0).When(x => x.AgenteId.HasValue).WithMessage("El agente no es válido.");
        RuleFor(x => x.Direccion).MaximumLength(Evento.DireccionMaxLength);
        RuleFor(x => x.Comentario).MaximumLength(Evento.ComentarioMaxLength);
        RuleFor(x => x.CanalReporte)
            .IsInEnum().WithMessage("El canal de reporte no es válido.")
            .NotEqual(CanalReporteEnum.AgenteCampo).WithMessage("Un evento asignado no puede tener el canal Agente en campo.");
        RuleFor(x => x.RequestId).NotEqual(Guid.Empty).WithMessage("La clave de idempotencia (requestId) no es válida.");
        // El futuro lo rechaza el dominio (con la tolerancia de reloj)
        RuleFor(x => x.FechaHoraReporteUtc!.Value)
            .Must(f => timeProvider.GetUtcNow().UtcDateTime - f.ToUniversalTime() <= AntiguedadMaximaReporte)
            .WithName("FechaHoraReporteUtc")
            .WithMessage($"La hora del reporte no puede tener más de {AntiguedadMaximaReporte.TotalHours:0} horas.")
            .When(x => x.FechaHoraReporteUtc.HasValue);
    }
}

public class AsignarEventoCommandHandler(
    IEventoRepository eventos,
    IUnidadRepository unidades,
    IReadDbContext db,
    IConexionesUnidades conexiones,
    INotificadorUnidades notificador,
    IUnitOfWork uow,
    TimeProvider timeProvider) : IRequestHandler<AsignarEventoCommand, AsignarEventoResult>
{
    public async Task<AsignarEventoResult> Handle(AsignarEventoCommand request, CancellationToken cancellationToken)
    {
        // Reintento de un envío ya registrado: se devuelve el mismo evento
        if (request.RequestId is { } requestId
            && await eventos.GetIdByRequestIdAsync(requestId, cancellationToken) is { } existente)
            return await DuplicadoAsync(existente, cancellationToken);

        var ahoraUtc = timeProvider.GetUtcNow().UtcDateTime;

        // La unidad se lee antes que la disponibilidad: su versión de asignación es la que se compara al guardar
        var unidad = await unidades.GetConDenominacionAsync(request.UnidadId, cancellationToken)
            ?? throw new NotFoundException("La unidad", request.UnidadId);

        var disponibilidad = await DisponibilidadUnidades.ObtenerAsync(db, conexiones, ahoraUtc, request.UnidadId, "recibir eventos", cancellationToken);
        var agente = DisponibilidadUnidades.ElegirAgente(disponibilidad, request.AgenteId, $"unidad {disponibilidad.Ficha}");

        var evento = Evento.Registrar(
            request.RequestId,
            request.CanalReporte,
            new Coordenada(request.Latitud, request.Longitud),
            request.MunicipioId,
            request.TramoId ?? unidad.Denominacion?.TramoId,
            request.Direccion,
            request.Comentario,
            request.FechaHoraReporteUtc ?? ahoraUtc,
            request.TipoEventoIds,
            unidad,
            agente.AgenteId,
            ahoraUtc);

        await PrioridadEvento.AplicarAsync(db, evento, ahoraUtc, cancellationToken);
        evento.ConfirmarRegistro(ahoraUtc);
        // La central espera que la unidad confirme desde la app que vio el evento (PATCH /eventos/{id}/recibido)
        evento.EsperarAcuse(unidad.Id, ahoraUtc);
        unidad.RegistrarAsignacion();

        eventos.Add(evento);
        try
        {
            await uow.SaveChangesAsync(cancellationToken);
        }
        catch (DuplicateKeyException) when (request.RequestId is { } rid)
        {
            // Dos envíos simultáneos con la misma clave: el otro ganó la carrera
            var ganador = await eventos.GetIdByRequestIdAsync(rid, cancellationToken);
            if (ganador is null) throw;
            return await DuplicadoAsync(ganador.Value, cancellationToken);
        }
        catch (ConcurrencyException)
        {
            throw new ConflictException($"La unidad {unidad.Ficha} acaba de recibir otro evento. Actualice la lista de unidades y vuelva a intentar.");
        }

        var notificada = await AvisosEvento.NotificarAsync(
            conexiones,
            notificador,
            [unidad.Id],
            new NotificacionUnidad(
                TiposNotificacion.EventoAsignado,
                $"Evento asignado No. {evento.Id}",
                await AvisosEvento.ResumenAsync(db, evento.Id, evento.Direccion, cancellationToken),
                ahoraUtc,
                evento.Id,
                agente.AgenteId),
            cancellationToken);

        return new AsignarEventoResult(evento.Id, unidad.Id, agente.AgenteId, notificada);
    }

    /// <summary>El evento ya creado con esa clave, con su unidad responsable actual.</summary>
    private async Task<AsignarEventoResult> DuplicadoAsync(int eventoId, CancellationToken cancellationToken)
    {
        var principal = await db.EventoUnidades
            .Where(u => u.EventoId == eventoId && u.Rol == RolUnidadEventoEnum.Principal && u.RetiradaUtc == null)
            .Select(u => new { u.UnidadId, u.AgenteId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new ConflictException($"La clave de la solicitud ya se usó en el evento No. {eventoId}.");
        return new AsignarEventoResult(eventoId, principal.UnidadId, principal.AgenteId, conexiones.EstaConectada(principal.UnidadId), EsDuplicado: true);
    }
}

/// <summary>Mensaje del call center a las unidades indicadas o, sin indicar, a todas las conectadas.</summary>
public record EnviarNotificacionCommand(string Titulo, string Mensaje, IReadOnlyList<int>? UnidadIds = null) : IRequest<EnviarNotificacionResult>;

/// <summary><see cref="UnidadesConectadas"/>: cuántas de las destinatarias la recibieron (tenían la app conectada).</summary>
public record EnviarNotificacionResult(int UnidadesConectadas);

public class EnviarNotificacionCommandValidator : AbstractValidator<EnviarNotificacionCommand>
{
    public const int TituloMaxLength = 100;
    public const int MensajeMaxLength = 500;
    public const int MaxUnidades = 500;

    public EnviarNotificacionCommandValidator()
    {
        RuleFor(x => x.Titulo)
            .NotEmpty().WithMessage("El título es requerido.")
            .MaximumLength(TituloMaxLength).WithMessage($"El título no puede exceder {TituloMaxLength} caracteres.");
        RuleFor(x => x.Mensaje)
            .NotEmpty().WithMessage("El mensaje es requerido.")
            .MaximumLength(MensajeMaxLength).WithMessage($"El mensaje no puede exceder {MensajeMaxLength} caracteres.");
        RuleFor(x => x.UnidadIds)
            .Must(ids => ids is null || ids.Count > 0).WithMessage("Seleccione al menos una unidad o envíe a todas.")
            .Must(ids => ids is null || ids.Count <= MaxUnidades).WithMessage($"No se puede enviar a más de {MaxUnidades} unidades a la vez.");
    }
}

public class EnviarNotificacionCommandHandler(
    INotificadorUnidades notificador,
    IConexionesUnidades conexiones,
    TimeProvider timeProvider) : IRequestHandler<EnviarNotificacionCommand, EnviarNotificacionResult>
{
    public async Task<EnviarNotificacionResult> Handle(EnviarNotificacionCommand request, CancellationToken cancellationToken)
    {
        var notificacion = new NotificacionUnidad(
            TiposNotificacion.General,
            request.Titulo.Trim(),
            request.Mensaje.Trim(),
            timeProvider.GetUtcNow().UtcDateTime);

        if (request.UnidadIds is null)
        {
            await notificador.NotificarTodasAsync(notificacion, cancellationToken);
            return new EnviarNotificacionResult(conexiones.Conectadas().Count);
        }

        var unidadIds = request.UnidadIds.Distinct().ToList();
        await notificador.NotificarUnidadesAsync(unidadIds, notificacion, cancellationToken);
        return new EnviarNotificacionResult(unidadIds.Count(conexiones.EstaConectada));
    }
}
