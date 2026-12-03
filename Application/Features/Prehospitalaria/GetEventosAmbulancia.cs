using Application.Common;
using Application.Common.Models;
using Application.Contracts;
using Domain.Enums;
using FluentValidation;
using MediatR;

namespace Application.Features.Prehospitalaria;

/// <summary>
/// Un evento en el que se pidió una ambulancia, en la vista de Prehospitalaria (sea o no un accidente: un
/// ciudadano puede necesitar asistencia médica en cualquier evento). El call center (R5) lo ve en el
/// listado general de eventos. <see cref="SolicitandoApoyo"/>: la unidad en campo pidió la ambulancia
/// y aún no se designa (no es un estado del evento). <see cref="AmbulanciaSolicitadaUtc"/>: cuándo se
/// pidió por primera vez (null si se designó sin pedido). <see cref="Ambulancias"/>: las unidades de
/// nivel ambulancia del evento (ficha · denominación). <see cref="Atenciones"/>: personas con atención
/// prehospitalaria registrada.
/// </summary>
public record EventoAmbulanciaListItemViewModel(
    int EventoId,
    EstadoEventoEnum Estado,
    bool SolicitandoApoyo,
    DateTime FechaHoraReporte,
    IReadOnlyList<string> Tipos,
    IReadOnlyList<CategoriaEventoEnum> Categorias,
    string? Direccion,
    string Municipio,
    string Provincia,
    string UnidadFicha,
    string UnidadDenominacion,
    int? CantidadPacientes,
    string? Comentario,
    int TotalPersonas,
    int Atenciones,
    DateTime? AmbulanciaSolicitadaUtc,
    IReadOnlyList<string> Ambulancias);

/// <summary>
/// Eventos no anulados en los que se pidió una ambulancia (pedido de la unidad en campo) o participa una
/// unidad de nivel ambulancia. Primero los que esperan que se designe la ambulancia; luego, los más
/// recientes. Fechas: días operativos de RD (por fecha de reporte). Filtro: Todos, SinCompletar
/// (pendientes y en curso) o SolicitandoApoyo (pedido sin designar).
/// </summary>
public record GetEventosAmbulanciaQuery(
    DateOnly? Desde = null,
    DateOnly? Hasta = null,
    FiltroEventosAmbulanciaEnum Filtro = FiltroEventosAmbulanciaEnum.SinCompletar,
    int Page = 1,
    int Size = 20) : IRequest<PagedResult<EventoAmbulanciaListItemViewModel>>, IPagedQuery;

public enum FiltroEventosAmbulanciaEnum
{
    Todos = 1,
    SinCompletar = 2,
    SolicitandoApoyo = 3
}

public class GetEventosAmbulanciaQueryValidator : PagedQueryValidator<GetEventosAmbulanciaQuery>
{
    public GetEventosAmbulanciaQueryValidator()
    {
        RuleFor(x => x.Filtro).IsInEnum().WithMessage("El filtro no es válido.");
        RuleFor(x => x.Desde)
            .Must((q, desde) => desde is null || q.Hasta is null || desde <= q.Hasta)
            .WithMessage("La fecha inicial no puede ser posterior a la final.");
    }
}

