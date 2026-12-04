using Application.Common;
using Application.Common.Models;
using Application.Contracts;
using Domain.Entities.Operaciones;
using Domain.Enums;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Prehospitalaria;

/// <summary>
/// Una atención prehospitalaria (un paciente atendido por la ambulancia) en el listado. El detalle
/// clínico completo es el del evento (GET /eventos/{EventoId}, persona CiudadanoId).
/// <see cref="Ambulancia"/>: la unidad de nivel ambulancia del evento (ficha · denominación); si el evento
/// no tiene, null. <see cref="SolicitadaUtc"/>/<see cref="LlegadaUtc"/>: cuándo se pidió y llegó esa
/// ambulancia, si se pidió como apoyo (tiempo de respuesta).
/// </summary>
public record AtencionListItemViewModel(
    int EventoId,
    int CiudadanoId,
    DateTime FechaHoraReporte,
    EstadoEventoEnum EstadoEvento,
    string Paciente,
    string? Identificacion,
    SexoEnum Sexo,
    int? Edad,
    RolCiudadanoEnum Rol,
    TipoAtencionPrehospitalariaEnum TipoAtencion,
    CausaAtencionPrehospitalariaEnum Causa,
    bool FueTrasladado,
    int? HospitalId,
    string? Hospital,
    MotivoNoTrasladoEnum? MotivoNoTraslado,
    string? DiagnosticoPresuntivo,
    int? AmbulanciaUnidadId,
    string? Ambulancia,
    string? Medico,
    string Municipio,
    string Provincia,
    DateTime? SolicitadaUtc,
    DateTime? LlegadaUtc,
    int TomasSignosVitales);

/// <summary>
/// Filtros comunes del listado y del Excel. Fechas: días operativos de RD (por fecha de reporte del
/// evento). UnidadId: una unidad que participa en el evento (normalmente la ambulancia). Paciente:
/// cédula, nombre o apellido.
/// </summary>
public interface IFiltrosAtenciones
{
    DateOnly? Desde { get; }
    DateOnly? Hasta { get; }
    int? UnidadId { get; }
    int? HospitalId { get; }
    TipoAtencionPrehospitalariaEnum? TipoAtencion { get; }
    CausaAtencionPrehospitalariaEnum? Causa { get; }
    bool? FueTrasladado { get; }
    string? Paciente { get; }
}

// Query: atenciones de los eventos no anulados, más recientes primero.
public record GetAtencionesQuery(
    DateOnly? Desde = null,
    DateOnly? Hasta = null,
    int? UnidadId = null,
    int? HospitalId = null,
    TipoAtencionPrehospitalariaEnum? TipoAtencion = null,
    CausaAtencionPrehospitalariaEnum? Causa = null,
    bool? FueTrasladado = null,
    string? Paciente = null,
    int Page = 1,
    int Size = 20) : IRequest<PagedResult<AtencionListItemViewModel>>, IPagedQuery, IFiltrosAtenciones;

public class GetAtencionesQueryValidator : PagedQueryValidator<GetAtencionesQuery>
{
    public GetAtencionesQueryValidator() => Include(new FiltrosAtencionesValidator<GetAtencionesQuery>());
}

internal class FiltrosAtencionesValidator<T> : AbstractValidator<T> where T : IFiltrosAtenciones
{
    public const int PacienteMaxLength = 100;

    public FiltrosAtencionesValidator()
    {
        RuleFor(x => x.Desde)
            .Must((q, desde) => desde is null || q.Hasta is null || desde <= q.Hasta)
            .WithMessage("La fecha inicial no puede ser posterior a la final.");
        RuleFor(x => x.TipoAtencion).IsInEnum().When(x => x.TipoAtencion.HasValue).WithMessage("El tipo de atención no es válido.");
        RuleFor(x => x.Causa).IsInEnum().When(x => x.Causa.HasValue).WithMessage("La causa no es válida.");
        RuleFor(x => x.Paciente)
            .MaximumLength(PacienteMaxLength)
            .WithMessage($"La búsqueda del paciente no puede exceder {PacienteMaxLength} caracteres.");
    }
}

public class GetAtencionesQueryHandler(IReadDbContext db) : IRequestHandler<GetAtencionesQuery, PagedResult<AtencionListItemViewModel>>
{
    public async Task<PagedResult<AtencionListItemViewModel>> Handle(GetAtencionesQuery request, CancellationToken cancellationToken)
        => await AtencionesConsulta.Filtrar(db, request)
            .OrderByDescending(c => c.Evento!.FechaHoraReporteUtc)
            .ThenByDescending(c => c.EventoId)
            .ThenBy(c => c.Id)
            .Select(AtencionesConsulta.Proyeccion)
            .ToPagedResultAsync(request.Page, request.Size, cancellationToken);
}

