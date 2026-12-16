using Domain.Enums;
using Domain.Exceptions;

namespace Domain.Entities.Operaciones;

/// <summary>
/// Participación de una unidad en un evento. Denominación y nivel quedan como foto del momento
/// del evento (las estadísticas no cambian si luego se reasigna la denominación o su nivel).
/// </summary>
public class EventoUnidadInfo
{
    public int EventoId { get; private set; }
    public virtual Evento? Evento { get; private set; }

    public int UnidadId { get; private set; }
    public virtual Unidad? Unidad { get; private set; }

    public int DenominacionId { get; private set; }
    public virtual Denominacion? Denominacion { get; private set; }

    public int NivelDenominacionId { get; private set; }
    public virtual NivelDenominacion? NivelDenominacion { get; private set; }

    /// <summary>Agente que operaba la unidad (el de la sesión que reporta, en la app).</summary>
    public int AgenteId { get; private set; }
    public virtual Agente? Agente { get; private set; }

    public RolUnidadEventoEnum Rol { get; private set; }

    /// <summary>
    /// Cuándo se pidió el apoyo (UTC). Solo en un apoyo solicitado (p. ej. la ambulancia que piden la unidad
    /// principal o el call center): con <see cref="LlegadaUtc"/> mide el tiempo de respuesta.
    /// </summary>
    public DateTime? SolicitadoUtc { get; private set; }

    /// <summary>
    /// Cuándo llegó la unidad de apoyo al lugar (UTC): al confirmar su llegada o, si se agregó ya en el
    /// lugar, al agregarla. La llegada de la unidad principal es la del evento (FechaHoraLlegadaUtc).
    /// </summary>
    public DateTime? LlegadaUtc { get; private set; }

    /// <summary>
    /// Cuándo la unidad de apoyo terminó su parte y se retiró (p. ej. la ambulancia trasladó al paciente):
    /// queda libre para otros eventos aunque el evento siga abierto. Nunca en la principal.
    /// </summary>
    public DateTime? RetiradaUtc { get; private set; }

    /// <summary>
    /// Cuándo la central le avisó a la unidad que debe atender el evento (asignación, reasignación o apoyo
    /// designado) y espera su acuse. Null: la unidad no necesita confirmar (p. ej. ella registró el evento).
    /// </summary>
    public DateTime? AvisadaUtc { get; private set; }

    /// <summary>
    /// Cuándo la unidad confirmó desde la app que vio el aviso de <see cref="AvisadaUtc"/>. Con él, la central
    /// distingue una unidad que va en camino de una que no se enteró.
    /// </summary>
    public DateTime? RecibidoUtc { get; private set; }

    /// <summary>
    /// Cuándo la unidad avisó desde la app que va en camino al lugar (UTC). Con <see cref="AvisadaUtc"/> y la
    /// llegada, la central separa el tiempo en salir del tiempo de traslado. Null: aún no sale (o no lo marcó).
    /// </summary>
    public DateTime? EnCaminoUtc { get; private set; }

    /// <summary>La central espera que la unidad confirme que vio el evento.</summary>
    public bool AcusePendiente => AvisadaUtc is not null && RecibidoUtc is null;

    // Requerido por EF Core
    private EventoUnidadInfo() { }

    /// <summary>
    /// Toma la foto de denominación y nivel desde la unidad: el cliente no los envía, así no
    /// pueden quedar inconsistentes. Requiere la unidad con su denominación cargada.
    /// </summary>
    internal static EventoUnidadInfo Crear(Unidad unidad, int agenteId, RolUnidadEventoEnum rol)
    {
        if (!unidad.IsActive) throw new DomainException($"La unidad '{unidad.Ficha}' está desactivada.");
        if (unidad.DenominacionId is not { } denominacionId || unidad.Denominacion is null)
            throw new DomainException($"La unidad '{unidad.Ficha}' no tiene denominación asignada.");
        if (agenteId <= 0) throw new DomainException("El agente de la unidad es requerido.");
        if (!Enum.IsDefined(rol)) throw new DomainException("El rol de la unidad no es válido.");

        return new EventoUnidadInfo
        {
            UnidadId = unidad.Id,
            DenominacionId = denominacionId,
            NivelDenominacionId = unidad.Denominacion.NivelDenominacionId,
            AgenteId = agenteId,
            Rol = rol
        };
    }