public class GetEventosAmbulanciaQueryHandler(IReadDbContext db)
    : IRequestHandler<GetEventosAmbulanciaQuery, PagedResult<EventoAmbulanciaListItemViewModel>>
{
    public async Task<PagedResult<EventoAmbulanciaListItemViewModel>> Handle(GetEventosAmbulanciaQuery request, CancellationToken cancellationToken)
    {
        var query = db.Eventos.Where(e =>
            e.IsActive
            && (e.SolicitudesApoyo.Any(s => s.Tipo == TipoApoyoEnum.Ambulancia) || e.Unidades.Any(u => u.NivelDenominacion!.EsAmbulancia)));

        query = request.Filtro switch
        {
            FiltroEventosAmbulanciaEnum.SinCompletar => query.Where(e => e.Estado != EstadoEventoEnum.Completado),
            FiltroEventosAmbulanciaEnum.SolicitandoApoyo => query.Where(e =>
                e.Estado != EstadoEventoEnum.Completado && e.SolicitudesApoyo.Any(s => s.Tipo == TipoApoyoEnum.Ambulancia && s.AtendidaUtc == null)),
            _ => query,
        };
        if (request.Desde is { } desde)
        {
            var desdeUtc = ZonaHorariaOperativa.InicioDelDiaUtc(desde);
            query = query.Where(e => e.FechaHoraReporteUtc >= desdeUtc);
        }
        if (request.Hasta is { } hasta)
        {
            var hastaExclusivoUtc = ZonaHorariaOperativa.InicioDelDiaUtc(hasta.AddDays(1));
            query = query.Where(e => e.FechaHoraReporteUtc < hastaExclusivoUtc);
        }

        var pagina = await query
            .OrderByDescending(e => e.Estado != EstadoEventoEnum.Completado && e.SolicitudesApoyo.Any(s => s.Tipo == TipoApoyoEnum.Ambulancia && s.AtendidaUtc == null))
            .ThenByDescending(e => e.FechaHoraReporteUtc)
            .ThenByDescending(e => e.Id)
            .Select(e => new Fila(
                e.Id,
                e.Estado,
                e.SolicitudesApoyo.Any(s => s.Tipo == TipoApoyoEnum.Ambulancia && s.AtendidaUtc == null),
                e.FechaHoraReporteUtc,
                e.Tipos.Select(t => new TipoFila(t.TipoEvento!.Nombre, t.TipoEvento.Categoria)).ToList(),
                e.Direccion,
                e.Municipio!.Nombre,
                e.Municipio.Provincia!.Nombre,
                e.Unidades.Where(u => u.Rol == RolUnidadEventoEnum.Principal).Select(u => u.Unidad!.Ficha).FirstOrDefault(),
                e.Unidades.Where(u => u.Rol == RolUnidadEventoEnum.Principal).Select(u => u.Denominacion!.Nombre).FirstOrDefault(),
                // El pedido más reciente describe la situación actual (pacientes y comentario)
                e.SolicitudesApoyo.Where(s => s.Tipo == TipoApoyoEnum.Ambulancia).OrderByDescending(s => s.SolicitadaUtc).Select(s => s.CantidadPacientes).FirstOrDefault(),
                e.SolicitudesApoyo.Where(s => s.Tipo == TipoApoyoEnum.Ambulancia).OrderByDescending(s => s.SolicitadaUtc).Select(s => s.Comentario).FirstOrDefault(),
                e.Ciudadanos.Count(),
                e.Ciudadanos.Count(c => c.Atencion != null),
                e.SolicitudesApoyo.Where(s => s.Tipo == TipoApoyoEnum.Ambulancia).OrderBy(s => s.SolicitadaUtc).Select(s => (DateTime?)s.SolicitadaUtc).FirstOrDefault(),
                e.Unidades.Where(u => u.NivelDenominacion!.EsAmbulancia).OrderBy(u => u.Rol)
                    .Select(u => u.Unidad!.Ficha + " · " + u.Denominacion!.Nombre).ToList()))
            .ToPagedResultAsync(request.Page, request.Size, cancellationToken);

        var items = pagina.Items.Select(f => new EventoAmbulanciaListItemViewModel(
                f.EventoId,
                f.Estado,
                f.SolicitandoApoyo && f.Estado != EstadoEventoEnum.Completado,
                f.FechaHoraReporteUtc,
                f.Tipos.Select(t => t.Nombre).Distinct().Order().ToList(),
                f.Tipos.Select(t => t.Categoria).Distinct().Order().ToList(),
                f.Direccion,
                f.Municipio,
                f.Provincia,
                f.UnidadFicha ?? string.Empty,
                f.UnidadDenominacion ?? string.Empty,
                f.CantidadPacientes,
                f.Comentario,
                f.TotalPersonas,
                f.Atenciones,
                f.AmbulanciaSolicitadaUtc,
                f.Ambulancias.Distinct().ToList()))
            .ToList();

        return new PagedResult<EventoAmbulanciaListItemViewModel>(items, pagina.Page, pagina.Size, pagina.TotalCount);
    }

    private sealed record TipoFila(string Nombre, CategoriaEventoEnum Categoria);
    private sealed record Fila(
        int EventoId,
        EstadoEventoEnum Estado,
        bool SolicitandoApoyo,
        DateTime FechaHoraReporteUtc,
        List<TipoFila> Tipos,
        string? Direccion,
        string Municipio,
        string Provincia,
        string? UnidadFicha,
        string? UnidadDenominacion,
        int? CantidadPacientes,
        string? Comentario,
        int TotalPersonas,
        int Atenciones,
        DateTime? AmbulanciaSolicitadaUtc,
        List<string> Ambulancias);
}
