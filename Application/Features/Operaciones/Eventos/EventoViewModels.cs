using Domain.Enums;

namespace Application.Features.Operaciones.Eventos;

/// <summary>
/// Fila del listado. Los nombres coinciden con EventoListItem de la app móvil
/// (Mobile/src/features/events/types.ts); de Agente en adelante son para front desk (la app los ignora).
/// Agente/UnidadId/AgenteId: la unidad principal y quien la operaba. TotalPersonas/TotalVehiculos:
/// todos los del evento (el principal incluido). SolicitandoApoyo: la unidad en campo pidió apoyo (ambulancia
/// o grúa) y aún no se designa (no es un estado del evento); ApoyosPendientes: de qué tipos. Las fechas
/// van en UTC (con "Z").
/// </summary>
public record EventoListItemViewModel(
    int Id,
    EstadoEventoEnum Estado,
    IReadOnlyList<string> Tipos,
    IReadOnlyList<CategoriaEventoEnum> Categorias,
    string? CiudadanoPrincipal,
    string? VehiculoDescripcion,
    string? Direccion,
    DateTime FechaHoraReporte,
    string UnidadFicha,
    string UnidadDenominacion,
    string? Agente,
    string? Tramo,
    int TotalPersonas,
    int TotalVehiculos,
    int? UnidadId,
    int? AgenteId,
    bool SolicitandoApoyo = false,
    IReadOnlyList<TipoApoyoEnum>? ApoyosPendientes = null,
    PrioridadEventoEnum Prioridad = PrioridadEventoEnum.Normal,
    /// <summary>
    /// Evento abierto cuya unidad principal aún no confirma que vio el aviso de la central: desde cuándo se le
    /// avisó (UTC). Null si ya lo vio o no tenía que confirmarlo.
    /// </summary>
    DateTime? SinAcuseDesde = null,
    /// <summary>Evento pendiente cuya unidad principal avisó que va en camino: desde cuándo (UTC).</summary>
    DateTime? EnCaminoDesde = null);

public record EventoDetalleViewModel(
    int Id,
    Guid? RequestId,
    EstadoEventoEnum Estado,
    CanalReporteEnum CanalReporte,
    int? TipoCierreId,
    string? TipoCierre,
    bool IsActive,
    decimal Latitud,
    decimal Longitud,
    string? Direccion,
    int MunicipioId,
    string Municipio,
    string Provincia,
    int? TramoId,
    string? Tramo,
    string? Comentario,
    DateTime FechaHoraReporte,
    DateTime? FechaHoraLlegada,
    DateTime? FechaHoraCompletado,
    IReadOnlyList<EventoTipoViewModel> Tipos,
    IReadOnlyList<EventoUnidadViewModel> Unidades,
    IReadOnlyList<EventoVehiculoViewModel> Vehiculos,
    IReadOnlyList<EventoCiudadanoViewModel> Ciudadanos,
    IReadOnlyList<EventoEvidenciaViewModel> Evidencias,
    DateTime CreatedAt,
    IReadOnlyList<SolicitudApoyoViewModel>? SolicitudesApoyo = null,
    PrioridadEventoEnum Prioridad = PrioridadEventoEnum.Normal,
    bool PrioridadManual = false,
    IReadOnlyList<ServicioGruaViewModel>? ServiciosGrua = null);

/// <summary>Vehículo remolcado por la grúa de apoyo (ver RegistrarServicioGruaCommand).</summary>
public record ServicioGruaViewModel(
    int Id, int UnidadId, string UnidadFicha, string? Placa, string? Vehiculo, string Destino, string? Comentario, DateTime RegistradoUtc);

public record EventoTipoViewModel(int Id, string Nombre, CategoriaEventoEnum Categoria);

/// <summary>
/// FechaHoraSolicitado: cuándo se pidió el apoyo (solo apoyos solicitados, p. ej. una ambulancia);
/// FechaHoraLlegada: cuándo llegó el apoyo (la llegada de la principal es la del evento).
/// </summary>
public record EventoUnidadViewModel(
    int UnidadId,
    string Ficha,
    int DenominacionId,
    string Denominacion,
    string NivelDenominacion,
    RolUnidadEventoEnum Rol,
    int AgenteId,
    string Agente,
    DateTime? FechaHoraSolicitado = null,
    DateTime? FechaHoraLlegada = null,
    DateTime? FechaHoraRetirada = null,
    /// <summary>Cuándo la central le avisó (asignación, reasignación o apoyo designado); null si no tenía que confirmar.</summary>
    DateTime? FechaHoraAvisada = null,
    /// <summary>Cuándo la unidad confirmó desde la app que vio el aviso; null = aún no.</summary>
    DateTime? FechaHoraRecibido = null,
    /// <summary>Cuándo la unidad avisó que salía hacia el lugar; null = no lo marcó.</summary>
    DateTime? FechaHoraEnCamino = null);

public record EventoCiudadanoViewModel(
    int Id,
    RolCiudadanoEnum Rol,
    string? Identificacion,
    string? Nombre,
    string? Apellido,
    SexoEnum Sexo,
    string? Telefono,
    string? Nacionalidad,
    /// <summary>Id del vehículo del evento (Vehiculos) en que iba; null = sin vehículo.</summary>
    int? VehiculoId,
    /// <summary>Tipos atendidos a la persona (Tipos[].Id del evento); vacío = ninguno propio.</summary>
    IReadOnlyList<int> TipoEventoIds,
    /// <summary>Edad en años al momento del evento.</summary>
    int? Edad,
    /// <summary>
    /// Atención prehospitalaria (solo pacientes). null si no la hubo o si quien consulta no puede ver
    /// datos clínicos (front desk sin el permiso prehospitalaria.ver).
    /// </summary>
    AtencionPrehospitalariaViewModel? Atencion = null,
    /// <summary>Id de la nacionalidad (para que el front desk corrija los datos sin perderla).</summary>
    int? NacionalidadId = null);

/// <summary>
/// Marca/modelo/color: el nombre del catálogo o, si no estaba en el catálogo, el texto libre.
/// TipoEventoIds: tipos atendidos al vehículo (Tipos[].Id del evento).
/// </summary>
public record EventoVehiculoViewModel(
    int Id,
    string? Placa,
    string? TipoVehiculo,
    string? Marca,
    string? Modelo,
    string? Color,
    string Descripcion,
    IReadOnlyList<int> TipoEventoIds,
    /// <summary>Ids de catálogo (null = no indicado o texto libre), para corregir el vehículo sin perder lo que tiene.</summary>
    int? TipoVehiculoId = null,
    int? MarcaId = null,
    int? ModeloId = null,
    int? ColorId = null);

/// <summary>
/// El archivo se descarga de GET /api/eventos/{eventoId}/evidencias/{id}/archivo (la clave interna del
/// almacenamiento no se expone). CiudadanoId/VehiculoId: Ciudadanos[].Id / Vehiculos[].Id del evento.
/// </summary>
public record EventoEvidenciaViewModel(
    int Id,
    TipoEvidenciaEnum Tipo,
    string ContentType,
    long TamanoBytes,
    int? CiudadanoId,
    int? VehiculoId,
    DateTime Registrada);

/// <summary>
/// VehiculoIds/CiudadanoIds: Ids que asignó la API a cada vehículo y persona, en el mismo orden del
/// request. La app los usa para asociar evidencias (foto de placa, de cédula) a cada uno.
/// </summary>
public record RegistrarEventoResult(int Id, bool EsDuplicado, IReadOnlyList<int> VehiculoIds, IReadOnlyList<int> CiudadanoIds);
