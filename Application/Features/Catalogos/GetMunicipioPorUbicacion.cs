using Application.Contracts;
using Application.Contracts.Geografia;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Catalogos;

// Query: municipio del catálogo en que cae la coordenada (para preseleccionarlo al ubicar un evento en el mapa).
public record GetMunicipioPorUbicacionQuery(decimal Latitud, decimal Longitud) : IRequest<MunicipioUbicacionViewModel?>;

// Validator
public class GetMunicipioPorUbicacionQueryValidator : AbstractValidator<GetMunicipioPorUbicacionQuery>
{
    public GetMunicipioPorUbicacionQueryValidator()
    {
        RuleFor(x => x.Latitud).InclusiveBetween(-90, 90).WithMessage("La latitud debe estar entre -90 y 90.");
        RuleFor(x => x.Longitud).InclusiveBetween(-180, 180).WithMessage("La longitud debe estar entre -180 y 180.");
    }
}

// Handler
public class GetMunicipioPorUbicacionQueryHandler(ILocalizadorMunicipios localizador, IReadDbContext db)
    : IRequestHandler<GetMunicipioPorUbicacionQuery, MunicipioUbicacionViewModel?>
{
    public async Task<MunicipioUbicacionViewModel?> Handle(GetMunicipioPorUbicacionQuery request, CancellationToken cancellationToken)
    {
        // Fuera del país, o en un municipio que el catálogo (heredado de 1.0) no tiene: el operador lo elige
        if (localizador.Localizar((double)request.Latitud, (double)request.Longitud) is not { Municipio: { } municipio, Provincia: { } provincia } ubicado)
            return null;

        return await db.Municipios
            .Where(m => m.IsActive && m.Nombre == municipio && m.Provincia!.Nombre == provincia)
            .Select(m => new MunicipioUbicacionViewModel(m.Id, m.Nombre, m.ProvinciaId, m.Provincia!.Nombre, ubicado.Aproximado))
            .FirstOrDefaultAsync(cancellationToken);
    }
}

// Response
/// <summary>
/// <see cref="Aproximado"/>: el punto no cae dentro de ningún límite (costa, borde) y es el municipio más cercano:
/// conviene que el operador lo confirme.
/// </summary>
public record MunicipioUbicacionViewModel(int MunicipioId, string Municipio, int ProvinciaId, string Provincia, bool Aproximado);
