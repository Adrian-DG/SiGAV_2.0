using Application.Contracts;
using Application.Contracts.Authentication;
using Application.Features.Operaciones.Eventos;
using Domain.Enums;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Presentation.Authorization;

namespace Presentation.Controllers.Operaciones;

/// <summary>
/// Eventos (Asistencias en SiGAV 1.0). Front desk opera sobre cualquier evento; la app móvil solo
/// sobre los de su unidad, y para cambiar el estado su unidad debe ser la principal.
/// </summary>
[Authorize(Policy = SesionPolicies.Operativa)]
[Route("api/eventos")]
public class EventosController(IMediator mediator) : GenericController(mediator)
{
    /// <summary>
    /// Listado paginado (más recientes primero). desde/hasta: días operativos de RD (yyyy-MM-dd).
    /// agenteId/unidadId/denominacionId: eventos en que participan; ciudadano: cédula, nombre,
    /// apellido, teléfono o placa.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] GetEventosQuery query, CancellationToken cancellationToken)
        => Ok(await Mediator.Send(query, cancellationToken));

    /// <summary>
    /// Ubicación y categorías de los eventos del período, para el mapa de calor (solo front desk).
    /// Por defecto los últimos 30 días; como máximo 20 000 puntos (los más recientes).
    /// </summary>
    [Authorize(Policy = SesionPolicies.Web)]
    [HttpGet("mapa")]
    public async Task<IActionResult> Mapa([FromQuery] DateOnly? desde, [FromQuery] DateOnly? hasta, CancellationToken cancellationToken)
        => Ok(await Mediator.Send(new GetMapaEventosQuery(desde, hasta), cancellationToken));

    /// <summary>Opciones de los filtros del listado: agentes, unidades, denominaciones y tramos.</summary>
    [Authorize(Policy = SesionPolicies.Web)]
    [HttpGet("filtros")]
    public async Task<IActionResult> Filtros(CancellationToken cancellationToken)
        => Ok(await Mediator.Send(new GetFiltrosEventosQuery(), cancellationToken));

    /// <summary>App: eventos pendientes o en curso de la unidad de la sesión (los asigna el call center).</summary>
    [Authorize(Policy = SesionPolicies.Movil)]
    [HttpGet("asignados")]
    public async Task<IActionResult> Asignados(CancellationToken cancellationToken)
        => Ok(await Mediator.Send(new GetEventosAsignadosQuery(), cancellationToken));

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get([FromRoute] int id, CancellationToken cancellationToken)
        => Ok(await Mediator.Send(new GetEventoQuery(id), cancellationToken));

    /// <summary>
    /// Línea de tiempo del evento: sus momentos (reporte, llegada, apoyos, cierre) y los tiempos entre
    /// ellos frente a las metas (Estadisticas:MetasLlegada y Estadisticas:MetasApoyo). Solo front desk.
    /// </summary>
    [RequierePermiso(Permisos.EventosVer)]
    [HttpGet("{id:int}/linea-tiempo")]
    public async Task<IActionResult> LineaTiempo([FromRoute] int id, CancellationToken cancellationToken)
        => Ok(await Mediator.Send(new GetLineaTiempoEventoQuery(id), cancellationToken));

    /// <summary>
    /// Formulario de asistencia (APVI-FOR-003) del evento, en PDF para imprimir o archivar. Solo front
    /// desk con permiso de eventos: incluye cédulas, teléfonos y firmas de los ciudadanos.
    /// </summary>
    [RequierePermiso(Permisos.EventosVer)]
    [HttpGet("{id:int}/reporte")]
    public async Task<IActionResult> Reporte([FromRoute] int id, CancellationToken cancellationToken)
    {
        var reporte = await Mediator.Send(new GetReporteEventoQuery(id), cancellationToken);
        // inline: el navegador lo abre en su visor; el nombre se usa al guardarlo
        Response.Headers.ContentDisposition = $"inline; filename=\"{reporte.NombreArchivo}\"";
        return File(reporte.Contenido, IReporteAsistencia.ContentType);
    }

    /// <summary>
    /// Registra un evento. Idempotente por requestId: un reenvío devuelve 200 con el evento existente
    /// y esDuplicado = true; un registro nuevo devuelve 201.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Registrar([FromBody] RegistrarEventoCommand command, CancellationToken cancellationToken)
    {
        var resultado = await Mediator.Send(command, cancellationToken);
        return resultado.EsDuplicado
            ? Ok(resultado)
            : CreatedAtAction(nameof(Get), new { id = resultado.Id }, resultado);
    }

    /// <summary>
    /// App: envía un evento asignado por el call center, completado en campo (mismo cuerpo que el
    /// registro): reemplaza sus datos, vehículos y personas y, con fecha de cierre, lo completa. Solo la
    /// unidad principal y mientras no esté completado. Idempotente por requestId (reenvío: esDuplicado).
    /// </summary>
    [Authorize(Policy = SesionPolicies.Movil)]
    [HttpPut("{id:int}")]
    public async Task<IActionResult> Actualizar([FromRoute] int id, [FromBody] RegistrarEventoCommand datos, CancellationToken cancellationToken)
        => Ok(await Mediator.Send(new ActualizarEventoCommand(id, datos), cancellationToken));

