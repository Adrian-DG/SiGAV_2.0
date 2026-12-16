using Application.Contracts;
using Application.Exceptions;
using Application.Features.Estadisticas;
using Domain.Entities.Operaciones;
using Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Application.Features.Operaciones.Eventos;

/// <summary>
/// Metas de los apoyos (minutos), para colorear la línea de tiempo: desde el pedido de la unidad en
/// campo hasta que se designa la unidad de apoyo, y hasta que llega. Se configuran en "Estadisticas:MetasApoyo".
/// </summary>
public sealed class MetasApoyoOptions
{
    public const string SectionName = "Estadisticas:MetasApoyo";

    public int AmbulanciaDesignacionMinutos { get; set; } = 5;
    public int AmbulanciaLlegadaMinutos { get; set; } = 20;
    public int GruaDesignacionMinutos { get; set; } = 10;
    public int GruaLlegadaMinutos { get; set; } = 45;

    public int DesignacionPara(TipoApoyoEnum tipo) => tipo == TipoApoyoEnum.Grua ? GruaDesignacionMinutos : AmbulanciaDesignacionMinutos;
    public int LlegadaPara(TipoApoyoEnum tipo) => tipo == TipoApoyoEnum.Grua ? GruaLlegadaMinutos : AmbulanciaLlegadaMinutos;
}

/// <summary>Cómo quedó un tiempo frente a su meta.</summary>
public enum EstadoTiempoEnum
{
    /// <summary>Sin meta: solo informativo (p. ej. la duración total).</summary>
    SinMeta = 0,
    Dentro = 1,
    Fuera = 2,
    /// <summary>Aún no ocurre y ya está dentro del plazo.</summary>
    EnEspera = 3,
    /// <summary>Aún no ocurre y ya se pasó de la meta.</summary>
    Vencido = 4
}

/// <summary>
/// Un tiempo del evento. <see cref="HastaUtc"/> null = aún no ocurre: <see cref="Minutos"/> es lo que
/// lleva hasta <see cref="LineaTiempoEventoViewModel.CalculadoUtc"/>.
/// </summary>
public record IndicadorTiempoViewModel(
    string Clave,
    string Titulo,
    DateTime DesdeUtc,
    DateTime? HastaUtc,
    double Minutos,
    int? MetaMinutos,
    EstadoTiempoEnum Estado);

/// <summary>
/// Un momento del evento, en orden. <see cref="Tipo"/>: reportado, registrado, llegada, apoyoSolicitado,
/// apoyoDesignado, apoyoLlegada, apoyoRetirado, evidencia, completado y, del historial, enEspera, reanudado,
/// reasignado, traspasado, prioridad, servicioGrua, correccion y anulado.
/// <see cref="Aproximado"/>: la hora no se registró como tal y se toma de otra (p. ej. la asignación =
/// cuando se guardó). <see cref="Menor"/>: detalle que la vista puede plegar (evidencias).
/// <see cref="MinutosDesdeAnterior"/>: desde el momento anterior que no es menor.
/// </summary>
public record HitoEventoViewModel(
    string Tipo,
    DateTime FechaUtc,
    string Titulo,
    string? Detalle,
    string? UnidadFicha,
    TipoApoyoEnum? TipoApoyo,
    bool Aproximado,
    bool Menor,
    double? MinutosDesdeAnterior);

public record LineaTiempoEventoViewModel(
    int EventoId,
    EstadoEventoEnum Estado,
    bool IsActive,
    CanalReporteEnum CanalReporte,
    DateTime CalculadoUtc,
    IReadOnlyList<IndicadorTiempoViewModel> Indicadores,
    IReadOnlyList<HitoEventoViewModel> Hitos);

/// <summary>
/// Línea de tiempo del evento: sus momentos (reporte, llegada, apoyos, cierre) y los tiempos entre
/// ellos frente a las metas. Se arma con las horas que guarda el evento más lo que solo guarda su
/// historial: esperas de apoyo, reasignaciones, prioridad, grúa, correcciones y anulación. Solo front desk.
/// </summary>
public record GetLineaTiempoEventoQuery(int EventoId) : IRequest<LineaTiempoEventoViewModel>;

