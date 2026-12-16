using System.Text.Json;
using Application.Contracts;
using Application.Exceptions;
using Domain.Entities.Historico;
using Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Operaciones.Eventos;

/// <summary>Qué líneas del histórico mostrar.</summary>
public enum FiltroHistorialEventoEnum
{
    Todo = 0,
    /// <summary>Datos enviados por la unidad, correcciones de la central y fotos.</summary>
    Correcciones = 1,
    /// <summary>Registro, estados, prioridad, cierre y anulación.</summary>
    Estados = 2,
    /// <summary>Reasignaciones, traspasos, agentes, apoyos y grúa.</summary>
    Unidades = 3
}

public record CambioCampoViewModel(string Campo, string Titulo, string? Antes, string? Despues);

/// <summary>
/// Una línea del histórico, ya legible: <see cref="Titulo"/> y <see cref="Detalle"/> la describen;
/// <see cref="Autor"/> es el usuario del front desk o el agente de la app (null = sistema);
/// <see cref="Cambios"/>, en una corrección, cada campo con su valor anterior y el nuevo;
/// <see cref="Datos"/>, lo guardado tal cual (JSON) para quien necesite más.
/// </summary>
public record HistorialEventoViewModel(
    long Id,
    DateTime FechaUtc,
    AccionHistorialEventoEnum Accion,
    string Titulo,
    string? Detalle,
    OrigenCambioEnum Origen,
    string? Autor,
    string? UnidadFicha,
    string? Motivo,
    IReadOnlyList<CambioCampoViewModel> Cambios,
    JsonElement Datos);

/// <summary>Histórico del evento (más antiguas primero), con filtro opcional. Front desk con eventos.historial.</summary>
public record GetHistorialEventoQuery(int EventoId, FiltroHistorialEventoEnum Tipo = FiltroHistorialEventoEnum.Todo)
    : IRequest<IReadOnlyList<HistorialEventoViewModel>>;

public class GetHistorialEventoQueryHandler(IReadDbContext db)
    : IRequestHandler<GetHistorialEventoQuery, IReadOnlyList<HistorialEventoViewModel>>
{
    public async Task<IReadOnlyList<HistorialEventoViewModel>> Handle(GetHistorialEventoQuery request, CancellationToken cancellationToken)
    {
        if (!await db.Eventos.AnyAsync(e => e.Id == request.EventoId, cancellationToken))
            throw new NotFoundException("El evento", request.EventoId);

        var acciones = HistorialEvento.AccionesDe(request.Tipo);
        var lineas = await db.EventosHistorial
            .Where(h => h.EventoId == request.EventoId && (acciones == null || acciones.Contains(h.Accion)))
            // En el orden en que se guardaron (lo que supo la central y cuándo): la hora de lo que informa la app
            // (llegada, cierre) puede ser anterior a la del registro. La línea de tiempo sí ordena por hora.
            .OrderBy(h => h.Id)
            .ToListAsync(cancellationToken);

        var nombres = await HistorialEvento.NombresAsync(db, lineas, cancellationToken);
        return lineas.Select(h => HistorialEvento.Describir(h, nombres)).ToList();
    }
}

/// <summary>Nombres para mostrar el histórico: autores, unidades y tipos de cierre.</summary>
public sealed record NombresHistorial(
    IReadOnlyDictionary<int, string> Usuarios,
    IReadOnlyDictionary<int, string> Agentes,
    IReadOnlyDictionary<int, string> Unidades,
    IReadOnlyDictionary<int, string> TiposCierre);