    /// <summary>
    /// App: la ambulancia registra la atención prehospitalaria de sus pacientes en un evento en que
    /// participa (también como apoyo, y aunque el evento ya esté completado). Solo agrega o actualiza a
    /// esos pacientes; si la unidad era un apoyo solicitado, confirma su llegada. Idempotente por el
    /// requestId de cada atención. Devuelve el Id de cada paciente en el evento, en el orden enviado.
    /// </summary>
    [Authorize(Policy = SesionPolicies.Movil)]
    [HttpPut("{id:int}/atenciones")]
    public async Task<IActionResult> RegistrarAtenciones([FromRoute] int id, [FromBody] RegistrarAtencionesRequest request, CancellationToken cancellationToken)
        => Ok(await Mediator.Send(new RegistrarAtencionesCommand(id, request.Pacientes), cancellationToken));

    /// <summary>La unidad llegó al lugar (Pendiente → En curso). Sin fecha se usa la hora actual.</summary>
    [HttpPatch("{id:int}/iniciar")]
    public async Task<IActionResult> Iniciar([FromRoute] int id, [FromBody] IniciarRequest? request, CancellationToken cancellationToken)
    {
        await Mediator.Send(new IniciarAtencionEventoCommand(id, request?.FechaHoraLlegadaUtc), cancellationToken);
        return NoContent();
    }

    /// <summary>
    /// La unidad en campo pide apoyo (solo app; evento activo y sin completar): tipo 1 = ambulancia (con la
    /// cantidad de pacientes, opcional) o 2 = grúa. Quien lo designa recibe el aviso en tiempo real. 409 si
    /// ya hay un pedido pendiente de ese tipo.
    /// </summary>
    [Authorize(Policy = SesionPolicies.Movil)]
    [HttpPost("{id:int}/solicitud-apoyo")]
    public async Task<IActionResult> SolicitarApoyo([FromRoute] int id, [FromBody] SolicitarApoyoRequest request, CancellationToken cancellationToken)
        => Ok(await Mediator.Send(new SolicitarApoyoCommand(id, request.Tipo, request.CantidadPacientes, request.Comentario), cancellationToken));

    /// <summary>
    /// Pedidos de apoyo sin atender que el usuario puede designar, los más antiguos primero: ambulancias con
    /// prehospitalaria.asignar, grúas con eventos.asignar.
    /// </summary>
    [Authorize(Policy = SesionPolicies.Web)]
    [HttpGet("solicitudes-apoyo")]
    public async Task<IActionResult> SolicitudesApoyoPendientes(CancellationToken cancellationToken)
        => Ok(await Mediator.Send(new GetSolicitudesApoyoPendientesQuery(), cancellationToken));

    /// <summary>
    /// Unidades del tipo indicado (1 = ambulancia, 2 = grúa) con sesión abierta en la app que pueden ir como
    /// apoyo del evento: primero las del tramo del evento y las disponibles. Front desk con el permiso del
    /// tipo (ambulancia: prehospitalaria.asignar; grúa: eventos.asignar).
    /// </summary>
    [HttpGet("{id:int}/unidades-apoyo")]
    public async Task<IActionResult> UnidadesApoyo([FromRoute] int id, [FromQuery] TipoApoyoEnum tipo, CancellationToken cancellationToken)
        => Ok(await Mediator.Send(new GetUnidadesApoyoDisponiblesQuery(id, tipo), cancellationToken));

    /// <summary>
    /// Designa una ambulancia o una grúa (según el nivel de su denominación) como apoyo del evento (activo y
    /// sin completar): queda como apoyo solicitado con la hora. Front desk con el permiso del tipo; se llama
    /// una vez por unidad. La unidad designada y la principal reciben la notificación si tienen la app
    /// conectada. 409 si no tiene sesión, no es de apoyo o no está libre.
    /// </summary>
    [HttpPost("{id:int}/apoyos")]
    public async Task<IActionResult> DesignarApoyo([FromRoute] int id, [FromBody] DesignarApoyoRequest request, CancellationToken cancellationToken)
        => Ok(await Mediator.Send(new DesignarApoyoCommand(id, request.UnidadId, request.AgenteId), cancellationToken));

    /// <summary>La unidad de apoyo solicitada llegó al lugar (solo app; el estado del evento no cambia).</summary>
    [Authorize(Policy = SesionPolicies.Movil)]
    [HttpPatch("{id:int}/llegada-apoyo")]
    public async Task<IActionResult> ConfirmarLlegadaApoyo([FromRoute] int id, CancellationToken cancellationToken)
    {
        await Mediator.Send(new ConfirmarLlegadaApoyoCommand(id), cancellationToken);
        return NoContent();
    }

