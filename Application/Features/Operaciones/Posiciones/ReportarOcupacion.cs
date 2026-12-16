using Application.Contracts;
using Application.Exceptions;
using Domain.Entities.Operaciones;
using Domain.Repositories;
using FluentValidation;
using MediatR;

namespace Application.Features.Operaciones.Posiciones;

/// <summary>
/// Agentes de la sesión (el agente o su componente) que atienden un evento que la app tiene en el dispositivo.
/// La app lo envía en cuanto cambia (registra, cierra o envía un evento), sin esperar al GPS ni al próximo
/// reporte de posición: el call center deja de ofrecer a esos agentes de inmediato. La unidad y los agentes
/// salen del token; otros ids se ignoran.
/// </summary>
public record ReportarOcupacionCommand(IReadOnlyList<int> AgentesOcupados) : IRequest;

// Validator
public class ReportarOcupacionCommandValidator : AbstractValidator<ReportarOcupacionCommand>
{
    public ReportarOcupacionCommandValidator()
    {
        RuleFor(x => x.AgentesOcupados)
            .NotNull().WithMessage("Indique los agentes ocupados (lista vacía si ninguno).")
            .Must(a => a is null || a.Count <= 2).WithMessage("Una unidad tiene a lo sumo dos agentes.");
    }
}

// Handler
public class ReportarOcupacionCommandHandler(
    ICurrentUserService currentUser,
    IUnidadPosicionRepository posiciones,
    IUnitOfWork uow) : IRequestHandler<ReportarOcupacionCommand, Unit>
{
    public async Task<Unit> Handle(ReportarOcupacionCommand request, CancellationToken cancellationToken)
    {
        var unidadId = currentUser.UnidadId ?? throw new ForbiddenException("La sesión no tiene una unidad asociada.");
        var agenteId = currentUser.AgenteId ?? throw new ForbiddenException("La sesión no tiene un agente asociado.");

        // Sin posición la unidad no figura como disponible: no hay nada que actualizar (el primer envío de
        // posición ya lleva la ocupación)
        var posicion = await posiciones.GetByUnidadIdAsync(unidadId, cancellationToken);
        if (posicion is null) return Unit.Value;

        // Como en el reporte de posición: una sesión cerrada debe salir de la app
        if (currentUser.SesionEmitidaUtc is { } emitida && posicion.SesionCerradaParaToken(emitida))
            throw new UnauthorizedException("La sesión de la unidad fue cerrada. Inicie sesión nuevamente.");

        var componenteId = currentUser.ComponenteId;
        var ocupacion = new OcupacionAgentes(
            request.AgentesOcupados.Contains(agenteId),
            componenteId is { } c && request.AgentesOcupados.Contains(c));

        if (posicion.ActualizarOcupacion(agenteId, componenteId, ocupacion))
            await uow.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}
