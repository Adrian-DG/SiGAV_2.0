using Application.Common;
using Application.Contracts;
using Application.Contracts.Authentication;
using Application.Exceptions;
using Domain.Abstraction;
using Domain.Entities.Historico;
using Domain.Enums;
using Domain.Repositories;
using Domain.ValueObjects;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Operaciones.Eventos;

// Correcciones de la central (eventos.corregir): la unidad en campo edita el evento solo hasta enviarlo
// completado; después, la central corrige lo que haga falta (identificación, nombres, placas) con un motivo.
// Cada corrección queda en el historial con el valor anterior y el nuevo de cada campo, legibles (los
// catálogos con su nombre). Se admiten con el evento completado; no con uno anulado.

/// <summary>Resultado de una corrección: <see cref="Cambio"/> = false si los datos ya eran esos (no queda en el historial).</summary>
public record CorreccionEventoResult(int EventoId, bool Cambio);

// ---------------------------------------------------------------- Persona

public record CorregirPersonaEventoCommand(
    int EventoId,
    int EventoCiudadanoId,
    string? Identificacion,
    string? Nombre,
    string? Apellido,
    SexoEnum Sexo,
    string? Telefono,
    int? NacionalidadId,
    int? Edad,
    string Motivo) : IRequest<CorreccionEventoResult>;

public class CorregirPersonaEventoCommandValidator : AbstractValidator<CorregirPersonaEventoCommand>
{
    public CorregirPersonaEventoCommandValidator(IReadDbContext db)
    {
        RuleFor(x => x.EventoCiudadanoId).GreaterThan(0).WithMessage("Indique la persona a corregir.");
        RuleFor(x => x.Sexo).IsInEnum().WithMessage("El sexo no es válido.");
        RuleFor(x => x.Edad).InclusiveBetween(0, DatosPersona.EdadMaxima)
            .WithMessage($"La edad debe estar entre 0 y {DatosPersona.EdadMaxima} años.");
        RuleFor(x => x.NacionalidadId!.Value)
            .MustAsync((id, ct) => db.Nacionalidades.ExisteActivoAsync(id, ct)).WithMessage("La nacionalidad no es válida.")
            .When(x => x.NacionalidadId.HasValue)
            .OverridePropertyName(nameof(CorregirPersonaEventoCommand.NacionalidadId));
        RuleFor(x => x.Motivo).MotivoDeCorreccion();
    }
}

public class CorregirPersonaEventoCommandHandler(
    IEventoRepository eventos,
    IHistoricoRepository historico,
    IReadDbContext db,
    ICurrentUserService currentUser,
    IUnitOfWork uow,
    TimeProvider timeProvider) : IRequestHandler<CorregirPersonaEventoCommand, CorreccionEventoResult>
{
    public async Task<CorreccionEventoResult> Handle(CorregirPersonaEventoCommand request, CancellationToken cancellationToken)
    {
        Correcciones.AsegurarPuedeCorregir(currentUser);
        var evento = await eventos.GetParaEvidenciasAsync(request.EventoId, cancellationToken)
            ?? throw new NotFoundException("El evento", request.EventoId);
        if (!evento.IsActive) throw new ConflictException("El evento está anulado.");

        var persona = new DatosPersona(
            request.Identificacion, request.Nombre, request.Apellido, request.Sexo, request.Telefono, request.NacionalidadId, request.Edad);
        var ciudadano = await InvolucradosEvento.CiudadanoHistoricoAsync(historico, persona, evento.FechaHoraReporteUtc, cancellationToken);

        var anterior = evento.Ciudadanos.FirstOrDefault(c => c.Id == request.EventoCiudadanoId)?.Persona.NacionalidadId;
        var nombres = await Correcciones.NombresAsync(db.Nacionalidades, [anterior, persona.NacionalidadId], cancellationToken);

        var cambio = evento.CorregirPersona(
            request.EventoCiudadanoId, persona, ciudadano, request.Motivo, timeProvider.GetUtcNow().UtcDateTime,
            (_, id) => id is { } n ? nombres.GetValueOrDefault(n) : null);

        await uow.SaveChangesAsync(cancellationToken);
        return new CorreccionEventoResult(evento.Id, cambio);
    }
}

// ---------------------------------------------------------------- Vehículo

public record CorregirVehiculoEventoCommand(
    int EventoId,
    int EventoVehiculoId,
    string? Placa,
    int? TipoVehiculoId,
    int? MarcaId,
    int? ModeloId,
    int? ColorId,
    string? MarcaTexto,
    string? ModeloTexto,
    string? ColorTexto,
    string Motivo) : IRequest<CorreccionEventoResult>;