/// <summary>Lee las líneas del histórico (su JSON) y las describe; lo usan el histórico y la línea de tiempo.</summary>
public static class HistorialEvento
{
    public static AccionHistorialEventoEnum[]? AccionesDe(FiltroHistorialEventoEnum filtro) => filtro switch
    {
        FiltroHistorialEventoEnum.Correcciones =>
        [
            AccionHistorialEventoEnum.DatosActualizados, AccionHistorialEventoEnum.Correccion,
            AccionHistorialEventoEnum.EvidenciaAgregada, AccionHistorialEventoEnum.AtencionRegistrada
        ],
        FiltroHistorialEventoEnum.Estados =>
        [
            AccionHistorialEventoEnum.Registrado, AccionHistorialEventoEnum.EstadoCambiado, AccionHistorialEventoEnum.PrioridadCambiada,
            AccionHistorialEventoEnum.Completado, AccionHistorialEventoEnum.Anulado
        ],
        FiltroHistorialEventoEnum.Unidades =>
        [
            AccionHistorialEventoEnum.Reasignado, AccionHistorialEventoEnum.Traspasado, AccionHistorialEventoEnum.AgenteCambiado,
            AccionHistorialEventoEnum.ApoyoSolicitado, AccionHistorialEventoEnum.ApoyoDesignado, AccionHistorialEventoEnum.ApoyoAgregado,
            AccionHistorialEventoEnum.ApoyoLlego, AccionHistorialEventoEnum.ApoyoRetirado, AccionHistorialEventoEnum.ServicioGrua,
            AccionHistorialEventoEnum.Recibido,
            AccionHistorialEventoEnum.EnCamino
        ],
        _ => null
    };

    public static async Task<NombresHistorial> NombresAsync(IReadDbContext db, IReadOnlyCollection<EventoHistorial> lineas, CancellationToken cancellationToken)
    {
        var usuarioIds = lineas.Select(h => h.UsuarioId).OfType<int>().Distinct().ToList();
        var agenteIds = lineas.Select(h => h.AgenteId).OfType<int>().Distinct().ToList();
        var unidadIds = lineas.Select(h => h.UnidadId).OfType<int>()
            .Concat(lineas.Select(h => Entero(Leer(h.Datos), "unidadAnteriorId")).OfType<int>())
            .Distinct().ToList();
        var cierreIds = lineas.Where(h => h.Accion == AccionHistorialEventoEnum.Completado)
            .Select(h => Entero(Leer(h.Datos), "tipoCierreId")).OfType<int>().Distinct().ToList();

        var usuarios = usuarioIds.Count == 0 ? [] : await db.Usuarios
            .Where(u => usuarioIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.UserName ?? $"Usuario {u.Id}", cancellationToken);
        var agentes = agenteIds.Count == 0 ? [] : (await db.Agentes
            .Where(a => agenteIds.Contains(a.Id))
            .Select(a => new { a.Id, a.Nombre, a.Apellido, Rango = a.Rango != null ? a.Rango.Nombre : null })
            .ToListAsync(cancellationToken))
            .ToDictionary(a => a.Id, a => $"{a.Rango} {a.Nombre} {a.Apellido}".Trim());
        var unidades = unidadIds.Count == 0 ? [] : await db.Unidades
            .Where(u => unidadIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.Ficha, cancellationToken);
        var cierres = cierreIds.Count == 0 ? [] : await db.TiposCierre
            .Where(t => cierreIds.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => t.Nombre, cancellationToken);

        return new NombresHistorial(usuarios, agentes, unidades, cierres);
    }

    public static HistorialEventoViewModel Describir(EventoHistorial h, NombresHistorial nombres)
    {
        var datos = Leer(h.Datos);
        var (titulo, detalle) = Texto(h, datos, nombres);
        var autor = h.Origen switch
        {
            OrigenCambioEnum.Web => h.UsuarioId is { } u ? nombres.Usuarios.GetValueOrDefault(u, $"Usuario {u}") : null,
            OrigenCambioEnum.App => h.AgenteId is { } a ? nombres.Agentes.GetValueOrDefault(a, $"Agente {a}") : null,
            _ => null
        };
        var ficha = h.UnidadId is { } unidadId ? nombres.Unidades.GetValueOrDefault(unidadId) : null;

        return new HistorialEventoViewModel(
            h.Id, h.FechaUtc, h.Accion, titulo, detalle, h.Origen, autor, ficha, h.Motivo, Cambios(datos), datos);
    }