public class GetLineaTiempoEventoQueryHandler(
    IReadDbContext db,
    TimeProvider timeProvider,
    IOptions<MetasLlegadaOptions> metasLlegada,
    IOptions<MetasApoyoOptions> metasApoyo) : IRequestHandler<GetLineaTiempoEventoQuery, LineaTiempoEventoViewModel>
{
    public async Task<LineaTiempoEventoViewModel> Handle(GetLineaTiempoEventoQuery request, CancellationToken cancellationToken)
    {
        var evento = await db.Eventos
            .Where(e => e.Id == request.EventoId)
            .Include(e => e.TipoCierre)
            .Include(e => e.Tipos).ThenInclude(t => t.TipoEvento)
            .Include(e => e.Unidades).ThenInclude(u => u.Unidad)
            .Include(e => e.Unidades).ThenInclude(u => u.NivelDenominacion)
            .Include(e => e.Evidencias)
            .Include(e => e.SolicitudesApoyo)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("El evento", request.EventoId);

        // Lo que solo guarda el historial: esperas, reasignaciones, prioridad, grúa, correcciones y anulación
        var acciones = LineaTiempoEvento.AccionesDelHistorial;
        var lineas = await db.EventosHistorial
            .Where(h => h.EventoId == evento.Id && acciones.Contains(h.Accion))
            .OrderBy(h => h.FechaUtc).ThenBy(h => h.Id)
            .ToListAsync(cancellationToken);
        var nombres = await HistorialEvento.NombresAsync(db, lineas, cancellationToken);
        var historial = lineas.Select(h => HistorialEvento.Describir(h, nombres)).ToList();

        return LineaTiempoEvento.Armar(evento, timeProvider.GetUtcNow().UtcDateTime, metasLlegada.Value, metasApoyo.Value, historial);
    }
}

/// <summary>Arma la línea de tiempo a partir del evento cargado (sin base de datos, para poder probarlo).</summary>
public static class LineaTiempoEvento
{
    /// <summary>Acciones del historial que se suman a la línea de tiempo (las demás ya salen de las horas del evento).</summary>
    public static readonly AccionHistorialEventoEnum[] AccionesDelHistorial =
    [
        AccionHistorialEventoEnum.EstadoCambiado, AccionHistorialEventoEnum.PrioridadCambiada, AccionHistorialEventoEnum.Reasignado,
        AccionHistorialEventoEnum.Traspasado, AccionHistorialEventoEnum.ServicioGrua, AccionHistorialEventoEnum.Correccion,
        AccionHistorialEventoEnum.Anulado, AccionHistorialEventoEnum.Recibido, AccionHistorialEventoEnum.EnCamino
    ];