    /// <summary>Apoyo que ya llegó (<paramref name="yaLlego"/>) o que se solicita, en <paramref name="ahoraUtc"/>.</summary>
    internal static EventoUnidadInfo CrearApoyo(Unidad unidad, int agenteId, bool yaLlego, DateTime ahoraUtc)
    {
        var apoyo = Crear(unidad, agenteId, yaLlego ? RolUnidadEventoEnum.Apoyo : RolUnidadEventoEnum.ApoyoSolicitado);
        if (yaLlego) apoyo.LlegadaUtc = ahoraUtc;
        else apoyo.SolicitadoUtc = ahoraUtc;
        return apoyo;
    }

    /// <summary>El apoyo solicitado llegó: pasa a apoyo y guarda la hora.</summary>
    internal void ConfirmarLlegada(DateTime llegadaUtc)
    {
        if (Rol != RolUnidadEventoEnum.ApoyoSolicitado)
            throw new DomainException("La unidad no tiene un apoyo solicitado en este evento.");

        Rol = RolUnidadEventoEnum.Apoyo;
        // Relojes desfasados: la llegada nunca queda antes de la solicitud
        LlegadaUtc = SolicitadoUtc is { } solicitado && llegadaUtc < solicitado ? solicitado : llegadaUtc;
    }

    /// <summary>El apoyo terminó su parte en el evento. Repetirlo no cambia la hora.</summary>
    internal void Retirar(DateTime ahoraUtc)
    {
        if (Rol == RolUnidadEventoEnum.Principal)
            throw new DomainException("La unidad principal no se retira: completa el evento.");
        if (RetiradaUtc is not null) return;

        var desde = LlegadaUtc ?? SolicitadoUtc;
        RetiradaUtc = desde is { } d && ahoraUtc < d ? d : ahoraUtc;
    }

    /// <summary>
    /// La unidad pasa a ser la responsable del evento (reasignación de la central o traspaso a la
    /// ambulancia). Si se había retirado, vuelve a participar.
    /// </summary>
    internal void HacerPrincipal(int agenteId)
    {
        if (Rol == RolUnidadEventoEnum.Principal) return;

        Rol = RolUnidadEventoEnum.Principal;
        RetiradaUtc = null;
        CambiarAgente(agenteId);
    }

    /// <summary>
    /// La unidad deja de ser la principal y queda como apoyo retirado: conserva cuándo llegó (la del evento,
    /// <paramref name="llegadaEventoUtc"/>) y se retira en <paramref name="ahoraUtc"/>.
    /// </summary>
    internal void DejarDeSerPrincipal(DateTime? llegadaEventoUtc, DateTime ahoraUtc)
    {
        if (Rol != RolUnidadEventoEnum.Principal)
            throw new DomainException("La unidad no es la principal del evento.");

        Rol = RolUnidadEventoEnum.Apoyo;
        LlegadaUtc ??= llegadaEventoUtc;
        var desde = LlegadaUtc ?? SolicitadoUtc;
        RetiradaUtc = desde is { } d && ahoraUtc < d ? d : ahoraUtc;
    }

    /// <summary>La central avisó a la unidad en <paramref name="ahoraUtc"/>: el acuse anterior deja de valer.</summary>
    internal void EsperarAcuse(DateTime ahoraUtc)
    {
        AvisadaUtc = ahoraUtc;
        RecibidoUtc = null;
        // Un aviso nuevo es un traslado nuevo
        EnCaminoUtc = null;
    }

    /// <summary>
    /// La unidad sale hacia el lugar. Devuelve false si ya lo había marcado (repetirlo no cambia la hora).
    /// Con relojes desfasados, nunca queda antes del aviso.
    /// </summary>
    internal bool MarcarEnCamino(DateTime ahoraUtc)
    {
        if (EnCaminoUtc is not null) return false;

        EnCaminoUtc = AvisadaUtc is { } avisada && ahoraUtc < avisada ? avisada : ahoraUtc;
        return true;
    }

    /// <summary>
    /// La unidad vio el aviso. Devuelve false si no había acuse pendiente (repetirlo no cambia la hora).
    /// Con relojes desfasados, el acuse nunca queda antes del aviso.
    /// </summary>
    internal bool ConfirmarRecibido(DateTime ahoraUtc)
    {
        if (AvisadaUtc is not { } avisada || RecibidoUtc is not null) return false;

        RecibidoUtc = ahoraUtc < avisada ? avisada : ahoraUtc;
        return true;
    }

    internal void CambiarAgente(int agenteId)
    {
        if (agenteId <= 0) throw new DomainException("El agente de la unidad es requerido.");

        // Si cambia el agente, la navegación cargada deja de corresponder
        if (Agente?.Id != agenteId) Agente = null;
        AgenteId = agenteId;
    }
}
