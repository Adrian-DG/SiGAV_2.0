using Application.Contracts;
using Application.Exceptions;
using Domain.Repositories;
using MediatR;

namespace Application.Features.Operaciones.Posiciones;

/// <summary>
/// El agente cerró sesión en la app: la unidad deja de mostrarse en línea y otro agente puede
/// iniciar sesión con ella de inmediato (sin esperar a que se considere desconectada).
/// </summary>
public record CerrarSesionMovilCommand : IRequest<Unit>;

public class CerrarSesionMovilCommandHandler(
    ICurrentUserService currentUser,
    IUnidadRepository unidades,
    IUnidadPosicionRepository posiciones,
    IUnitOfWork uow,
    TimeProvider timeProvider) : IRequestHandler<CerrarSesionMovilCommand, Unit>
{
    public async Task<Unit> Handle(CerrarSesionMovilCommand request, CancellationToken cancellationToken)
    {
        var unidadId = currentUser.UnidadId ?? throw new ForbiddenException("La sesión no tiene una unidad asociada.");
        var agenteId = currentUser.AgenteId ?? throw new ForbiddenException("La sesión no tiene un agente asociado.");

        // Libera la ficha solo si la reserva es de este agente (otro pudo tomarla tras una liberación)
        await unidades.LiberarSesionMovilAsync(unidadId, agenteId, cancellationToken);

        // Solo cierra la suya: si otro agente ya tomó la unidad, o el mismo agente inició otra
        // sesión después de que esta se cerrara, no se le corta
        var posicion = await posiciones.GetByUnidadIdAsync(unidadId, cancellationToken);
        if (posicion is not null && posicion.AgenteId == agenteId && posicion.SesionActiva
            && !(currentUser.SesionEmitidaUtc is { } emitida && posicion.SesionCerradaParaToken(emitida)))
        {
            posicion.CerrarSesion(timeProvider.GetUtcNow().UtcDateTime);
            await uow.SaveChangesAsync(cancellationToken);
        }

        return Unit.Value;
    }
}

/// <summary>
/// Front desk (la central) libera la unidad (p. ej. el teléfono del agente se dañó y otro agente
/// necesita iniciar sesión con esa ficha antes de que pase a desconectada).
/// </summary>
public record LiberarSesionUnidadCommand(int UnidadId) : IRequest<Unit>;

public class LiberarSesionUnidadCommandHandler(
    IUnidadRepository unidades,
    IUnidadPosicionRepository posiciones,
    IUnitOfWork uow,
    TimeProvider timeProvider) : IRequestHandler<LiberarSesionUnidadCommand, Unit>
{
    public async Task<Unit> Handle(LiberarSesionUnidadCommand request, CancellationToken cancellationToken)
    {
        if (await unidades.GetByIdAsync(request.UnidadId, cancellationToken) is null)
            throw new NotFoundException($"La unidad '{request.UnidadId}' no existe.");

        // La reserva de la ficha se libera aunque la unidad aún no haya enviado posiciones
        await unidades.LiberarSesionMovilAsync(request.UnidadId, cancellationToken: cancellationToken);

        // Aunque ya figure cerrada se registra el cierre: invalida también los tokens emitidos hasta ahora
        var posicion = await posiciones.GetByUnidadIdAsync(request.UnidadId, cancellationToken);
        if (posicion is not null)
        {
            posicion.CerrarSesion(timeProvider.GetUtcNow().UtcDateTime);
            await uow.SaveChangesAsync(cancellationToken);
        }

        return Unit.Value;
    }
}
