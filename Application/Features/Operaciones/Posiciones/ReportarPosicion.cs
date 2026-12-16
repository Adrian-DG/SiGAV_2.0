using Application.Contracts;
using Application.Contracts.Notificaciones;
using Application.Exceptions;
using Domain.Entities.Operaciones;
using Domain.Enums;
using Domain.Repositories;
using Domain.ValueObjects;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Operaciones.Posiciones;

/// <summary>
/// Posición actual de la unidad, enviada por la app móvil cada ~30 s mientras hay sesión.
/// La unidad y el agente salen del token, nunca del cuerpo. <see cref="AgentesOcupados"/>: agentes de la
/// sesión (el agente o su componente) que atienden un evento que la app aún tiene en el dispositivo;
/// null en versiones de la app que no lo envían.
/// La respuesta lleva los avisos de la central que la unidad aún no confirmó: la app los muestra desde la
/// tarea de ubicación en segundo plano, cuando SignalR no está conectado (app cerrada o pantalla bloqueada).
/// </summary>
public record ReportarPosicionCommand(
    decimal Latitud,
    decimal Longitud,
    double? PrecisionMetros,
    double? Rumbo,
    double? VelocidadKmh,
    DateTime FechaHoraGpsUtc,
    IReadOnlyList<int>? AgentesOcupados = null) : IRequest<ReportarPosicionResult>;

// Validator
public class ReportarPosicionCommandValidator : AbstractValidator<ReportarPosicionCommand>
{
    public ReportarPosicionCommandValidator()
    {
        RuleFor(x => x.Latitud).InclusiveBetween(-90, 90).WithMessage("La latitud debe estar entre -90 y 90.");
        RuleFor(x => x.Longitud).InclusiveBetween(-180, 180).WithMessage("La longitud debe estar entre -180 y 180.");
        RuleFor(x => x).Must(x => x.Latitud != 0 || x.Longitud != 0)
            .WithName("Ubicacion").WithMessage("La coordenada (0, 0) no es una ubicación válida.");
        RuleFor(x => x.PrecisionMetros).InclusiveBetween(0, 100_000).When(x => x.PrecisionMetros is not null)
            .WithMessage("La precisión no es válida.");
        RuleFor(x => x.Rumbo).InclusiveBetween(0, 360).When(x => x.Rumbo is not null)
            .WithMessage("El rumbo debe estar entre 0 y 360 grados.");
        RuleFor(x => x.VelocidadKmh).InclusiveBetween(0, 400).When(x => x.VelocidadKmh is not null)
            .WithMessage("La velocidad no es válida.");
        RuleFor(x => x.FechaHoraGpsUtc).NotEmpty().WithMessage("La fecha de la lectura es requerida.");
        RuleFor(x => x.AgentesOcupados).Must(a => a is null || a.Count <= 2)
            .WithMessage("Una unidad tiene a lo sumo dos agentes.");
    }
}

