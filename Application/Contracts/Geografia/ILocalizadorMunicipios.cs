namespace Application.Contracts.Geografia;

/// <summary>
/// Municipio en que cae una coordenada según los límites oficiales. <see cref="Provincia"/> y
/// <see cref="Municipio"/>: los nombres del catálogo (SiGAV 1.0); null si el catálogo no tiene ese municipio.
/// <see cref="Aproximado"/>: el punto no cae dentro de ningún límite (p. ej. en la costa o en una carretera
/// sobre el borde) y se tomó el municipio más cercano.
/// </summary>
public record MunicipioLocalizado(string? Provincia, string? Municipio, string NombreOficial, bool Aproximado);

/// <summary>Ubica el municipio de una coordenada sin servicios externos (límites incluidos en el servidor).</summary>
public interface ILocalizadorMunicipios
{
    /// <summary>Null si el punto está fuera del país (más lejos que el margen de cercanía de todo municipio).</summary>
    MunicipioLocalizado? Localizar(double latitud, double longitud);
}
