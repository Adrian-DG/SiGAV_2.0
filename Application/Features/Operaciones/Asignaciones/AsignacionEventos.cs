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
    Guid? RequestId = null) : IRequest<AsignarEventoResult>;

/// <summary>
/// <see cref="Notificada"/>: la unidad tenía la app conectada y se le envió la notificación.
/// <see cref="EsDuplicado"/>: reintento con un <c>requestId</c> ya usado; es el evento creado antes
/// (no se vuelve a notificar: <see cref="Notificada"/> indica si la unidad está conectada ahora).
/// </summary>
public record AsignarEventoResult(int Id, int UnidadId, int AgenteId, bool Notificada, bool EsDuplicado = false);

public class AsignarEventoCommandValidator : AbstractValidator<AsignarEventoCommand>
{
    private const int MaxTipos = 20;

    public AsignarEventoCommandValidator(IReadDbContext db)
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

        var disponibilidad = (await DisponibilidadUnidades.CalcularAsync(db, conexiones, ahoraUtc, request.UnidadId, cancellationToken))
            .FirstOrDefault()
            ?? throw new ConflictException("La unidad no tiene una sesión abierta en la app: no puede recibir eventos.");

        AgenteDisponibilidadViewModel agente;
        if (request.AgenteId is { } agenteId)
        {
            agente = disponibilidad.Agentes.FirstOrDefault(a => a.AgenteId == agenteId)
                ?? throw new ConflictException($"El agente indicado no opera la unidad {disponibilidad.Ficha} en esta sesión.");
            if (!agente.Disponible)
                throw new ConflictException((agente.EventoId is { } eventoId
                    ? $"{agente.Rango} {agente.Nombre} ya atiende el evento No. {eventoId}."
                    : $"{agente.Rango} {agente.Nombre} ya atiende un evento registrado en la app.").Trim());
        }
        else
        {
            agente = disponibilidad.Agentes.FirstOrDefault(a => a.Disponible)
                ?? throw new ConflictException($"La unidad {disponibilidad.Ficha} no tiene agentes disponibles: todos atienden un evento.");
        }

        var evento = Evento.Registrar(
            request.RequestId,
            request.CanalReporte,
            new Coordenada(request.Latitud, request.Longitud),
            request.MunicipioId,
            request.TramoId ?? unidad.Denominacion?.TramoId,
            request.Direccion,
            request.Comentario,
            ahoraUtc,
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

        var tipos = await db.TiposEvento
            .Where(t => request.TipoEventoIds.Contains(t.Id))
            .OrderBy(t => t.Nombre)
            .Select(t => t.Nombre)
            .ToListAsync(cancellationToken);
        var mensaje = string.Join(", ", tipos) + (evento.Direccion is { } direccion ? $" · {direccion}" : string.Empty);

        var notificada = await NotificarAsync(
            [unidad.Id],
            new NotificacionUnidad(TiposNotificacion.EventoAsignado, $"Evento asignado No. {evento.Id}", mensaje, ahoraUtc, evento.Id, agente.AgenteId),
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

    /// <summary>
    /// El evento ya quedó guardado: un fallo al notificar no lo deshace (la app igual lo ve al
    /// consultar sus eventos asignados).
    /// </summary>
    private async Task<bool> NotificarAsync(IReadOnlyCollection<int> unidadIds, NotificacionUnidad notificacion, CancellationToken cancellationToken)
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
