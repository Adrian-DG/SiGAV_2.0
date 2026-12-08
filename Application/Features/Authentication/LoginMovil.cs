using Application.Contracts.Authentication;
using Application.Exceptions;
using Domain.Repositories;
using FluentValidation;
using MediatR;

namespace Application.Features.Authentication;

// Command: inicio de sesión de un agente con la unidad que va a operar (app móvil).
// CedulaComponente (opcional): segundo agente que opera la unidad con él.
public record LoginMovilCommand(string Cedula, string Ficha, string? CedulaComponente = null) : IRequest<AuthenticatedResponse>;

// Validator
public class LoginMovilCommandValidator : AbstractValidator<LoginMovilCommand>
{
    public LoginMovilCommandValidator()
    {
        RuleFor(x => x.Cedula)
            .NotEmpty().WithMessage("La cédula es requerida.")
            .Must(c => (c ?? string.Empty).Count(char.IsLetterOrDigit) == 11).WithMessage("La cédula debe tener 11 caracteres (sin guiones).");
        RuleFor(x => x.Ficha).NotEmpty().WithMessage("La ficha es requerida.");

        RuleFor(x => x.CedulaComponente)
            .Must(c => c!.Count(char.IsLetterOrDigit) == 11).WithMessage("La cédula del componente debe tener 11 caracteres (sin guiones).")
            .Must((cmd, c) => LoginMovilCommandHandler.Normalizar(c!) != LoginMovilCommandHandler.Normalizar(cmd.Cedula ?? string.Empty))
            .WithMessage("El componente debe ser un agente distinto al que inicia sesión.")
            .When(x => !string.IsNullOrWhiteSpace(x.CedulaComponente));
    }
}

// Handler
public class LoginMovilCommandHandler(
    IAgenteRepository agentes,
    IUnidadRepository unidades,
    IUnidadPosicionRepository posiciones,
    IJwtBearerHelper jwt,
    TimeProvider timeProvider) : IRequestHandler<LoginMovilCommand, AuthenticatedResponse>
{
    public async Task<AuthenticatedResponse> Handle(LoginMovilCommand request, CancellationToken cancellationToken)
    {
        var cedula = Normalizar(request.Cedula);
        var agente = await agentes.GetActivoByIdentificacionAsync(cedula, cancellationToken);
        var unidad = await unidades.GetByFichaAsync(request.Ficha.Trim(), cancellationToken);

        // En SiGAV 1.0 estas reglas solo se validaban en la app (unidades/confirm) y el
        // endpoint de login las aceptaba si se llamaba directamente. El agente además debe estar
        // activo y autorizado por front desk.
        if (agente is null || !agente.PuedeIniciarSesion || unidad is null || !unidad.IsActive || !unidad.EstaDisponible || unidad.DenominacionId is null)
            throw new UnauthorizedException("La cédula o la ficha no son válidas, o la unidad no está disponible.");

        // El componente cumple las mismas reglas que el agente: activo y autorizado por front desk
        ComponenteIdentity? componente = null;
        if (!string.IsNullOrWhiteSpace(request.CedulaComponente))
        {
            var agenteComponente = await agentes.GetActivoByIdentificacionAsync(Normalizar(request.CedulaComponente), cancellationToken);
            if (agenteComponente is null || !agenteComponente.PuedeIniciarSesion)
                throw new UnauthorizedException("La cédula del componente no es válida o el agente no está autorizado.");

            componente = new ComponenteIdentity(
                agenteComponente.Id,
                agenteComponente.Identificacion,
                agenteComponente.SiglasInstitucion,
                agenteComponente.GetRango ?? string.Empty,
                agenteComponente.NombreCompleto,
                (int)agenteComponente.AreaOperativa);
        }

        // Una sola sesión por ficha: si otro agente la está operando (sigue enviando su posición) o
        // acaba de iniciar sesión con ella (aún sin enviar), no se permite entrar hasta que cierre
        // sesión o la central la libere. El mismo agente sí puede volver a entrar (p. ej. otro teléfono).
        var ahoraUtc = timeProvider.GetUtcNow().UtcDateTime;
        var posicion = await posiciones.GetByUnidadIdAsync(unidad.Id, cancellationToken);
        if (posicion is not null && posicion.OcupadaPorOtroAgente(agente.Id, ahoraUtc))
            throw FichaEnUso(unidad.Ficha);

        // Reserva atómica: de dos inicios de sesión simultáneos con la misma ficha solo uno la obtiene
        if (!await unidades.ReservarSesionMovilAsync(unidad.Id, agente.Id, ahoraUtc, cancellationToken))
            throw FichaEnUso(unidad.Ficha);

        return jwt.GenerateMovilToken(new MovilUserIdentity(
            agente.Id,
            agente.Identificacion,
            agente.SiglasInstitucion,
            agente.GetRango ?? string.Empty,
            agente.NombreCompleto,
            unidad.Id,
            unidad.Ficha,
            componente,
            (int)agente.AreaOperativa,
            agente.AccesoTotal));
    }

    /// <summary>La app móvil lo muestra tal cual en una alerta (respuesta 409).</summary>
    internal static ConflictException FichaEnUso(string ficha)
        => new($"La ficha {ficha} ya está en uso por otro agente. En caso de necesitar el cambio, comuníquese con la central.");

    internal static string Normalizar(string cedula) => new(cedula.Where(char.IsLetterOrDigit).ToArray());
}
