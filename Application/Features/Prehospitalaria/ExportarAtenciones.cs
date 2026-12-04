using System.Globalization;
using Application.Common;
using Application.Contracts;
using Application.Features.Calidad;
using Domain.Enums;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Prehospitalaria;

/// <summary>
/// Excel de las atenciones prehospitalarias del rango (reemplaza la Google Sheet de SiGAV 1.0): una hoja
/// con una fila por paciente atendido, otra con cada toma de signos vitales y otra con los parámetros.
/// Acepta los mismos filtros que el listado.
/// </summary>
public record ExportarAtencionesQuery(
    DateOnly Desde,
    DateOnly Hasta,
    int? UnidadId = null,
    int? HospitalId = null,
    TipoAtencionPrehospitalariaEnum? TipoAtencion = null,
    CausaAtencionPrehospitalariaEnum? Causa = null,
    bool? FueTrasladado = null,
    string? Paciente = null) : IRequest<ArchivoExportado>, IFiltrosAtenciones
{
    DateOnly? IFiltrosAtenciones.Desde => Desde;
    DateOnly? IFiltrosAtenciones.Hasta => Hasta;
}

public class ExportarAtencionesQueryValidator : AbstractValidator<ExportarAtencionesQuery>
{
    public const int MaxDias = 366;

    public ExportarAtencionesQueryValidator()
    {
        Include(new FiltrosAtencionesValidator<ExportarAtencionesQuery>());
        RuleFor(x => x.Hasta).GreaterThanOrEqualTo(x => x.Desde).WithMessage("La fecha inicial no puede ser posterior a la final.");
        RuleFor(x => x)
            .Must(x => x.Hasta.DayNumber - x.Desde.DayNumber < MaxDias)
            .WithMessage($"El rango no puede superar {MaxDias} días.");
    }
}