    public static LineaTiempoEventoViewModel Armar(
        Evento evento, DateTime ahoraUtc, MetasLlegadaOptions metasLlegada, MetasApoyoOptions metasApoyo,
        IReadOnlyList<HistorialEventoViewModel>? historial = null)
    {
        var principal = evento.Unidades.FirstOrDefault(u => u.Rol == RolUnidadEventoEnum.Principal);
        var despachado = TiemposRespuesta.EsDespachado(evento.CanalReporte);
        var abierto = evento.IsActive && evento.Estado != EstadoEventoEnum.Completado;
        var hitos = new List<HitoEventoViewModel>();

        // Tras un traspaso o una reasignación la unidad que entregó queda como apoyo retirado (a la hora del cambio) y la
        // que recibió pasa a principal (conserva su designación y su llegada como apoyo): se leen por esas horas, no por
        // el rol actual, para no presentar a la que entregó como un apoyo ni perder la llegada de la ambulancia.
        var cambiosDeUnidad = (historial ?? [])
            .Where(h => h.Accion is AccionHistorialEventoEnum.Traspasado or AccionHistorialEventoEnum.Reasignado)
            .Select(h => h.FechaUtc)
            .ToList();
        bool FuePrincipal(EventoUnidadInfo u) =>
            u.Rol != RolUnidadEventoEnum.Principal && u.SolicitadoUtc is null && u.RetiradaUtc is { } r
            && cambiosDeUnidad.Any(c => (c - r).Duration() <= TimeSpan.FromSeconds(1));
        bool EsApoyo(EventoUnidadInfo u) =>
            !FuePrincipal(u) && (u.Rol != RolUnidadEventoEnum.Principal || u.SolicitadoUtc is not null);
        var anteriores = evento.Unidades.Where(FuePrincipal).OrderBy(u => u.RetiradaUtc).ToList();
        // La primera en tenerlo: a la que se asignó y la primera en llegar al lugar
        var primera = anteriores.FirstOrDefault() ?? principal;
        // Igual que en las estadísticas: la primera llegada de una unidad que no fue un apoyo pedido
        var primeraLlegada = evento.Unidades.Where(u => u.SolicitadoUtc is null).Select(u => u.LlegadaUtc)
            .Append(evento.FechaHoraLlegadaUtc).Where(l => l is not null).Min();

        void Hito(string tipo, DateTime fecha, string titulo, string? detalle = null, string? ficha = null,
            TipoApoyoEnum? tipoApoyo = null, bool aproximado = false, bool menor = false)
            => hitos.Add(new HitoEventoViewModel(tipo, fecha, titulo, detalle, ficha, tipoApoyo, aproximado, menor, null));

        // ------------------------------------------------------------------ Momentos

        Hito("reportado", evento.FechaHoraReporteUtc, "Reportado", NombreCanal(evento.CanalReporte));

        // Del call center: se asignó al guardarlo. De campo: es cuando el evento llegó a la central
        // (el reporte rápido lo publica enseguida; el formulario completo, al enviarlo)
        if (despachado)
            Hito("registrado", evento.CreatedAt, "Asignado a la unidad", null, primera?.Unidad?.Ficha, aproximado: true);
        else if ((evento.CreatedAt - evento.FechaHoraReporteUtc).Duration() >= TimeSpan.FromMinutes(1))
            Hito("registrado", evento.CreatedAt, "Recibido en la central", "Enviado desde la app");

        if (despachado)
        {
            // La llegada del evento es de la principal o, si entregó el evento después, de la que lo tenía
            if (evento.FechaHoraLlegadaUtc is { } llegada)
            {
                var quien = anteriores.FirstOrDefault(u => u.LlegadaUtc == llegada) ?? principal;
                Hito("llegada", llegada, "Llegada de la unidad", null, quien?.Unidad?.Ficha);
            }
            // Una reasignada antes de que llegara la nueva: su llegada también fue un momento del evento
            foreach (var u in anteriores.Where(u => u.LlegadaUtc is not null && u.LlegadaUtc != evento.FechaHoraLlegadaUtc))
                Hito("llegada", u.LlegadaUtc!.Value, "Llegada de la unidad", null, u.Unidad?.Ficha);
        }

        foreach (var s in evento.SolicitudesApoyo.OrderBy(s => s.SolicitadaUtc))
        {
            var detalle = s.Tipo == TipoApoyoEnum.Ambulancia && s.CantidadPacientes is { } n
                ? $"{n} {(n == 1 ? "paciente" : "pacientes")}" + (string.IsNullOrWhiteSpace(s.Comentario) ? "" : $" · {s.Comentario}")
                : s.Comentario;
            var pide = evento.Unidades.FirstOrDefault(u => u.UnidadId == s.UnidadId)?.Unidad?.Ficha;
            Hito("apoyoSolicitado", s.SolicitadaUtc, $"{Titulo(s.Tipo)} solicitada", detalle, pide, s.Tipo);
        }

        foreach (var u in evento.Unidades.Where(EsApoyo))
        {
            var tipo = u.NivelDenominacion?.TipoApoyo;
            var nombre = tipo is { } t ? Titulo(t) : "Unidad de apoyo";
            var ficha = u.Unidad?.Ficha;
            if (u.SolicitadoUtc is { } designada) Hito("apoyoDesignado", designada, $"{nombre} designada", null, ficha, tipo);
            if (u.LlegadaUtc is { } llego) Hito("apoyoLlegada", llego, $"Llegada de {nombre.ToLowerInvariant()}", null, ficha, tipo);
            if (u.RetiradaUtc is { } retiro) Hito("apoyoRetirado", retiro, $"{nombre} se retiró", null, ficha, tipo);
        }

        foreach (var ev in evento.Evidencias)
            Hito("evidencia", ev.RegistradaUtc, NombreEvidencia(ev.Tipo), null, menor: true);

        // Del historial (eventos registrados antes de que existiera no lo tienen)
        foreach (var h in historial ?? [])
        {
            switch (h.Accion)
            {
                case AccionHistorialEventoEnum.EstadoCambiado when HistorialEvento.Cadena(h.Datos, "nuevo") == "enEsperaApoyo":
                    Hito("enEspera", h.FechaUtc, "En espera de apoyo", "La unidad da seguridad en el lugar", h.UnidadFicha);
                    break;
                case AccionHistorialEventoEnum.EstadoCambiado when HistorialEvento.Cadena(h.Datos, "anterior") == "enEsperaApoyo"
                                                                && HistorialEvento.Cadena(h.Datos, "nuevo") == "enCurso":
                    // Si fue por la llegada del apoyo, ese momento ya está: este es un detalle
                    Hito("reanudado", h.FechaUtc, "Atención reanudada", h.Motivo, h.UnidadFicha, menor: h.Motivo is null);
                    break;
                case AccionHistorialEventoEnum.Reasignado:
                case AccionHistorialEventoEnum.Traspasado:
                    Hito(h.Accion == AccionHistorialEventoEnum.Reasignado ? "reasignado" : "traspasado", h.FechaUtc, h.Titulo,
                        h.Motivo ?? h.Detalle, h.UnidadFicha);
                    break;
                case AccionHistorialEventoEnum.PrioridadCambiada:
                    Hito("prioridad", h.FechaUtc, h.Titulo, h.Motivo ?? h.Detalle, menor: h.Origen != OrigenCambioEnum.Web);
                    break;
                case AccionHistorialEventoEnum.ServicioGrua:
                    Hito("servicioGrua", h.FechaUtc, h.Titulo, h.Detalle, h.UnidadFicha, TipoApoyoEnum.Grua);
                    break;
                case AccionHistorialEventoEnum.Correccion:
                    Hito("correccion", h.FechaUtc, h.Titulo, h.Motivo, menor: true);
                    break;
                case AccionHistorialEventoEnum.Anulado:
                    Hito("anulado", h.FechaUtc, "Anulado", h.Motivo);
                    break;
                case AccionHistorialEventoEnum.Recibido:
                    // Detalle: separa el tiempo en enterarse del tiempo en llegar, sin cortar los tramos principales
                    Hito("recibido", h.FechaUtc, "Aviso visto por la unidad", h.Detalle, h.UnidadFicha, menor: true);
                    break;
                case AccionHistorialEventoEnum.EnCamino:
                    // Separa el tiempo en salir del tiempo de traslado
                    Hito("enCamino", h.FechaUtc, "Unidad en camino", h.Detalle, h.UnidadFicha, menor: true);
                    break;
            }
        }

        if (evento.FechaHoraCompletadoUtc is { } completado)
            Hito("completado", completado, "Completado", evento.TipoCierre?.Nombre, principal?.Unidad?.Ficha);

        // Orden estable: por hora y, a la misma hora, en el orden en que se agregaron
        var ordenados = hitos
            .Select((h, i) => (h, i))
            .OrderBy(x => x.h.FechaUtc).ThenBy(x => x.i)
            .Select(x => x.h)
            .ToList();
        DateTime? anterior = null;
        for (var i = 0; i < ordenados.Count; i++)
        {
            var h = ordenados[i];
            if (h.Menor) continue;
            ordenados[i] = h with { MinutosDesdeAnterior = anterior is { } a ? Redondear((h.FechaUtc - a).TotalMinutes) : null };
            anterior = h.FechaUtc;
        }

        // ------------------------------------------------------------------ Tiempos

        var indicadores = new List<IndicadorTiempoViewModel>();

        IndicadorTiempoViewModel Indicador(string clave, string titulo, DateTime desde, DateTime? hasta, int? meta, bool sigueContando)
        {
            var fin = hasta ?? ahoraUtc;
            var minutos = Redondear(Math.Max(0, (fin - desde).TotalMinutes));
            var estado = meta is not { } m
                ? EstadoTiempoEnum.SinMeta
                : hasta is not null
                    ? (minutos <= m ? EstadoTiempoEnum.Dentro : EstadoTiempoEnum.Fuera)
                    : sigueContando
                        ? (minutos <= m ? EstadoTiempoEnum.EnEspera : EstadoTiempoEnum.Vencido)
                        : EstadoTiempoEnum.SinMeta;
            return new IndicadorTiempoViewModel(clave, titulo, desde, hasta, minutos, meta, estado);
        }

        // Llegada de la unidad: solo si tuvo que trasladarse (en campo, reporte = llegada). Si se reasignó, cuenta la
        // primera unidad que llegó al lugar (la respuesta al ciudadano), no la que lo terminó
        if (despachado && (primeraLlegada is not null || abierto))
        {
            var esAccidente = evento.Tipos.Any(t => t.TipoEvento?.Categoria == CategoriaEventoEnum.ACCIDENTE);
            indicadores.Add(Indicador("llegada", "Llegada de la unidad", evento.FechaHoraReporteUtc, primeraLlegada,
                metasLlegada.MetaPara(esAccidente), abierto));
        }

        // Por tipo de apoyo, el primer pedido: designación y llegada de la primera unidad de ese tipo
        foreach (var grupo in evento.SolicitudesApoyo.GroupBy(s => s.Tipo).OrderBy(g => g.Key))
        {
            var tipo = grupo.Key;
            var pedido = grupo.OrderBy(s => s.SolicitadaUtc).First();
            var unidad = evento.Unidades
                .Where(u => EsApoyo(u) && u.NivelDenominacion?.TipoApoyo == tipo && u.SolicitadoUtc >= pedido.SolicitadaUtc.AddMinutes(-1))
                .OrderBy(u => u.SolicitadoUtc)
                .FirstOrDefault();
            var designada = pedido.AtendidaUtc ?? unidad?.SolicitadoUtc;
            var nombre = Titulo(tipo);
            // Una unidad que ya no puede llegar (evento cerrado o anulado) no sigue contando
            indicadores.Add(Indicador($"designacion{tipo}", $"Designación de {nombre.ToLowerInvariant()}", pedido.SolicitadaUtc,
                designada, metasApoyo.DesignacionPara(tipo), abierto));
            indicadores.Add(Indicador($"llegada{tipo}", $"Llegada de {nombre.ToLowerInvariant()}", pedido.SolicitadaUtc,
                unidad?.LlegadaUtc, metasApoyo.LlegadaPara(tipo), abierto && unidad?.RetiradaUtc is null));
        }

        // Tiempo en espera de apoyo (suma de los tramos; el último sigue contando si no terminó)
        if (Esperas(historial, evento.FechaHoraCompletadoUtc) is { Count: > 0 } esperas)
        {
            var abierta = esperas[^1].Hasta is null;
            var minutos = Redondear(esperas.Sum(e => Math.Max(0, ((e.Hasta ?? ahoraUtc) - e.Desde).TotalMinutes)));
            indicadores.Add(new IndicadorTiempoViewModel("espera", "En espera de apoyo", esperas[0].Desde,
                abierta ? null : esperas[^1].Hasta, minutos, null, EstadoTiempoEnum.SinMeta));
        }

        indicadores.Add(Indicador("total", "Duración total", evento.FechaHoraReporteUtc, evento.FechaHoraCompletadoUtc, null, abierto));

        return new LineaTiempoEventoViewModel(
            evento.Id, evento.Estado, evento.IsActive, evento.CanalReporte, ahoraUtc, indicadores, ordenados);
    }

