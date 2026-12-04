using Application.Contracts;
using Application.Contracts.Authentication;
using Application.Features.Prehospitalaria;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Presentation.Authorization;

namespace Presentation.Controllers.Prehospitalaria;

/// <summary>
/// Atenciones prehospitalarias (pacientes atendidos por las ambulancias). Son datos clínicos: solo front
/// desk con prehospitalaria.ver. Las registra la ambulancia desde la app (PUT /eventos/{id}/atenciones o
/// dentro del registro del evento) y el detalle completo es el del evento (GET /eventos/{id}).
/// </summary>
[Authorize(Policy = SesionPolicies.Web)]
[RequierePermiso(Permisos.PrehospitalariaVer)]
[Route("api/prehospitalaria")]
public class PrehospitalariaController(IMediator mediator) : GenericController(mediator)
{
    /// <summary>
    /// Listado paginado, más recientes primero. desde/hasta: días operativos de RD (yyyy-MM-dd);
    /// unidadId: una unidad del evento (la ambulancia); fueTrasladado; paciente: cédula, nombre o apellido.
    /// </summary>
    [HttpGet("atenciones")]
    public async Task<IActionResult> Atenciones([FromQuery] GetAtencionesQuery query, CancellationToken cancellationToken)
        => Ok(await Mediator.Send(query, cancellationToken));

    /// <summary>
    /// Eventos en los que se pidió una ambulancia o participa una (sean o no accidentes); el call center
    /// R5 los ve en /eventos. Primero los que esperan que se designe la ambulancia, luego los más
    /// recientes. filtro: Todos, SinCompletar (por defecto) o SolicitandoApoyo; desde/hasta: días
    /// operativos de RD (yyyy-MM-dd).
    /// </summary>
    [HttpGet("eventos")]
    public async Task<IActionResult> Eventos([FromQuery] GetEventosAmbulanciaQuery query, CancellationToken cancellationToken)
        => Ok(await Mediator.Send(query, cancellationToken));

    /// <summary>
    /// Excel de las atenciones del rango (máx. 366 días), con los mismos filtros del listado: hoja de
    /// atenciones (una fila por paciente), hoja de signos vitales (una fila por toma) y parámetros.
    /// </summary>
    [HttpGet("reporte")]
    public async Task<IActionResult> Reporte([FromQuery] ExportarAtencionesQuery query, CancellationToken cancellationToken)
    {
        var archivo = await Mediator.Send(query, cancellationToken);
        return File(archivo.Contenido, IHojaCalculo.ContentType, archivo.Nombre);
    }
}

/// <summary>
/// Catálogo de centros de salud (destino de los traslados). Los formularios leen los activos de
/// GET /catalogos/hospitales; aquí se administran con hospitales.gestionar.
/// </summary>
[Authorize(Policy = SesionPolicies.Web)]
[RequierePermiso(Permisos.HospitalesGestionar)]
[Route("api/hospitales")]
public class HospitalesController(IMediator mediator) : GenericController(mediator)
{
    /// <summary>Hospitales por nombre, con cuántos traslados recibieron. Sin incluirInactivos, solo los activos.</summary>
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] GetHospitalesQuery query, CancellationToken cancellationToken)
        => Ok(await Mediator.Send(query, cancellationToken));

    /// <summary>Alta: nombre (único) y provincia opcional. 409 si el nombre ya existe.</summary>
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateHospitalCommand command, CancellationToken cancellationToken)
    {
        var id = await Mediator.Send(command, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, new { id });
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update([FromRoute] int id, [FromBody] UpdateHospitalRequest request, CancellationToken cancellationToken)
    {
        await Mediator.Send(new UpdateHospitalCommand(id, request.Nombre, request.ProvinciaId), cancellationToken);
        return NoContent();
    }

    /// <summary>Activa (true) o desactiva (false). Un hospital desactivado deja de ofrecerse en los formularios.</summary>
    [HttpPatch("{id:int}/estado")]
    public async Task<IActionResult> CambiarEstado([FromRoute] int id, [FromBody] CambiarEstadoRequest request, CancellationToken cancellationToken)
    {
        await Mediator.Send(new CambiarEstadoHospitalCommand(id, request.Activo), cancellationToken);
        return NoContent();
    }

    public record UpdateHospitalRequest(string Nombre, int? ProvinciaId);

    public record CambiarEstadoRequest(bool Activo);
}
