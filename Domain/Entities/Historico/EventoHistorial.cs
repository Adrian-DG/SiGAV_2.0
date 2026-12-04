using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Domain.Abstraction;
using Domain.Enums;
using Domain.Exceptions;

namespace Domain.Entities.Historico;

/// <summary>
/// Una línea del historial de un evento (tabla historico.eventos_historial): qué pasó, cuándo, quién y desde
/// dónde. Lo crea únicamente el agregado <see cref="Operaciones.Evento"/>; es inmutable (solo se
/// agregan líneas). Lo que cambia según la acción va en <see cref="Datos"/>, en JSON, para no tocar el
/// esquema cada vez que una acción guarda algo nuevo; las columnas fijas son las que se filtran y ordenan.
/// </summary>
public class EventoHistorial : IRegistroInmutable
{
    public const int MotivoMaxLength = 500;

    /// <summary>Versión de la forma de <see cref="Datos"/>: subirla si cambia, sin migrar las filas viejas.</summary>
    public const int VersionDatos = 1;

    public long Id { get; private set; }
    public int EventoId { get; private set; }

    /// <summary>Cuándo ocurrió (UTC). Si el evento no la indica, la hora en que se guardó.</summary>
    public DateTime FechaUtc { get; private set; }

    public AccionHistorialEventoEnum Accion { get; private set; }

    /// <summary>App, web o sistema; lo completa la persistencia con la sesión que guarda el cambio.</summary>
    public OrigenCambioEnum Origen { get; private set; }

    /// <summary>Usuario del front desk (sesión web).</summary>
    public int? UsuarioId { get; private set; }

    /// <summary>Agente de la app (sesión móvil).</summary>
    public int? AgenteId { get; private set; }

    /// <summary>Unidad a la que se refiere la acción o, si no la indica, la de la sesión móvil.</summary>
    public int? UnidadId { get; private set; }

    /// <summary>Obligatorio en una corrección o una reasignación.</summary>
    public string? Motivo { get; private set; }

    /// <summary>JSON con lo propio de la acción (siempre incluye "version").</summary>
    public string Datos { get; private set; } = "{}";

    /// <summary>Ya se completó quién hizo el cambio (ver <see cref="CompletarAutor"/>).</summary>
    public bool AutorCompleto { get; private set; }

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Tildes y ñ legibles en la base (se consulta con JSON_VALUE / json_extract)
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    // Requerido por EF Core
    private EventoHistorial() { }

    internal static EventoHistorial Crear(
        AccionHistorialEventoEnum accion,
        DateTime? fechaUtc,
        int? unidadId = null,
        string? motivo = null,
        object? datos = null)
    {
        var nota = string.IsNullOrWhiteSpace(motivo) ? null : motivo.Trim();
        if (nota?.Length > MotivoMaxLength)
            throw new DomainException($"El motivo no puede exceder {MotivoMaxLength} caracteres.");

        var contenido = JsonSerializer.SerializeToNode(datos ?? new { }, Json)?.AsObject() ?? [];
        contenido["version"] = VersionDatos;

        return new EventoHistorial
        {
            Accion = accion,
            FechaUtc = fechaUtc is { } f ? DateTime.SpecifyKind(f, DateTimeKind.Utc) : default,
            UnidadId = unidadId,
            Motivo = nota,
            Datos = contenido.ToJsonString(Json)
        };
    }

    /// <summary>
    /// Quién hizo el cambio y desde dónde: lo completa la persistencia al insertar la línea, con la sesión
    /// de la petición (el dominio no la conoce). <paramref name="ahoraUtc"/> es la hora si la acción no la indicó.
    /// Solo una vez: una línea ya guardada no cambia.
    /// </summary>
    public void CompletarAutor(OrigenCambioEnum origen, int? usuarioId, int? agenteId, int? unidadSesionId, DateTime ahoraUtc)
    {
        if (AutorCompleto) return;

        Origen = origen;
        UsuarioId = usuarioId;
        AgenteId = agenteId;
        UnidadId ??= unidadSesionId;
        if (FechaUtc == default) FechaUtc = DateTime.SpecifyKind(ahoraUtc, DateTimeKind.Utc);
        AutorCompleto = true;
    }
}
