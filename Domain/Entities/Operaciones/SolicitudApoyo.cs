using Domain.Enums;
using Domain.Exceptions;

namespace Domain.Entities.Operaciones;

/// <summary>
/// Pedido de apoyo (ambulancia o grúa) que hace la unidad que atiende el evento (normalmente la vial,
/// que llega primero). La ambulancia la designa Prehospitalaria y la grúa, el call center (R5); el
/// pedido queda atendido al designar la primera unidad de su tipo (<see cref="Evento.AgregarUnidadApoyo"/>
/// con yaLlego = false). Solo puede haber uno pendiente por tipo en cada evento; una vez atendido, la
/// unidad puede pedir otro (p. ej. aparecen más heridos).
/// </summary>
public class SolicitudApoyo
{
    public const int ComentarioMaxLength = 500;
    public const int MaxPacientes = 99;

    public int Id { get; private set; }
    public int EventoId { get; private set; }

    public TipoApoyoEnum Tipo { get; private set; }

    /// <summary>Unidad y agente que lo pidieron desde la app.</summary>
    public int UnidadId { get; private set; }
    public int AgenteId { get; private set; }

    public DateTime SolicitadaUtc { get; private set; }

    /// <summary>Pacientes que reporta el agente (solo ambulancia; estimado; null = no lo indicó).</summary>
    public int? CantidadPacientes { get; private set; }
    public string? Comentario { get; private set; }

    /// <summary>Hora en que se designó la primera unidad de apoyo (null = pendiente).</summary>
    public DateTime? AtendidaUtc { get; private set; }

    public bool Pendiente => AtendidaUtc is null;

    private SolicitudApoyo() { }

    internal static SolicitudApoyo Crear(TipoApoyoEnum tipo, int unidadId, int agenteId, DateTime ahoraUtc, int? cantidadPacientes, string? comentario)
    {
        if (!Enum.IsDefined(tipo)) throw new DomainException("El tipo de apoyo no es válido.");
        if (unidadId <= 0) throw new DomainException("La unidad que solicita el apoyo no es válida.");
        if (agenteId <= 0) throw new DomainException("El agente que solicita el apoyo no es válido.");
        if (cantidadPacientes is not null && tipo != TipoApoyoEnum.Ambulancia)
            throw new DomainException("La cantidad de pacientes solo se indica al pedir una ambulancia.");
        if (cantidadPacientes is < 1 or > MaxPacientes)
            throw new DomainException($"La cantidad de pacientes debe estar entre 1 y {MaxPacientes}.");

        var texto = string.IsNullOrWhiteSpace(comentario) ? null : comentario.Trim();
        if (texto?.Length > ComentarioMaxLength)
            throw new DomainException($"El comentario no puede superar {ComentarioMaxLength} caracteres.");

        return new SolicitudApoyo
        {
            Tipo = tipo,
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
