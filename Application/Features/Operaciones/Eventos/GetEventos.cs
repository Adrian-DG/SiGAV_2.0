using Application.Common;
using Application.Common.Models;
using Application.Contracts;
using Application.Contracts.Authentication;
using Domain.Entities.Operaciones;
using Application.Exceptions;
using Domain.Enums;
using Domain.ValueObjects;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Operaciones.Eventos;

// Query: listado paginado, más recientes primero. Las fechas son días operativos de RD.
// En la app solo aparecen los eventos en que participa su unidad y nunca los anulados.
// Agente, unidad y denominación: eventos en que participan con cualquier rol. Ciudadano: cédula,
// nombre, apellido o teléfono de una persona del evento, o la placa de uno de sus vehículos.
// SolicitandoApoyo: solo los sin completar con un pedido de apoyo (ambulancia o grúa) sin designar.
public record GetEventosQuery(
    EstadoEventoEnum? Estado = null,
    DateOnly? Desde = null,
    DateOnly? Hasta = null,
    bool IncluirAnulados = false,
    int? AgenteId = null,
    int? UnidadId = null,
    int? DenominacionId = null,
    int? TramoId = null,
    string? Ciudadano = null,
    bool SolicitandoApoyo = false,
    PrioridadEventoEnum? Prioridad = null,
    int Page = 1,
    int Size = 20) : IRequest<PagedResult<EventoListItemViewModel>>, IPagedQuery;

public class GetEventosQueryValidator : PagedQueryValidator<GetEventosQuery>
{
    public const int CiudadanoMaxLength = 100;

    public GetEventosQueryValidator()
    {
        RuleFor(x => x.Estado).IsInEnum().When(x => x.Estado.HasValue).WithMessage("El estado no es válido.");
        RuleFor(x => x.Prioridad).IsInEnum().When(x => x.Prioridad.HasValue).WithMessage("La prioridad no es válida.");
        RuleFor(x => x.Desde)
            .Must((q, desde) => desde is null || q.Hasta is null || desde <= q.Hasta)
            .WithMessage("La fecha inicial no puede ser posterior a la final.");
        RuleFor(x => x.Ciudadano)
            .MaximumLength(CiudadanoMaxLength)
            .WithMessage($"La búsqueda del ciudadano no puede exceder {CiudadanoMaxLength} caracteres.");
    }
}