public class ExportarAtencionesQueryHandler(IReadDbContext db, IHojaCalculo hojaCalculo)
    : IRequestHandler<ExportarAtencionesQuery, ArchivoExportado>
{
    public async Task<ArchivoExportado> Handle(ExportarAtencionesQuery request, CancellationToken cancellationToken)
    {
        var filtradas = AtencionesConsulta.Filtrar(db, request)
            .OrderBy(c => c.Evento!.FechaHoraReporteUtc)
            .ThenBy(c => c.EventoId)
            .ThenBy(c => c.Id);

        var resumen = await filtradas.Select(AtencionesConsulta.Proyeccion).ToListAsync(cancellationToken);

        // Lo clínico que el listado no trae (textos largos, personal, tomas)
        var clinico = await filtradas
            .Select(c => new
            {
                c.Id,
                c.Atencion!.DespachadoPor,
                c.Atencion.NombreEventoEspecial,
                c.Atencion.RecibidoPor,
                c.Atencion.Antecedentes,
                c.Atencion.HallazgosPositivos,
                c.Atencion.ProcedimientosRealizados,
                c.Atencion.InsumosUtilizados,
                Regulador = c.Atencion.Regulador != null ? c.Atencion.Regulador.Apellido + " " + c.Atencion.Regulador.Nombre : null,
                Telefono = c.Persona.Telefono,
                Tramo = c.Evento!.Tramo != null ? c.Evento.Tramo.Nombre : null,
                c.Evento.Direccion,
                c.Evento.FechaHoraLlegadaUtc,
                c.Evento.FechaHoraCompletadoUtc,
                Tomas = c.Atencion.SignosVitales
                    .OrderBy(t => t.TomadaUtc)
                    .Select(t => new
                    {
                        t.TomadaUtc,
                        t.FrecuenciaCardiaca,
                        t.FrecuenciaRespiratoria,
                        t.TensionSistolica,
                        t.TensionDiastolica,
                        t.SaturacionOxigeno,
                        t.Temperatura,
                        t.Glucemia,
                        t.LlenadoCapilar,
                        t.GlasgowOcular,
                        t.GlasgowVerbal,
                        t.GlasgowMotor,
                    })
                    .ToList(),
            })
            .ToDictionaryAsync(c => c.Id, cancellationToken);

        // ------------------------------------------------ Atenciones

        List<IReadOnlyList<string>> atenciones =
        [[
            "Evento", "Fecha y hora", "Estado del evento", "Provincia", "Municipio", "Tramo", "Dirección",
            "Paciente", "Cédula / pasaporte", "Sexo", "Edad", "Teléfono", "Rol en el evento",
            "Despachado por", "Tipo de atención", "Evento especial", "Causa",
            "Trasladado", "Centro de salud", "Recibido por", "Motivo de no traslado",
            "Antecedentes", "Hallazgos positivos", "Diagnóstico presuntivo", "Procedimientos realizados", "Insumos utilizados",
            "Médico", "Regulador", "Ambulancia", "Ambulancia solicitada", "Ambulancia llegó", "Respuesta (min)",
            "Llegada de la unidad", "Completado", "Tomas de signos vitales",
        ]];
        int[] numericas = [0, 10, 31, 34];

        foreach (var a in resumen)
        {
            var c = clinico[a.CiudadanoId];
            atenciones.Add(
            [
                Numero(a.EventoId), FechaHora(a.FechaHoraReporte), PrehospitalariaTextos.Estado(a.EstadoEvento),
                a.Provincia, a.Municipio, c.Tramo ?? "", c.Direccion ?? "",
                a.Paciente.Length > 0 ? a.Paciente : "No identificado", a.Identificacion ?? "", PrehospitalariaTextos.Sexo(a.Sexo),
                a.Edad is { } edad ? Numero(edad) : "", c.Telefono ?? "", PrehospitalariaTextos.Rol(a.Rol),
                PrehospitalariaTextos.Despacho(c.DespachadoPor), PrehospitalariaTextos.Tipo(a.TipoAtencion), c.NombreEventoEspecial ?? "",
                PrehospitalariaTextos.Causa(a.Causa),
                a.FueTrasladado ? "Sí" : "No", a.Hospital ?? "", c.RecibidoPor ?? "",
                a.MotivoNoTraslado is { } motivo ? PrehospitalariaTextos.MotivoNoTraslado(motivo) : "",
                c.Antecedentes ?? "", c.HallazgosPositivos ?? "", a.DiagnosticoPresuntivo ?? "", c.ProcedimientosRealizados ?? "", c.InsumosUtilizados ?? "",
                a.Medico ?? "", c.Regulador ?? "", a.Ambulancia ?? "",
                a.SolicitadaUtc is { } solicitada ? FechaHora(solicitada) : "",
                a.LlegadaUtc is { } llegada ? FechaHora(llegada) : "",
                a.SolicitadaUtc is { } s && a.LlegadaUtc is { } l ? Numero((int)Math.Round((l - s).TotalMinutes)) : "",
                c.FechaHoraLlegadaUtc is { } llegadaUnidad ? FechaHora(llegadaUnidad) : "",
                c.FechaHoraCompletadoUtc is { } completado ? FechaHora(completado) : "",
                Numero(a.TomasSignosVitales),
            ]);
        }

        // ------------------------------------------------ Signos vitales

        List<IReadOnlyList<string>> signos =
        [[
            "Evento", "Paciente", "Cédula / pasaporte", "Hora de la toma",
            "FC (lpm)", "FR (rpm)", "TA sistólica", "TA diastólica", "SpO2 (%)", "Temperatura (°C)", "Glucemia (mg/dL)",
            "Llenado capilar", "Glasgow ocular", "Glasgow verbal", "Glasgow motor", "Glasgow total",
        ]];
        foreach (var a in resumen)
        {
            foreach (var t in clinico[a.CiudadanoId].Tomas)
            {
                int? glasgow = t.GlasgowOcular + t.GlasgowVerbal + t.GlasgowMotor;
                signos.Add(
                [
                    Numero(a.EventoId), a.Paciente.Length > 0 ? a.Paciente : "No identificado", a.Identificacion ?? "", FechaHora(t.TomadaUtc),
                    Opcional(t.FrecuenciaCardiaca), Opcional(t.FrecuenciaRespiratoria), Opcional(t.TensionSistolica), Opcional(t.TensionDiastolica),
                    Opcional(t.SaturacionOxigeno), t.Temperatura?.ToString("0.0", CultureInfo.InvariantCulture) ?? "", Opcional(t.Glucemia),
                    t.LlenadoCapilar is { } llenado ? PrehospitalariaTextos.LlenadoCapilar(llenado) : "",
                    Opcional(t.GlasgowOcular), Opcional(t.GlasgowVerbal), Opcional(t.GlasgowMotor), Opcional(glasgow),
                ]);
            }
        }

        // ------------------------------------------------ Parámetros

        var hospital = request.HospitalId is { } hospitalId
            ? await db.Hospitales.Where(h => h.Id == hospitalId).Select(h => h.Nombre).FirstOrDefaultAsync(cancellationToken)
            : null;
        var unidad = request.UnidadId is { } unidadId
            ? await db.Unidades.Where(u => u.Id == unidadId).Select(u => u.Ficha).FirstOrDefaultAsync(cancellationToken)
            : null;

        var hojas = new List<HojaNueva>
        {
            new("Atenciones", atenciones, numericas.ToHashSet()),
            new("Signos vitales", signos, new HashSet<int> { 0, 4, 5, 6, 7, 8, 10, 12, 13, 14, 15 }),
            new("Parámetros",
            [
                ["Parámetro", "Valor"],
                ["Desde", request.Desde.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)],
                ["Hasta", request.Hasta.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)],
                ["Unidad", unidad ?? "Todas"],
                ["Centro de salud", hospital ?? "Todos"],
                ["Tipo de atención", request.TipoAtencion is { } tipo ? PrehospitalariaTextos.Tipo(tipo) : "Todos"],
                ["Causa", request.Causa is { } causa ? PrehospitalariaTextos.Causa(causa) : "Todas"],
                ["Traslado", request.FueTrasladado switch { true => "Solo trasladados", false => "Solo no trasladados", _ => "Todos" }],
                ["Paciente", string.IsNullOrWhiteSpace(request.Paciente) ? "Todos" : request.Paciente.Trim()],
                ["Criterio", "Pacientes con atención prehospitalaria en eventos no anulados, por fecha de reporte del evento (hora de RD). Respuesta: minutos entre la solicitud de la ambulancia de apoyo y su llegada."],
            ]),
        };

        var contenido = hojaCalculo.Escribir(hojas);
        return new ArchivoExportado(contenido, $"atenciones_prehospitalarias_{request.Desde:yyyyMMdd}-{request.Hasta:yyyyMMdd}.xlsx");
    }

    private static string Numero(int valor) => valor.ToString(CultureInfo.InvariantCulture);

    private static string Opcional(int? valor) => valor is { } v ? Numero(v) : string.Empty;

    /// <summary>Hora de RD, como la ven los operadores.</summary>
    private static string FechaHora(DateTime utc)
        => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), ZonaHorariaOperativa.Zona)
            .ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
}

