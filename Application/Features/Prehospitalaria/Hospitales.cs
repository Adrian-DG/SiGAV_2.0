using Application.Common;
using Application.Contracts;
using Application.Exceptions;
using Domain.Entities.Misc;
using Domain.Repositories;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Prehospitalaria;

// Catálogo de centros de salud que reciben a los pacientes trasladados por las ambulancias. Los
// formularios (app y front desk) leen los activos de GET /catalogos/hospitales; aquí se administran.

/// <summary><see cref="Atenciones"/>: traslados registrados a este centro (no se puede borrar, solo desactivar).</summary>
public record HospitalViewModel(int Id, string Nombre, int? ProvinciaId, string? Provincia, bool IsActive, int Atenciones);

// Query: todos los hospitales por nombre. Busqueda: parte del nombre.
public record GetHospitalesQuery(string? Busqueda = null, int? ProvinciaId = null, bool IncluirInactivos = false)
    : IRequest<IReadOnlyList<HospitalViewModel>>;

public class GetHospitalesQueryHandler(IReadDbContext db) : IRequestHandler<GetHospitalesQuery, IReadOnlyList<HospitalViewModel>>
{
    public async Task<IReadOnlyList<HospitalViewModel>> Handle(GetHospitalesQuery request, CancellationToken cancellationToken)
    {
        var query = db.Hospitales;
        if (!request.IncluirInactivos) query = query.Where(h => h.IsActive);
        if (request.ProvinciaId is { } provinciaId) query = query.Where(h => h.ProvinciaId == provinciaId);
        if (QueryableExtensions.PatronBusqueda(request.Busqueda) is { } patron)
            query = query.Where(h => EF.Functions.Like(h.Nombre, patron));

        var hospitales = await query
            .OrderBy(h => h.Nombre)
            .Select(h => new { h.Id, h.Nombre, h.ProvinciaId, Provincia = h.Provincia != null ? h.Provincia.Nombre : null, h.IsActive })
            .ToListAsync(cancellationToken);

        var ids = hospitales.Select(h => h.Id).ToList();
        var atenciones = await db.EventoCiudadanos
            .Where(c => c.Atencion != null && c.Atencion.HospitalId != null && ids.Contains(c.Atencion.HospitalId.Value))
            .GroupBy(c => c.Atencion!.HospitalId!.Value)
            .Select(g => new { HospitalId = g.Key, Total = g.Count() })
            .ToDictionaryAsync(g => g.HospitalId, g => g.Total, cancellationToken);

        return hospitales
            .Select(h => new HospitalViewModel(h.Id, h.Nombre, h.ProvinciaId, h.Provincia, h.IsActive, atenciones.GetValueOrDefault(h.Id)))
            .ToList();
    }
}

// Command: alta (queda activo). 409 si el nombre ya existe.
public record CreateHospitalCommand(string Nombre, int? ProvinciaId = null) : IRequest<int>;

// Command: cambia nombre y provincia. 409 si el nombre ya es de otro hospital.
public record UpdateHospitalCommand(int HospitalId, string Nombre, int? ProvinciaId = null) : IRequest;

public class CreateHospitalCommandValidator : AbstractValidator<CreateHospitalCommand>
{
    public CreateHospitalCommandValidator(IReadDbContext db)
    {
        RuleFor(x => x.Nombre).HospitalNombre();
        RuleFor(x => x.ProvinciaId!.Value)
            .MustAsync((id, ct) => db.Provincias.ExisteActivoAsync(id, ct)).WithMessage("La provincia especificada no existe.")
            .When(x => x.ProvinciaId.HasValue);
    }
}

public class UpdateHospitalCommandValidator : AbstractValidator<UpdateHospitalCommand>
{
    public UpdateHospitalCommandValidator(IReadDbContext db)
    {
        RuleFor(x => x.Nombre).HospitalNombre();
        RuleFor(x => x.ProvinciaId!.Value)
            .MustAsync((id, ct) => db.Provincias.ExisteActivoAsync(id, ct)).WithMessage("La provincia especificada no existe.")
            .When(x => x.ProvinciaId.HasValue);
    }
}

internal static class HospitalValidacion
{
    public static IRuleBuilderOptions<T, string> HospitalNombre<T>(this IRuleBuilder<T, string> regla)
        => regla
            .NotEmpty().WithMessage("El nombre es requerido.")
            .MaximumLength(Hospital.NombreMaxLength).WithMessage($"El nombre no puede exceder {Hospital.NombreMaxLength} caracteres.");
}

public class CreateHospitalCommandHandler(IHospitalRepository hospitales, IUnitOfWork uow) : IRequestHandler<CreateHospitalCommand, int>
{
    public async Task<int> Handle(CreateHospitalCommand request, CancellationToken cancellationToken)
    {
        var hospital = Hospital.Crear(request.Nombre, request.ProvinciaId);
        if (await hospitales.ExisteNombreAsync(hospital.Nombre, cancellationToken: cancellationToken))
            throw new ConflictException($"El centro de salud '{hospital.Nombre}' ya existe.");

        hospitales.Add(hospital);
        await uow.SaveChangesAsync(cancellationToken);
        return hospital.Id;
    }
}

public class UpdateHospitalCommandHandler(IHospitalRepository hospitales, IUnitOfWork uow) : IRequestHandler<UpdateHospitalCommand, Unit>
{
    public async Task<Unit> Handle(UpdateHospitalCommand request, CancellationToken cancellationToken)
    {
        var hospital = await hospitales.GetByIdAsync(request.HospitalId, cancellationToken)
            ?? throw new NotFoundException("El centro de salud", request.HospitalId);

        hospital.Actualizar(request.Nombre, request.ProvinciaId);
        if (await hospitales.ExisteNombreAsync(hospital.Nombre, hospital.Id, cancellationToken))
            throw new ConflictException($"Ya existe otro centro de salud llamado '{hospital.Nombre}'.");

        await uow.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

// Command: activa o desactiva (los traslados ya registrados conservan el hospital).
public record CambiarEstadoHospitalCommand(int HospitalId, bool Activo) : IRequest;

public class CambiarEstadoHospitalCommandHandler(IHospitalRepository hospitales, IUnitOfWork uow) : IRequestHandler<CambiarEstadoHospitalCommand, Unit>
{
    public async Task<Unit> Handle(CambiarEstadoHospitalCommand request, CancellationToken cancellationToken)
    {
        var hospital = await hospitales.GetByIdAsync(request.HospitalId, cancellationToken)
            ?? throw new NotFoundException("El centro de salud", request.HospitalId);

        hospital.CambiarEstado(request.Activo);
        await uow.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}
