using System.Text.Json;
using Application.Contracts.Geografia;

namespace Infrastructure.Geografia;

/// <summary>
/// Punto en polígono sobre los límites municipales de RD incluidos como recurso (Recursos/municipios-rd.json).
/// Fuente: OCHA/ONE, COD-AB de República Dominicana (nivel 3), licencia CC BY-IGO; simplificados a ~22 m y con
/// los nombres del catálogo de SiGAV 1.0. Se cargan una sola vez (singleton) y no hacen llamadas externas: las
/// coordenadas de los eventos no salen del servidor.
/// </summary>
internal sealed class LocalizadorMunicipios : ILocalizadorMunicipios
{
    private const string Recurso = "Geografia.municipios-rd.json";

    /// <summary>
    /// Fuera de todo límite (costa, borde simplificado), el municipio más cercano si está a menos de esto.
    /// </summary>
    private const double MargenCercaniaMetros = 1_500;

    private readonly Lazy<IReadOnlyList<Limite>> _limites = new(Cargar);

    public MunicipioLocalizado? Localizar(double latitud, double longitud)
    {
        var limites = _limites.Value;

        foreach (var l in limites)
            if (l.Contiene(longitud, latitud))
                return new MunicipioLocalizado(l.Provincia, l.Municipio, l.NombreOficial, Aproximado: false);

        Limite? cercano = null;
        var mejor = double.MaxValue;
        foreach (var l in limites)
        {
            if (!l.CercaDeCaja(longitud, latitud, MargenCercaniaMetros)) continue;
            var d = l.DistanciaMetros(longitud, latitud);
            if (d < mejor) (mejor, cercano) = (d, l);
        }

        return cercano is not null && mejor <= MargenCercaniaMetros
            ? new MunicipioLocalizado(cercano.Provincia, cercano.Municipio, cercano.NombreOficial, Aproximado: true)
            : null;
    }

    private static IReadOnlyList<Limite> Cargar()
    {
        using var flujo = typeof(LocalizadorMunicipios).Assembly.GetManifestResourceStream(Recurso)
            ?? throw new InvalidOperationException($"Falta el recurso {Recurso} (límites de los municipios).");
        var archivo = JsonSerializer.Deserialize<ArchivoLimites>(flujo, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException($"El recurso {Recurso} está vacío.");
        return archivo.Municipios.Select(m => new Limite(m)).ToList();
    }

    // ------------------------------------------------ Geometría

    /// <summary>Metros por grado (aproximación local, suficiente para distancias de pocos km).</summary>
    private const double MetrosPorGradoLatitud = 110_540;
    private static double MetrosPorGradoLongitud(double latitud) => 111_320 * Math.Cos(latitud * Math.PI / 180);

    private sealed class Limite
    {
        public string? Provincia { get; }
        public string? Municipio { get; }
        public string NombreOficial { get; }

        /// <summary>Polígonos → anillos (el primero es el borde exterior; los demás, huecos) → [lon, lat].</summary>
        private readonly double[][][][] _poligonos;
        private readonly double _minX, _minY, _maxX, _maxY;

        public Limite(MunicipioArchivo m)
        {
            Provincia = m.Provincia;
            Municipio = m.Municipio;
            NombreOficial = m.NombreOficial;
            _poligonos = m.Poligonos;

            var puntos = _poligonos.SelectMany(p => p[0]).ToList();
            _minX = puntos.Min(p => p[0]);
            _maxX = puntos.Max(p => p[0]);
            _minY = puntos.Min(p => p[1]);
            _maxY = puntos.Max(p => p[1]);
        }

        public bool Contiene(double x, double y)
        {
            if (x < _minX || x > _maxX || y < _minY || y > _maxY) return false;
            foreach (var anillos in _poligonos)
            {
                if (!EnAnillo(anillos[0], x, y)) continue;
                var enHueco = false;
                for (var i = 1; i < anillos.Length && !enHueco; i++) enHueco = EnAnillo(anillos[i], x, y);
                if (!enHueco) return true;
            }
            return false;
        }

        public bool CercaDeCaja(double x, double y, double margenMetros)
        {
            var mx = margenMetros / MetrosPorGradoLongitud(y);
            var my = margenMetros / MetrosPorGradoLatitud;
            return x >= _minX - mx && x <= _maxX + mx && y >= _minY - my && y <= _maxY + my;
        }

        /// <summary>Distancia del punto al borde exterior más cercano, en metros.</summary>
        public double DistanciaMetros(double x, double y)
        {
            var kx = MetrosPorGradoLongitud(y);
            var mejor = double.MaxValue;
            foreach (var anillos in _poligonos)
            {
                var anillo = anillos[0];
                for (var i = 0; i < anillo.Length - 1; i++)
                {
                    var d = DistanciaASegmento(
                        (x - anillo[i][0]) * kx, (y - anillo[i][1]) * MetrosPorGradoLatitud,
                        (anillo[i + 1][0] - anillo[i][0]) * kx, (anillo[i + 1][1] - anillo[i][1]) * MetrosPorGradoLatitud);
                    if (d < mejor) mejor = d;
                }
            }
            return mejor;
        }

        /// <summary>Punto (px, py) relativo al inicio del segmento (dx, dy).</summary>
        private static double DistanciaASegmento(double px, double py, double dx, double dy)
        {
            var largo2 = dx * dx + dy * dy;
            var t = largo2 == 0 ? 0 : Math.Clamp((px * dx + py * dy) / largo2, 0, 1);
            var ex = px - t * dx;
            var ey = py - t * dy;
            return Math.Sqrt(ex * ex + ey * ey);
        }

        /// <summary>Par-impar (ray casting).</summary>
        private static bool EnAnillo(double[][] anillo, double x, double y)
        {
            var dentro = false;
            for (int i = 0, j = anillo.Length - 1; i < anillo.Length; j = i++)
            {
                double xi = anillo[i][0], yi = anillo[i][1], xj = anillo[j][0], yj = anillo[j][1];
                if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi) dentro = !dentro;
            }
            return dentro;
        }
    }

    private sealed record ArchivoLimites(string Fuente, IReadOnlyList<MunicipioArchivo> Municipios);

    private sealed record MunicipioArchivo(string Codigo, string? Provincia, string? Municipio, string NombreOficial, double[][][][] Poligonos);
}