// Handler
public class ReportarPosicionCommandHandler(
    ICurrentUserService currentUser,
    IUnidadRepository unidades,
    IUnidadPosicionRepository posiciones,
    IReadDbContext db,
    IUnitOfWork uow,
    TimeProvider timeProvider) : IRequestHandler<ReportarPosicionCommand, ReportarPosicionResult>
{
    public async Task<ReportarPosicionResult> Handle(ReportarPosicionCommand request, CancellationToken cancellationToken)
    {
        var unidadId = currentUser.UnidadId ?? throw new ForbiddenException("La sesión no tiene una unidad asociada.");
        var agenteId = currentUser.AgenteId ?? throw new ForbiddenException("La sesión no tiene un agente asociado.");
        var ahoraUtc = timeProvider.GetUtcNow().UtcDateTime;

        // La sesión (JWT) no se invalida al cambiar la unidad: se revisa aquí en cada envío. 403
        // le indica a la app que deje de enviar (la unidad fue desactivada, marcada No disponible o
        // perdió su denominación por una reasignación).
        var unidad = await unidades.GetByIdAsync(unidadId, cancellationToken);
        if (unidad is null || !unidad.IsActive || !unidad.EstaDisponible || unidad.DenominacionId is null)
            throw new ForbiddenException("La unidad ya no está disponible para operar.");

        // Otro agente inició sesión con la ficha (p. ej. después de que la central la liberó): esta sesión ya no la opera
        if (unidad.SesionMovilTomadaPorOtro(agenteId, ahoraUtc))
            throw new ConflictException($"La unidad {unidad.Ficha} está siendo operada por otro agente.");

        var lectura = new LecturaGps(
            new Coordenada(request.Latitud, request.Longitud),
            request.PrecisionMetros,
            request.Rumbo,
            request.VelocidadKmh,
            DateTime.SpecifyKind(request.FechaHoraGpsUtc.ToUniversalTime(), DateTimeKind.Utc));

        // Otros ids (p. ej. de un componente de una sesión anterior) se ignoran
        var componenteId = currentUser.ComponenteId;
        OcupacionAgentes? ocupacion = request.AgentesOcupados is { } ocupados
            ? new OcupacionAgentes(ocupados.Contains(agenteId), componenteId is { } c && ocupados.Contains(c))
            : null;

        var posicion = await posiciones.GetByUnidadIdAsync(unidadId, cancellationToken);
        if (posicion is null)
        {
            posiciones.Add(UnidadPosicion.Crear(unidadId, agenteId, componenteId, lectura, ocupacion, ahoraUtc));
        }
        else
        {
            // Envío de una sesión que ya se cerró (logout o front desk la liberó): la app debe salir
            if (currentUser.SesionEmitidaUtc is { } emitida && posicion.SesionCerradaParaToken(emitida))
                throw new UnauthorizedException("La sesión de la unidad fue cerrada. Inicie sesión nuevamente.");

            // Una sola sesión por unidad: el agente que la tomó primero la conserva mientras siga enviando
            if (posicion.OcupadaPorOtroAgente(agenteId, ahoraUtc))
                throw new ConflictException($"La unidad {unidad.Ficha} está siendo operada por otro agente.");
            // Lectura muy seguida: no se guarda, pero los avisos pendientes se informan igual
            if (!posicion.Registrar(agenteId, componenteId, lectura, ocupacion, ahoraUtc))
                return new ReportarPosicionResult(await AvisosPendientesAsync(unidadId, cancellationToken));
        }

        try
        {
            await uow.SaveChangesAsync(cancellationToken);
        }
        catch (DuplicateKeyException)
        {
            // Primer envío de la unidad llegando dos veces a la vez: el otro ya la registró
        }

        return new ReportarPosicionResult(await AvisosPendientesAsync(unidadId, cancellationToken));
    }

    /// <summary>
    /// Eventos que la central le asignó, reasignó o designó como apoyo a la unidad y que su app aún no
    /// confirmó haber visto (ni marcó «Llegué»), con el mismo texto que la notificación original.
    /// </summary>
    private async Task<IReadOnlyList<AvisoPendienteViewModel>> AvisosPendientesAsync(int unidadId, CancellationToken cancellationToken)
    {
        var pendientes = await db.EventoUnidades
            .Where(u => u.UnidadId == unidadId && u.AvisadaUtc != null && u.RecibidoUtc == null && u.RetiradaUtc == null
                && u.Evento!.IsActive && u.Evento.Estado != EstadoEventoEnum.Completado)
            .OrderBy(u => u.AvisadaUtc)
            .Select(u => new { u.EventoId, u.Rol, AvisadaUtc = u.AvisadaUtc!.Value, u.Evento!.Direccion })
            .ToListAsync(cancellationToken);
        if (pendientes.Count == 0) return [];

        var ids = pendientes.Select(p => p.EventoId).ToList();
        var tipos = (await db.EventoTiposEvento
                .Where(t => ids.Contains(t.EventoId))
                .Select(t => new { t.EventoId, t.TipoEvento!.Nombre })
                .ToListAsync(cancellationToken))
            .ToLookup(t => t.EventoId, t => t.Nombre);

        return pendientes
            .Select(p =>
            {
                var mensaje = string.Join(", ", tipos[p.EventoId].Distinct().Order())
                    + (p.Direccion is { } direccion ? $" · {direccion}" : string.Empty);
                return p.Rol == RolUnidadEventoEnum.Principal
                    ? new AvisoPendienteViewModel(p.EventoId, TiposNotificacion.EventoAsignado, $"Evento asignado No. {p.EventoId}", mensaje, p.AvisadaUtc)
                    : new AvisoPendienteViewModel(p.EventoId, TiposNotificacion.ApoyoSolicitado, $"Apoyo solicitado · evento No. {p.EventoId}", mensaje, p.AvisadaUtc);
            })
            .ToList();
    }
}

// Response
/// <summary>
/// Aviso de la central sin acuse. <see cref="Tipo"/>: como en la notificación de SignalR
/// (<see cref="TiposNotificacion"/>); <see cref="FechaHoraAvisadaUtc"/>: cuándo se avisó a la unidad (con
/// el id del evento identifica el aviso, para no repetirlo en la app).
/// </summary>
public record AvisoPendienteViewModel(int EventoId, string Tipo, string Titulo, string Mensaje, DateTime FechaHoraAvisadaUtc);

/// <summary><see cref="AvisosPendientes"/>: eventos que la unidad aún no confirmó haber visto.</summary>
public record ReportarPosicionResult(IReadOnlyList<AvisoPendienteViewModel> AvisosPendientes);
