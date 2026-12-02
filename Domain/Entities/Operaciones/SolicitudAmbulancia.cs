using Domain.Exceptions;

namespace Domain.Entities.Operaciones;

/// <summary>
/// Pedido de ambulancia que hace la unidad que atiende el evento (normalmente la vial, que llega
/// primero) a la central. La central la atiende designando una o varias ambulancias
/// (<see cref="Evento.AgregarUnidadApoyo"/> con yaLlego = false). Solo puede haber una pendiente por
/// evento; una vez atendida, la unidad puede pedir otra (p. ej. aparecen más heridos).
/// </summary>
public class SolicitudAmbulancia
{
    public const int ComentarioMaxLength = 500;
    public const int MaxPacientes = 99;

    public int Id { get; private set; }
    public int EventoId { get; private set; }

    /// <summary>Unidad y agente que la pidieron desde la app.</summary>
    public int UnidadId { get; private set; }
    public int AgenteId { get; private set; }

    public DateTime SolicitadaUtc { get; private set; }

    /// <summary>Pacientes que reporta el agente (estimado; null = no lo indicó).</summary>
    public int? CantidadPacientes { get; private set; }
    public string? Comentario { get; private set; }

    /// <summary>Hora en que la central designó la primera ambulancia (null = pendiente).</summary>
    public DateTime? AtendidaUtc { get; private set; }

    public bool Pendiente => AtendidaUtc is null;

    private SolicitudAmbulancia() { }

    internal static SolicitudAmbulancia Crear(int unidadId, int agenteId, DateTime ahoraUtc, int? cantidadPacientes, string? comentario)
    {
        if (unidadId <= 0) throw new DomainException("La unidad que solicita la ambulancia no es válida.");
        if (agenteId <= 0) throw new DomainException("El agente que solicita la ambulancia no es válido.");
        if (cantidadPacientes is < 1 or > MaxPacientes)
            throw new DomainException($"La cantidad de pacientes debe estar entre 1 y {MaxPacientes}.");

        var texto = string.IsNullOrWhiteSpace(comentario) ? null : comentario.Trim();
        if (texto?.Length > ComentarioMaxLength)
            throw new DomainException($"El comentario no puede superar {ComentarioMaxLength} caracteres.");

        return new SolicitudAmbulancia
        {
            UnidadId = unidadId,
            AgenteId = agenteId,
            SolicitadaUtc = ahoraUtc,
            CantidadPacientes = cantidadPacientes,
            Comentario = texto,
        };
    }

    internal void Atender(DateTime ahoraUtc)
    {
        if (AtendidaUtc is null) AtendidaUtc = ahoraUtc < SolicitadaUtc ? SolicitadaUtc : ahoraUtc;
    }
}