public class GetEventosQueryHandler(IReadDbContext db, ICurrentUserService currentUser)
    : IRequestHandler<GetEventosQuery, PagedResult<EventoListItemViewModel>>
{
    public async Task<PagedResult<EventoListItemViewModel>> Handle(GetEventosQuery request, CancellationToken cancellationToken)
    {
        var unidadId = EventoAcceso.UnidadDeAlcance(currentUser);
        // Los anulados solo los ve front desk, y solo si los pide
        var incluirAnulados = unidadId is null && request.IncluirAnulados;

        var query = db.Eventos;
        if (!incluirAnulados) query = query.Where(e => e.IsActive);
        if (request.Estado is { } estado) query = query.Where(e => e.Estado == estado);
        if (request.Prioridad is { } prioridad) query = query.Where(e => e.Prioridad == prioridad);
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
        if (unidadId is { } id) query = query.Where(e => e.Unidades.Any(u => u.UnidadId == id));
        if (request.AgenteId is { } agenteId) query = query.Where(e => e.Unidades.Any(u => u.AgenteId == agenteId));
        if (request.UnidadId is { } filtroUnidadId) query = query.Where(e => e.Unidades.Any(u => u.UnidadId == filtroUnidadId));
        if (request.DenominacionId is { } denominacionId) query = query.Where(e => e.Unidades.Any(u => u.DenominacionId == denominacionId));
        if (request.TramoId is { } tramoId) query = query.Where(e => e.TramoId == tramoId);
        if (request.SolicitandoApoyo)
            query = query.Where(e => e.SolicitudesApoyo.Any(s => s.AtendidaUtc == null));
        if (QueryableExtensions.PatronBusqueda(request.Ciudadano) is { } patron)
        {
            // La cédula se guarda sin guiones: "001-2345678-9" también debe encontrarla
            var patronCedula = QueryableExtensions.PatronBusqueda(SoloDigitosSiEsCedula(request.Ciudadano!))!;
            query = query.Where(e =>
                e.Ciudadanos.Any(c =>
                    (c.Persona.Identificacion != null
                        && (EF.Functions.Like(c.Persona.Identificacion, patron) || EF.Functions.Like(c.Persona.Identificacion, patronCedula)))
                    || (c.Persona.Telefono != null && EF.Functions.Like(c.Persona.Telefono, patron))
                    || EF.Functions.Like((c.Persona.Nombre ?? "") + " " + (c.Persona.Apellido ?? ""), patron)
                    || EF.Functions.Like((c.Persona.Apellido ?? "") + " " + (c.Persona.Nombre ?? ""), patron))
                || e.Vehiculos.Any(v => v.Datos.Placa != null && EF.Functions.Like(v.Datos.Placa, patron)));
        }

        var pagina = await query
            .OrderByDescending(e => e.FechaHoraReporteUtc)
            .ThenByDescending(e => e.Id)
            .Select(e => new FilaEvento(
                e.Id,
                e.Estado,
                e.Direccion,
                e.FechaHoraReporteUtc,
                e.Tipos.Select(t => new TipoFila(t.TipoEvento!.Nombre, t.TipoEvento.Categoria)).ToList(),
                e.Tramo != null ? e.Tramo.Nombre : null,
                e.Unidades
                    .Where(u => u.Rol == RolUnidadEventoEnum.Principal)
                    .Select(u => new PrincipalFila(
                        u.UnidadId,
                        u.AgenteId,
                        u.Unidad!.Ficha,
                        u.Denominacion!.Nombre,
                        u.Agente!.Institucion == InstitucionEnum.ARD ? u.Agente.Rango!.NombreArmada : u.Agente.Rango!.Nombre,
                        u.Agente.Nombre,
                        u.Agente.Apellido,
                        u.RecibidoUtc == null ? u.AvisadaUtc : null,
                        u.EnCaminoUtc))
                    .FirstOrDefault(),
                // Principal: el primer conductor (en un choque, el del primer vehículo); si no hay, la primera persona
                e.Ciudadanos
                    .OrderBy(c => c.Rol == RolCiudadanoEnum.Conductor ? 0 : 1)
                    .ThenBy(c => c.EventoVehiculoId ?? int.MaxValue)
                    .ThenBy(c => c.Id)
                    .Select(c => c.Persona)
                    .FirstOrDefault(),
                e.Vehiculos.OrderBy(v => v.Id).Select(v => v.Datos).FirstOrDefault(),
                e.Ciudadanos.Count(),
                e.Vehiculos.Count(),
                e.SolicitudesApoyo.Where(s => s.AtendidaUtc == null).Select(s => s.Tipo).ToList(),
                e.Prioridad))
            .ToPagedResultAsync(request.Page, request.Size, cancellationToken);

        var catalogo = await CatalogoVehiculo.CargarAsync(db, pagina.Items.Select(f => f.Vehiculo), cancellationToken);

        var items = pagina.Items.Select(f => new EventoListItemViewModel(
                f.Id,
                f.Estado,
                f.Tipos.Select(t => t.Nombre).Distinct().OrderBy(n => n).ToList(),
                f.Tipos.Select(t => t.Categoria).Distinct().Order().ToList(),
                NombrePersona(f.Persona),
                f.Vehiculo is null ? null : catalogo.Describir(0, f.Vehiculo, []).Descripcion,
                f.Direccion,
                f.FechaHoraReporteUtc,
                f.Principal?.Ficha ?? string.Empty,
                f.Principal?.Denominacion ?? string.Empty,
                f.Principal is { } p ? $"{p.AgenteRango} {p.AgenteNombre} {p.AgenteApellido}".Trim() : null,
                f.Tramo,
                f.TotalPersonas,
                f.TotalVehiculos,
                f.Principal?.UnidadId,
                f.Principal?.AgenteId,
                f.Estado != EstadoEventoEnum.Completado && f.ApoyosPendientes.Count > 0,
                f.Estado != EstadoEventoEnum.Completado ? f.ApoyosPendientes.Distinct().Order().ToList() : [],
                f.Prioridad,
                f.Estado != EstadoEventoEnum.Completado ? f.Principal?.SinAcuseDesde : null,
                f.Estado == EstadoEventoEnum.Pendiente ? f.Principal?.EnCaminoUtc : null))
            .ToList();

        return new PagedResult<EventoListItemViewModel>(items, pagina.Page, pagina.Size, pagina.TotalCount);
    }

    private static string? NombrePersona(DatosPersona? persona)
    {
        if (persona is null) return null;
        var nombre = $"{persona.Nombre} {persona.Apellido}".Trim();
        return nombre.Length > 0 ? nombre : persona.Identificacion ?? "Persona no identificada";
    }

    /// <summary>"001-2345678-9" → "00123456789"; cualquier otro texto queda igual.</summary>
    private static string SoloDigitosSiEsCedula(string termino)
    {
        var limpio = termino.Trim();
        return limpio.Any(char.IsDigit) && limpio.All(c => char.IsDigit(c) || c is '-' or ' ')
            ? new string(limpio.Where(char.IsDigit).ToArray())
            : limpio;
    }

    private sealed record TipoFila(string Nombre, CategoriaEventoEnum Categoria);
    private sealed record PrincipalFila(
        int UnidadId,
        int AgenteId,
        string Ficha,
        string Denominacion,
        string? AgenteRango,
        string AgenteNombre,
        string AgenteApellido,
        DateTime? SinAcuseDesde,
        DateTime? EnCaminoUtc);
    private sealed record FilaEvento(
        int Id,
        EstadoEventoEnum Estado,
        string? Direccion,
        DateTime FechaHoraReporteUtc,
        List<TipoFila> Tipos,
        string? Tramo,
        PrincipalFila? Principal,
        DatosPersona? Persona,
        DatosVehiculo? Vehiculo,
        int TotalPersonas,
        int TotalVehiculos,
        List<TipoApoyoEnum> ApoyosPendientes,
        PrioridadEventoEnum Prioridad);
}