    private static (string Titulo, string? Detalle) Texto(EventoHistorial h, JsonElement d, NombresHistorial nombres)
    {
        switch (h.Accion)
        {
            case AccionHistorialEventoEnum.Registrado:
                return ("Evento registrado", Unir(
                    Cadena(d, "prioridad") is { } p ? $"Prioridad {Prioridad(p).ToLowerInvariant()}" : null,
                    Cantidad(d, "ciudadanos", "persona", "personas"),
                    Cantidad(d, "vehiculos", "vehículo", "vehículos")));
            case AccionHistorialEventoEnum.DatosActualizados:
                var foto = Propiedad(d, "evento") ?? d;
                return ("Datos enviados por la unidad", Unir(
                    Cantidad(foto, "ciudadanos", "persona", "personas"),
                    Cantidad(foto, "vehiculos", "vehículo", "vehículos")));
            case AccionHistorialEventoEnum.Correccion:
                var campos = Cambios(d).Select(c => c.Titulo.ToLowerInvariant()).ToList();
                return (Cadena(d, "entidad") == "vehiculo" ? "Corrección del vehículo" : "Corrección de la persona",
                    campos.Count == 0 ? null : "Cambió " + string.Join(", ", campos));
            case AccionHistorialEventoEnum.EstadoCambiado:
                return ($"{Estado(Cadena(d, "anterior"))} → {Estado(Cadena(d, "nuevo"))}", null);
            case AccionHistorialEventoEnum.PrioridadCambiada:
                return ($"Prioridad {Prioridad(Cadena(d, "anterior")).ToLowerInvariant()} → {Prioridad(Cadena(d, "nueva")).ToLowerInvariant()}",
                    Booleano(d, "automatica") ? "Según los datos del evento" : "Fijada por la central");
            case AccionHistorialEventoEnum.Reasignado:
            case AccionHistorialEventoEnum.Traspasado:
                var anterior = Entero(d, "unidadAnteriorId") is { } ua ? nombres.Unidades.GetValueOrDefault(ua) : null;
                var nueva = Cadena(d, "fichaNueva") ?? "otra unidad";
                return (h.Accion == AccionHistorialEventoEnum.Traspasado ? $"Entregado a {nueva}" : $"Reasignado a {nueva}",
                    Unir(anterior is null ? null : $"Antes: {anterior}",
                        Cadena(d, "estadoNuevo") == "pendiente" && Cadena(d, "estadoAnterior") != "pendiente" ? "Vuelve a pendiente hasta que llegue" : null));
            case AccionHistorialEventoEnum.AgenteCambiado:
                var agente = Entero(d, "agenteNuevoId") is { } an ? nombres.Agentes.GetValueOrDefault(an) : null;
                return ("Cambio de agente", agente);
            case AccionHistorialEventoEnum.ApoyoSolicitado:
                return ($"{TipoApoyo(Cadena(d, "tipo"))} solicitada", Unir(
                    Entero(d, "cantidadPacientes") is { } n ? $"{n} {(n == 1 ? "paciente" : "pacientes")}" : null,
                    Cadena(d, "comentario")));
            case AccionHistorialEventoEnum.ApoyoDesignado:
                return ($"{TipoApoyo(Cadena(d, "tipo"))} designada", Cadena(d, "ficha"));
            case AccionHistorialEventoEnum.ApoyoAgregado:
                return ("Unidad de apoyo agregada", Cadena(d, "ficha"));
            case AccionHistorialEventoEnum.ApoyoLlego:
                return ("Llegó el apoyo", null);
            case AccionHistorialEventoEnum.ApoyoRetirado:
                return ("El apoyo se retiró", null);
            case AccionHistorialEventoEnum.EvidenciaAgregada:
                return ("Foto agregada", Enum.TryParse<TipoEvidenciaEnum>(Cadena(d, "tipo"), true, out var tipo)
                    ? LineaTiempoEvento.NombreEvidencia(tipo) : null);
            case AccionHistorialEventoEnum.AtencionRegistrada:
                return ("Atención prehospitalaria", Booleano(d, "desconocida") ? "Paciente sin identificar" : null);
            case AccionHistorialEventoEnum.ServicioGrua:
                var vehiculo = Unir(Cadena(d, "placa"), Cadena(d, "vehiculo"));
                return ("Vehículo remolcado", Unir(vehiculo, Cadena(d, "destino") is { } destino ? $"a {destino}" : null));
            case AccionHistorialEventoEnum.Completado:
                return ("Completado", Entero(d, "tipoCierreId") is { } tc ? nombres.TiposCierre.GetValueOrDefault(tc) : null);
            case AccionHistorialEventoEnum.Anulado:
                return ("Evento anulado", null);
            case AccionHistorialEventoEnum.Recibido:
                return ("La unidad vio el aviso", MinutosDesdeAviso(h, d));
            case AccionHistorialEventoEnum.EnCamino:
                return ("La unidad va en camino", MinutosDesdeAviso(h, d));
            default:
                return (h.Accion.ToString(), null);
        }
    }

