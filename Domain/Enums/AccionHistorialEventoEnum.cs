namespace Domain.Enums;

/// <summary>Qué pasó en una línea del historial del evento (historico.eventos_historial).</summary>
public enum AccionHistorialEventoEnum
{
    /// <summary>Se registró el evento (desde la app o asignado por la central). Datos: foto del evento.</summary>
    Registrado = 1,

    /// <summary>La unidad envió los datos del evento desde la app. Datos: foto del evento.</summary>
    DatosActualizados = 2,

    /// <summary>La central corrigió datos del evento. Datos: cambios (antes y después).</summary>
    Correccion = 3,

    EstadoCambiado = 4,
    PrioridadCambiada = 5,

    /// <summary>La central pasó el evento a otra unidad.</summary>
    Reasignado = 6,

    /// <summary>La unidad en campo entregó el evento a la ambulancia que llegó.</summary>
    Traspasado = 7,

    AgenteCambiado = 8,
    ApoyoSolicitado = 9,
    ApoyoDesignado = 10,

    /// <summary>Se agregó una unidad de apoyo que ya estaba en el lugar.</summary>
    ApoyoAgregado = 11,

    ApoyoLlego = 12,
    ApoyoRetirado = 13,
    EvidenciaAgregada = 14,
    AtencionRegistrada = 15,

    /// <summary>La grúa registró su servicio (vehículo remolcado, destino).</summary>
    ServicioGrua = 16,

    Completado = 17,
    Anulado = 18,

    /// <summary>La unidad confirmó desde la app que vio el aviso de la central (asignación, reasignación o apoyo).</summary>
    Recibido = 19,

    /// <summary>La unidad avisó desde la app que va en camino al lugar.</summary>
    EnCamino = 20
}