public class CorregirVehiculoEventoCommandValidator : AbstractValidator<CorregirVehiculoEventoCommand>
{
    public CorregirVehiculoEventoCommandValidator(IReadDbContext db)
    {
        RuleFor(x => x.EventoVehiculoId).GreaterThan(0).WithMessage("Indique el vehículo a corregir.");
        RuleFor(x => x)
            .MustAsync((x, ct) => db.TiposVehiculo.ExistenActivosAsync(Ids(x.TipoVehiculoId), ct))
            .WithName(nameof(CorregirVehiculoEventoCommand.TipoVehiculoId)).WithMessage("El tipo de vehículo no es válido.")
            .MustAsync((x, ct) => db.Marcas.ExistenActivosAsync(Ids(x.MarcaId), ct))
            .WithName(nameof(CorregirVehiculoEventoCommand.MarcaId)).WithMessage("La marca no es válida.")
            .MustAsync((x, ct) => db.Modelos.ExistenActivosAsync(Ids(x.ModeloId), ct))
            .WithName(nameof(CorregirVehiculoEventoCommand.ModeloId)).WithMessage("El modelo no es válido.")
            .MustAsync((x, ct) => db.Colores.ExistenActivosAsync(Ids(x.ColorId), ct))
            .WithName(nameof(CorregirVehiculoEventoCommand.ColorId)).WithMessage("El color no es válido.");
        RuleFor(x => x.Motivo).MotivoDeCorreccion();
    }

    private static int[] Ids(int? id) => id is { } n ? [n] : [];
}

public class CorregirVehiculoEventoCommandHandler(
    IEventoRepository eventos,
    IHistoricoRepository historico,
    IReadDbContext db,
    ICurrentUserService currentUser,
    IUnitOfWork uow,
    TimeProvider timeProvider) : IRequestHandler<CorregirVehiculoEventoCommand, CorreccionEventoResult>
{
    public async Task<CorreccionEventoResult> Handle(CorregirVehiculoEventoCommand request, CancellationToken cancellationToken)
    {
        Correcciones.AsegurarPuedeCorregir(currentUser);
        var evento = await eventos.GetParaEvidenciasAsync(request.EventoId, cancellationToken)
            ?? throw new NotFoundException("El evento", request.EventoId);
        if (!evento.IsActive) throw new ConflictException("El evento está anulado.");

        var datos = new DatosVehiculo(
            request.Placa, request.TipoVehiculoId, request.MarcaId, request.ModeloId, request.ColorId,
            request.MarcaTexto, request.ModeloTexto, request.ColorTexto);
        var vehiculoHistorico = await InvolucradosEvento.VehiculoHistoricoAsync(historico, datos, evento.FechaHoraReporteUtc, cancellationToken);

        var antes = evento.Vehiculos.FirstOrDefault(v => v.Id == request.EventoVehiculoId)?.Datos;
        var nombres = new Dictionary<string, Dictionary<int, string>>
        {
            ["tipoVehiculo"] = await Correcciones.NombresAsync(db.TiposVehiculo, [antes?.TipoVehiculoId, datos.TipoVehiculoId], cancellationToken),
            ["marca"] = await Correcciones.NombresAsync(db.Marcas, [antes?.MarcaId, datos.MarcaId], cancellationToken),
            ["modelo"] = await Correcciones.NombresAsync(db.Modelos, [antes?.ModeloId, datos.ModeloId], cancellationToken),
            ["color"] = await Correcciones.NombresAsync(db.Colores, [antes?.ColorId, datos.ColorId], cancellationToken),
        };

        var cambio = evento.CorregirVehiculo(
            request.EventoVehiculoId, datos, vehiculoHistorico, request.Motivo, timeProvider.GetUtcNow().UtcDateTime,
            (catalogo, id) => id is { } n && nombres.TryGetValue(catalogo, out var porId) ? porId.GetValueOrDefault(n) : null);

        await uow.SaveChangesAsync(cancellationToken);
        return new CorreccionEventoResult(evento.Id, cambio);
    }
}

// ---------------------------------------------------------------- Comunes

internal static class Correcciones
{
    public static void AsegurarPuedeCorregir(ICurrentUserService currentUser)
    {
        if (!EventoAcceso.EsWeb(currentUser))
            throw new ForbiddenException("La unidad edita el evento hasta enviarlo; después, las correcciones las hace el centro de operaciones.");
        if (!currentUser.Permisos.Contains(Permisos.EventosCorregir))
            throw new ForbiddenException("Necesita el permiso para corregir eventos.");
    }

    /// <summary>Nombre de cada Id del catálogo (para guardar el historial legible).</summary>
    public static async Task<Dictionary<int, string>> NombresAsync<T>(IQueryable<T> catalogo, IEnumerable<int?> ids, CancellationToken cancellationToken)
        where T : NamedMetadata
    {
        var buscar = ids.OfType<int>().Distinct().ToList();
        if (buscar.Count == 0) return [];
        return await catalogo.Where(x => buscar.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Nombre, cancellationToken);
    }

    public static IRuleBuilderOptions<T, string> MotivoDeCorreccion<T>(this IRuleBuilder<T, string> regla)
        => regla
            .NotEmpty().WithMessage("Indique el motivo de la corrección.")
            .MaximumLength(EventoHistorial.MotivoMaxLength)
            .WithMessage($"El motivo no puede exceder {EventoHistorial.MotivoMaxLength} caracteres.");
}