// Query: detalle. Para la app, un evento de otra unidad responde 404 (no se revela que existe).
public record GetEventoQuery(int EventoId) : IRequest<EventoDetalleViewModel>;

public class GetEventoQueryHandler(IReadDbContext db, ICurrentUserService currentUser)
    : IRequestHandler<GetEventoQuery, EventoDetalleViewModel>
{
    public async Task<EventoDetalleViewModel> Handle(GetEventoQuery request, CancellationToken cancellationToken)
    {
        var query = db.Eventos.Where(e => e.Id == request.EventoId);
        if (EventoAcceso.UnidadDeAlcance(currentUser) is { } unidadId)
            query = query.Where(e => e.Unidades.Any(u => u.UnidadId == unidadId));

        var evento = await query
            .Include(e => e.Municipio!).ThenInclude(m => m.Provincia)
            .Include(e => e.Tramo)
            .Include(e => e.TipoCierre)
            .Include(e => e.Tipos).ThenInclude(t => t.TipoEvento)
            .Include(e => e.Unidades).ThenInclude(u => u.Unidad)
            .Include(e => e.Unidades).ThenInclude(u => u.Denominacion)
            .Include(e => e.Unidades).ThenInclude(u => u.NivelDenominacion)
            .Include(e => e.Unidades).ThenInclude(u => u.Agente!).ThenInclude(a => a.Rango)
            .Include(e => e.Vehiculos).ThenInclude(v => v.Tipos)
            .Include(e => e.Ciudadanos).ThenInclude(c => c.Tipos)
            .Include(e => e.Evidencias)
            .Include(e => e.SolicitudesApoyo)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("El evento", request.EventoId);

        var catalogo = await CatalogoVehiculo.CargarAsync(db, evento.Vehiculos.Select(v => v.Datos), cancellationToken);
        var nacionalidadIds = evento.Ciudadanos.Select(c => c.Persona.NacionalidadId).OfType<int>().Distinct().ToList();
        var nacionalidades = nacionalidadIds.Count == 0
            ? []
            : await db.Nacionalidades
                .Where(n => nacionalidadIds.Contains(n.Id))
                .ToDictionaryAsync(n => n.Id, n => n.Nombre, cancellationToken);

        // Datos clínicos: la app (su unidad participa) o el front desk con permiso prehospitalario
        var verAtencion = !EventoAcceso.EsWeb(currentUser) || currentUser.Permisos.Contains(Permisos.PrehospitalariaVer);
        var atenciones = verAtencion
            ? evento.Ciudadanos.Select(c => c.Atencion).OfType<AtencionPrehospitalaria>().ToList()
            : [];
        var hospitalIds = atenciones.Select(a => a.HospitalId).OfType<int>().Distinct().ToList();
        var hospitales = hospitalIds.Count == 0
            ? new Dictionary<int, string>()
            : await db.Hospitales
                .Where(h => hospitalIds.Contains(h.Id))
                .ToDictionaryAsync(h => h.Id, h => h.Nombre, cancellationToken);
        var personalIds = atenciones
            .SelectMany(a => new[] { a.MedicoAgenteId, a.ReguladorAgenteId })
            .OfType<int>().Distinct().ToList();
        var personal = personalIds.Count == 0
            ? new Dictionary<int, string>()
            : await db.Agentes
                .Where(a => personalIds.Contains(a.Id))
                .ToDictionaryAsync(a => a.Id, a => a.Nombre + " " + a.Apellido, cancellationToken);

        var serviciosGrua = await db.ServiciosGrua
            .Where(s => s.EventoId == evento.Id)
            .OrderBy(s => s.RegistradoUtc)
            .Select(s => new ServicioGruaViewModel(
                s.Id, s.UnidadId, db.Unidades.Where(u => u.Id == s.UnidadId).Select(u => u.Ficha).FirstOrDefault() ?? string.Empty,
                s.Placa, s.Vehiculo, s.Destino, s.Comentario, s.RegistradoUtc))
            .ToListAsync(cancellationToken);

        var solicitanteIds = evento.SolicitudesApoyo.Select(s => s.AgenteId).Distinct().ToList();
        var solicitantes = solicitanteIds.Count == 0
            ? new Dictionary<int, string>()
            : await db.Agentes
                .Where(a => solicitanteIds.Contains(a.Id))
                .ToDictionaryAsync(a => a.Id, a => a.Nombre + " " + a.Apellido, cancellationToken);

        return new EventoDetalleViewModel(
            evento.Id,
            evento.RequestId,
            evento.Estado,
            evento.CanalReporte,
            evento.TipoCierreId,
            evento.TipoCierre?.Nombre,
            evento.IsActive,
            evento.Ubicacion.Latitud,
            evento.Ubicacion.Longitud,
            evento.Direccion,
            evento.MunicipioId,
            evento.Municipio?.Nombre ?? string.Empty,
            evento.Municipio?.Provincia?.Nombre ?? string.Empty,
            evento.TramoId,
            evento.Tramo?.Nombre,
            evento.Comentario,
            evento.FechaHoraReporteUtc,
            evento.FechaHoraLlegadaUtc,
            evento.FechaHoraCompletadoUtc,
            evento.Tipos
                .DistinctBy(t => t.TipoEventoId)
                .Select(t => new EventoTipoViewModel(t.TipoEventoId, t.TipoEvento?.Nombre ?? string.Empty, t.TipoEvento?.Categoria ?? default))
                .OrderBy(t => t.Nombre)
                .ToList(),
            evento.Unidades
                .OrderBy(u => u.Rol)
                .Select(u => new EventoUnidadViewModel(
                    u.UnidadId,
                    u.Unidad?.Ficha ?? string.Empty,
                    u.DenominacionId,
                    u.Denominacion?.Nombre ?? string.Empty,
                    u.NivelDenominacion?.Nombre ?? string.Empty,
                    u.Rol,
                    u.AgenteId,
                    u.Agente is { } a ? $"{a.GetRango}, {a.NombreCompleto}, {a.SiglasInstitucion}" : string.Empty,
                    u.SolicitadoUtc,
                    u.LlegadaUtc,
                    u.RetiradaUtc,
                    u.AvisadaUtc,
                    u.RecibidoUtc,
                    u.EnCaminoUtc))
                .ToList(),
            evento.Vehiculos
                .OrderBy(v => v.Id)
                .Select(v => catalogo.Describir(v.Id, v.Datos, v.Tipos.Select(t => t.TipoEventoId).Order().ToList()))
                .ToList(),
            evento.Ciudadanos
                .OrderBy(c => c.Id)
                .Select(c => new EventoCiudadanoViewModel(
                    c.Id,
                    c.Rol,
                    c.Persona.Identificacion,
                    c.Persona.Nombre,
                    c.Persona.Apellido,
                    c.Persona.Sexo,
                    c.Persona.Telefono,
                    c.Persona.NacionalidadId is { } n ? nacionalidades.GetValueOrDefault(n) : null,
                    c.EventoVehiculoId,
                    c.Tipos.Select(t => t.TipoEventoId).Order().ToList(),
                    c.Persona.Edad,
                    verAtencion && c.Atencion is { } atencion
                        ? AtencionPrehospitalariaViewModel.Desde(atencion, hospitales, personal)
                        : null,
                    c.Persona.NacionalidadId))
                .ToList(),
            evento.Evidencias
                .OrderBy(e => e.Id)
                .Select(e => new EventoEvidenciaViewModel(e.Id, e.Tipo, e.ContentType, e.TamanoBytes, e.EventoCiudadanoId, e.EventoVehiculoId, e.RegistradaUtc))
                .ToList(),
            evento.CreatedAt,
            evento.SolicitudesApoyo
                .OrderBy(s => s.SolicitadaUtc)
                .Select(s => new SolicitudApoyoViewModel(
                    s.Id,
                    s.Tipo,
                    s.SolicitadaUtc,
                    s.UnidadId,
                    evento.Unidades.FirstOrDefault(u => u.UnidadId == s.UnidadId)?.Unidad?.Ficha ?? string.Empty,
                    s.AgenteId,
                    solicitantes.GetValueOrDefault(s.AgenteId) ?? string.Empty,
                    s.CantidadPacientes,
                    s.Comentario,
                    s.AtendidaUtc))
                .ToList(),
            evento.Prioridad,
            evento.PrioridadManual,
            serviciosGrua);
    }
}