    /// <summary>Tramos en espera de apoyo según los cambios de estado del historial.</summary>
    private static List<(DateTime Desde, DateTime? Hasta)> Esperas(IReadOnlyList<HistorialEventoViewModel>? historial, DateTime? completadoUtc)
    {
        var tramos = new List<(DateTime Desde, DateTime? Hasta)>();
        DateTime? desde = null;
        foreach (var h in (historial ?? []).Where(h => h.Accion == AccionHistorialEventoEnum.EstadoCambiado))
        {
            var nuevo = HistorialEvento.Cadena(h.Datos, "nuevo");
            if (nuevo == "enEsperaApoyo") desde ??= h.FechaUtc;
            else if (desde is { } d)
            {
                tramos.Add((d, h.FechaUtc));
                desde = null;
            }
        }
        // Completado en espera: el tramo termina con el cierre
        if (desde is { } abierta) tramos.Add((abierta, completadoUtc));
        return tramos;
    }

    private static double Redondear(double minutos) => Math.Round(minutos, 1);

    private static string Titulo(TipoApoyoEnum tipo) => tipo == TipoApoyoEnum.Grua ? "Grúa" : "Ambulancia";

    private static string NombreCanal(CanalReporteEnum canal) => canal switch
    {
        CanalReporteEnum.CallCenter => "Call center",
        CanalReporteEnum.AgenteCampo => "Agente en campo",
        CanalReporteEnum.Agencia911 => "911",
        CanalReporteEnum.Whatsapp => "WhatsApp",
        CanalReporteEnum.CallCenter511 => "Call center *511",
        _ => canal.ToString()
    };

    internal static string NombreEvidencia(TipoEvidenciaEnum tipo) => tipo switch
    {
        TipoEvidenciaEnum.FotoPlaca => "Foto de la placa",
        TipoEvidenciaEnum.FotoCedula => "Foto de la cédula",
        TipoEvidenciaEnum.FirmaCiudadano => "Firma del ciudadano",
        TipoEvidenciaEnum.FirmaAgente => "Firma del agente",
        _ => "Foto del lugar"
    };
}
