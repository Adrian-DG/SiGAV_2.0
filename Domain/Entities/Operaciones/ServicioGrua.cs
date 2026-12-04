using Domain.Exceptions;

namespace Domain.Entities.Operaciones;

/// <summary>
/// Remolque hecho por la grúa de apoyo de un evento: qué vehículo se llevó y a dónde. El vehículo se guarda
/// como texto (placa y descripción) y no como referencia: los vehículos del evento se reemplazan cada vez que
/// la unidad principal reenvía sus datos. La foto del vehículo cargado es una evidencia del evento.
/// </summary>
public class ServicioGrua
{
    public const int PlacaMaxLength = 20;
    public const int VehiculoMaxLength = 200;
    public const int DestinoMaxLength = 200;
    public const int ComentarioMaxLength = 500;

    public int Id { get; private set; }
    public int EventoId { get; private set; }

    /// <summary>Clave de idempotencia de la app (la cola offline reintenta).</summary>
    public Guid? RequestId { get; private set; }

    /// <summary>Grúa y agente que hicieron el servicio.</summary>
    public int UnidadId { get; private set; }
    public int AgenteId { get; private set; }

    public string? Placa { get; private set; }

    /// <summary>Marca, modelo, color o lo que identifique al vehículo si no tiene placa.</summary>
    public string? Vehiculo { get; private set; }

    /// <summary>A dónde se llevó (p. ej. el depósito o el taller indicado por el propietario).</summary>
    public string Destino { get; private set; } = string.Empty;

    public string? Comentario { get; private set; }

    public DateTime RegistradoUtc { get; private set; }

    private ServicioGrua() { }

    internal static ServicioGrua Crear(
        int unidadId,
        int agenteId,
        string? placa,
        string? vehiculo,
        string destino,
        string? comentario,
        DateTime registradoUtc,
        Guid? requestId)
    {
        if (unidadId <= 0) throw new DomainException("La grúa no es válida.");
        if (agenteId <= 0) throw new DomainException("El agente de la grúa no es válido.");

        var placaLimpia = Texto(placa, PlacaMaxLength, "La placa")?.ToUpperInvariant();
        var descripcion = Texto(vehiculo, VehiculoMaxLength, "La descripción del vehículo");
        if (placaLimpia is null && descripcion is null)
            throw new DomainException("Indique la placa o la descripción del vehículo remolcado.");

        return new ServicioGrua
        {
            RequestId = requestId,
            UnidadId = unidadId,
            AgenteId = agenteId,
            Placa = placaLimpia,
            Vehiculo = descripcion,
            Destino = Texto(destino, DestinoMaxLength, "El destino") ?? throw new DomainException("Indique a dónde se llevó el vehículo."),
            Comentario = Texto(comentario, ComentarioMaxLength, "El comentario"),
            RegistradoUtc = registradoUtc,
        };
    }

    private static string? Texto(string? valor, int maximo, string campo)
    {
        var texto = string.IsNullOrWhiteSpace(valor) ? null : valor.Trim();
        if (texto?.Length > maximo) throw new DomainException($"{campo} no puede superar {maximo} caracteres.");
        return texto;
    }
}