/// <summary>Textos de los enums para los reportes (los mismos que muestra el front desk).</summary>
internal static class PrehospitalariaTextos
{
    public static string Estado(EstadoEventoEnum e) => e switch
    {
        EstadoEventoEnum.Pendiente => "Pendiente",
        EstadoEventoEnum.EnCurso => "En curso",
        EstadoEventoEnum.Completado => "Completado",
        EstadoEventoEnum.EnEsperaApoyo => "En espera de apoyo",
        _ => e.ToString(),
    };

    public static string Sexo(SexoEnum s) => s switch
    {
        SexoEnum.MASCULINO => "Masculino",
        SexoEnum.FEMININO => "Femenino",
        _ => "",
    };

    public static string Rol(RolCiudadanoEnum r) => r switch
    {
        RolCiudadanoEnum.Conductor => "Conductor",
        RolCiudadanoEnum.Pasajero => "Pasajero",
        RolCiudadanoEnum.Peaton => "Peatón",
        RolCiudadanoEnum.Paciente => "Paciente",
        _ => "Otro",
    };

    public static string Despacho(DespachoPrehospitalarioEnum d) => d switch
    {
        DespachoPrehospitalarioEnum.Sistema911 => "Sistema 911",
        DespachoPrehospitalarioEnum.Mopc => "MOPC",
        _ => d.ToString(),
    };

    public static string Tipo(TipoAtencionPrehospitalariaEnum t) => t switch
    {
        TipoAtencionPrehospitalariaEnum.AsistenciaMedica => "Asistencia médica",
        TipoAtencionPrehospitalariaEnum.Movimiento => "Movimiento",
        TipoAtencionPrehospitalariaEnum.EventoEspecial => "Evento especial",
        _ => t.ToString(),
    };

    public static string Causa(CausaAtencionPrehospitalariaEnum c) => c switch
    {
        CausaAtencionPrehospitalariaEnum.Traumatica => "Traumática",
        CausaAtencionPrehospitalariaEnum.Clinica => "Clínica",
        _ => c.ToString(),
    };

    public static string MotivoNoTraslado(MotivoNoTrasladoEnum m) => m switch
    {
        MotivoNoTrasladoEnum.NoAmeritaTraslado => "No amerita traslado",
        MotivoNoTrasladoEnum.TrasladadoPor911 => "Trasladado por el 911",
        MotivoNoTrasladoEnum.RechazoAsistencia => "Rechazó la asistencia",
        MotivoNoTrasladoEnum.RechazoTraslado => "Rechazó el traslado",
        MotivoNoTrasladoEnum.ApoyoAOtraUnidadAlfa => "Apoyo a otra unidad alfa",
        MotivoNoTrasladoEnum.ApoyoAl911 => "Apoyo al 911",
        _ => m.ToString(),
    };

    public static string LlenadoCapilar(LlenadoCapilarEnum l) => l switch
    {
        LlenadoCapilarEnum.Normal => "Normal (< 2 s)",
        LlenadoCapilarEnum.Retrasado => "Retrasado (> 2 s)",
        _ => l.ToString(),
    };
}