    /// <summary>
    /// La unidad de apoyo (p. ej. la ambulancia) terminó su parte y queda libre; el evento deja de aparecer
    /// en sus asignados. Solo app; se admite con el evento ya completado.
    /// </summary>
    [Authorize(Policy = SesionPolicies.Movil)]
    [HttpPatch("{id:int}/retirar-apoyo")]
    public async Task<IActionResult> RetirarApoyo([FromRoute] int id, CancellationToken cancellationToken)
    {
        await Mediator.Send(new RetirarApoyoCommand(id), cancellationToken);
        return NoContent();
    }

    [HttpPatch("{id:int}/completar")]
    public async Task<IActionResult> Completar([FromRoute] int id, [FromBody] CompletarRequest request, CancellationToken cancellationToken)
    {
        await Mediator.Send(new CompletarEventoCommand(id, request.TipoCierreId, request.FechaHoraCompletadoUtc), cancellationToken);
        return NoContent();
    }

    /// <summary>
    /// Cambia el agente que atiende el evento por parte de una unidad. App: su unidad, y el agente debe
    /// ser el de la sesión o su componente. Front desk: unidadId (sin indicar, la principal).
    /// </summary>
    [HttpPatch("{id:int}/agente")]
    public async Task<IActionResult> CambiarAgente([FromRoute] int id, [FromBody] CambiarAgenteRequest request, CancellationToken cancellationToken)
    {
        await Mediator.Send(new CambiarAgenteEventoCommand(id, request.AgenteId, request.UnidadId), cancellationToken);
        return NoContent();
    }

    [Authorize(Policy = SesionPolicies.Web)]
    [HttpPatch("{id:int}/anular")]
    public async Task<IActionResult> Anular([FromRoute] int id, CancellationToken cancellationToken)
    {
        await Mediator.Send(new AnularEventoCommand(id), cancellationToken);
        return NoContent();
    }

    /// <summary>
    /// Sube una evidencia (multipart/form-data): archivo (JPEG, PNG o WebP, máx. 10 MB), tipo
    /// (1 Foto, 2 Firma del ciudadano, 3 Firma del agente, 4 Foto de placa, 5 Foto de cédula) y,
    /// opcionales, requestId (idempotencia), ciudadanoId o vehiculoId (de este evento). La app solo
    /// puede subirla a eventos en que participa su unidad. Nueva: 201; reenvío: 200 con esDuplicado.
    /// </summary>
    [HttpPost("{id:int}/evidencias")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(LimiteSubida)]
    [RequestFormLimits(MultipartBodyLengthLimit = LimiteSubida)]
    public async Task<IActionResult> SubirEvidencia([FromRoute] int id, [FromForm] SubirEvidenciaRequest request, CancellationToken cancellationToken)
    {
        await using var contenido = request.Archivo?.OpenReadStream();
        var resultado = await Mediator.Send(
            new RegistrarEvidenciaCommand(id, request.Tipo, contenido!, request.RequestId, request.CiudadanoId, request.VehiculoId),
            cancellationToken);

        return resultado.EsDuplicado
            ? Ok(resultado)
            : CreatedAtAction(nameof(GetArchivoEvidencia), new { id, evidenciaId = resultado.Id }, resultado);
    }

    /// <summary>Archivo de la evidencia (la imagen), con su content type.</summary>
    [HttpGet("{id:int}/evidencias/{evidenciaId:int}/archivo")]
    public async Task<IActionResult> GetArchivoEvidencia([FromRoute] int id, [FromRoute] int evidenciaId, CancellationToken cancellationToken)
    {
        var archivo = await Mediator.Send(new GetArchivoEvidenciaQuery(id, evidenciaId), cancellationToken);

        // Una evidencia no cambia nunca: el navegador puede reutilizarla (solo él, no proxies)
        Response.Headers.CacheControl = "private, max-age=86400";
        Response.Headers.ContentDisposition = $"inline; filename=\"{archivo.NombreArchivo}\"";
        return File(archivo.Contenido, archivo.ContentType);
    }

    // Archivo más el resto del formulario
    private const long LimiteSubida = ArchivoEvidencia.MaxBytes + 1024 * 1024;

    public record SubirEvidenciaRequest(
        IFormFile? Archivo,
        TipoEvidenciaEnum Tipo,
        Guid? RequestId,
        int? CiudadanoId,
        int? VehiculoId);

    public record IniciarRequest(DateTime? FechaHoraLlegadaUtc);

    public record DesignarApoyoRequest(int UnidadId, int? AgenteId);
    public record SolicitarApoyoRequest(TipoApoyoEnum Tipo, int? CantidadPacientes, string? Comentario);

    public record RegistrarAtencionesRequest(IReadOnlyList<AtencionPacienteRequest> Pacientes);

    public record CompletarRequest(int TipoCierreId, DateTime? FechaHoraCompletadoUtc);

    public record CambiarAgenteRequest(int AgenteId, int? UnidadId);
}