    private static IReadOnlyList<CambioCampoViewModel> Cambios(JsonElement d)
    {
        if (Propiedad(d, "cambios") is not { ValueKind: JsonValueKind.Array } cambios) return [];
        return cambios.EnumerateArray()
            .Select(c => Cadena(c, "campo") is { } campo
                ? new CambioCampoViewModel(campo, TituloCampo(campo), Valor(c, "antes"), Valor(c, "despues"))
                : null)
            .OfType<CambioCampoViewModel>()
            .ToList();
    }

    // ---------------------------------------------------------------- Lectura del JSON

    internal static JsonElement Leer(string json)
    {
        try
        {
            using var documento = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            return documento.RootElement.Clone();
        }
        catch (JsonException)
        {
            using var vacio = JsonDocument.Parse("{}");
            return vacio.RootElement.Clone();
        }
    }

    /// <summary>Cuánto tardó la unidad en ver el aviso de la central (datos.avisadaUtc del acuse).</summary>
    internal static string? MinutosDesdeAviso(EventoHistorial h, JsonElement d)
    {
        if (Propiedad(d, "avisadaUtc") is not { ValueKind: JsonValueKind.String } v || !v.TryGetDateTime(out var avisada)) return null;
        var minutos = (int)Math.Round(Math.Max(0, (h.FechaUtc - avisada.ToUniversalTime()).TotalMinutes));
        return minutos < 1 ? "Al momento del aviso" : $"{minutos} min después del aviso";
    }

    private static JsonElement? Propiedad(JsonElement d, string nombre)
        => d.ValueKind == JsonValueKind.Object && d.TryGetProperty(nombre, out var valor) && valor.ValueKind != JsonValueKind.Null ? valor : null;

    internal static string? Cadena(JsonElement d, string nombre)
        => Propiedad(d, nombre) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    internal static int? Entero(JsonElement d, string nombre)
        => Propiedad(d, nombre) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out var n) ? n : null;

    private static bool Booleano(JsonElement d, string nombre) => Propiedad(d, nombre) is { ValueKind: JsonValueKind.True };

    private static string? Valor(JsonElement d, string nombre) => Propiedad(d, nombre) switch
    {
        { ValueKind: JsonValueKind.String } v => v.GetString(),
        { } v => v.ToString(),
        null => null
    };

    private static string? Cantidad(JsonElement d, string nombre, string singular, string plural)
        => Propiedad(d, nombre) is { ValueKind: JsonValueKind.Array } lista && lista.GetArrayLength() is var n and > 0
            ? $"{n} {(n == 1 ? singular : plural)}"
            : null;

    private static string? Unir(params string?[] partes)
    {
        var texto = string.Join(" · ", partes.Where(p => !string.IsNullOrWhiteSpace(p)));
        return texto.Length == 0 ? null : texto;
    }

    // ---------------------------------------------------------------- Nombres (los enums se guardan en camelCase)

    internal static string Estado(string? estado) => estado switch
    {
        "pendiente" => "Pendiente",
        "enCurso" => "En curso",
        "completado" => "Completado",
        "enEsperaApoyo" => "En espera de apoyo",
        _ => estado ?? "—"
    };

    internal static string Prioridad(string? prioridad) => prioridad switch
    {
        "normal" => "Normal",
        "alta" => "Alta",
        "critica" => "Crítica",
        _ => prioridad ?? "—"
    };

    private static string TipoApoyo(string? tipo) => tipo == "grua" ? "Grúa" : "Ambulancia";

    private static string TituloCampo(string campo) => campo switch
    {
        "identificacion" => "Identificación",
        "nombre" => "Nombre",
        "apellido" => "Apellido",
        "sexo" => "Sexo",
        "telefono" => "Teléfono",
        "nacionalidad" => "Nacionalidad",
        "edad" => "Edad",
        "placa" => "Placa",
        "tipoVehiculo" => "Tipo de vehículo",
        "marca" => "Marca",
        "modelo" => "Modelo",
        "color" => "Color",
        "marcaTexto" => "Marca (texto)",
        "modeloTexto" => "Modelo (texto)",
        "colorTexto" => "Color (texto)",
        _ => campo
    };
}