internal static class AtencionesConsulta
{
    /// <summary>Personas con atención prehospitalaria de eventos no anulados, con los filtros aplicados.</summary>
    public static IQueryable<EventoCiudadanoInfo> Filtrar(IReadDbContext db, IFiltrosAtenciones f)
    {
        var query = db.EventoCiudadanos.Where(c => c.Atencion != null && c.Evento!.IsActive);

        if (f.Desde is { } desde)
        {
            var desdeUtc = ZonaHorariaOperativa.InicioDelDiaUtc(desde);
            query = query.Where(c => c.Evento!.FechaHoraReporteUtc >= desdeUtc);
        }
        if (f.Hasta is { } hasta)
        {
            var hastaExclusivoUtc = ZonaHorariaOperativa.InicioDelDiaUtc(hasta.AddDays(1));
            query = query.Where(c => c.Evento!.FechaHoraReporteUtc < hastaExclusivoUtc);
        }
        if (f.UnidadId is { } unidadId) query = query.Where(c => c.Evento!.Unidades.Any(u => u.UnidadId == unidadId));
        if (f.HospitalId is { } hospitalId) query = query.Where(c => c.Atencion!.HospitalId == hospitalId);
        if (f.TipoAtencion is { } tipo) query = query.Where(c => c.Atencion!.TipoAtencion == tipo);
        if (f.Causa is { } causa) query = query.Where(c => c.Atencion!.Causa == causa);
        if (f.FueTrasladado is { } trasladado) query = query.Where(c => c.Atencion!.FueTrasladado == trasladado);
        if (QueryableExtensions.PatronBusqueda(f.Paciente) is { } patron)
        {
            // La cédula se guarda sin guiones
            var digitos = new string(f.Paciente!.Where(char.IsDigit).ToArray());
            var patronCedula = digitos.Length > 0 ? $"%{digitos}%" : patron;
            query = query.Where(c =>
                (c.Persona.Identificacion != null
                    && (EF.Functions.Like(c.Persona.Identificacion, patron) || EF.Functions.Like(c.Persona.Identificacion, patronCedula)))
                || EF.Functions.Like((c.Persona.Nombre ?? "") + " " + (c.Persona.Apellido ?? ""), patron)
                || EF.Functions.Like((c.Persona.Apellido ?? "") + " " + (c.Persona.Nombre ?? ""), patron));
        }

        return query;
    }

    /// <summary>
    /// La ambulancia del evento: la primera unidad de nivel ambulancia (principal antes que apoyo). Se
    /// repite la condición en cada campo porque EF no traduce una variable intermedia dentro de Select.
    /// </summary>
    public static readonly System.Linq.Expressions.Expression<Func<EventoCiudadanoInfo, AtencionListItemViewModel>> Proyeccion = c =>
        new AtencionListItemViewModel(
            c.EventoId,
            c.Id,
            c.Evento!.FechaHoraReporteUtc,
            c.Evento.Estado,
            ((c.Persona.Nombre ?? "") + " " + (c.Persona.Apellido ?? "")).Trim(),
            c.Persona.Identificacion,
            c.Persona.Sexo,
            c.Persona.Edad,
            c.Rol,
            c.Atencion!.TipoAtencion,
            c.Atencion.Causa,
            c.Atencion.FueTrasladado,
            c.Atencion.HospitalId,
            c.Atencion.Hospital != null ? c.Atencion.Hospital.Nombre : null,
            c.Atencion.MotivoNoTraslado,
            c.Atencion.DiagnosticoPresuntivo,
            c.Evento.Unidades.Where(u => u.NivelDenominacion!.EsAmbulancia).OrderBy(u => u.Rol).Select(u => (int?)u.UnidadId).FirstOrDefault(),
            c.Evento.Unidades.Where(u => u.NivelDenominacion!.EsAmbulancia).OrderBy(u => u.Rol)
                .Select(u => u.Unidad!.Ficha + " · " + u.Denominacion!.Nombre).FirstOrDefault(),
            c.Atencion.Medico != null ? c.Atencion.Medico.Apellido + " " + c.Atencion.Medico.Nombre : null,
            c.Evento.Municipio!.Nombre,
            c.Evento.Municipio.Provincia!.Nombre,
            c.Evento.Unidades.Where(u => u.NivelDenominacion!.EsAmbulancia).OrderBy(u => u.Rol).Select(u => u.SolicitadoUtc).FirstOrDefault(),
            c.Evento.Unidades.Where(u => u.NivelDenominacion!.EsAmbulancia).OrderBy(u => u.Rol).Select(u => u.LlegadaUtc).FirstOrDefault(),
            c.Atencion.SignosVitales.Count);
}
