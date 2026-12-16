using Domain.Abstraction;
using Domain.Entities.Historico;
using Domain.Entities.Misc;
using Domain.Enums;
using Domain.Exceptions;
using Domain.ValueObjects;

namespace Domain.Entities.Operaciones;
 

/// <summary>
/// Raíz del agregado de eventos (Asistencia en SiGAV 1.0). Las unidades, vehículos, personas,
/// tipos y evidencias solo se modifican a través de él, que garantiza sus invariantes.
/// </summary>
public class Evento : BaseEntityMetadata, IAuditableMetadata
{
    public const int DireccionMaxLength = 250;
    public const int ComentarioMaxLength = 2000;
    public const int MaxVehiculos = 30;
    public const int MaxCiudadanos = 30;
    public const int MaxEvidencias = 50;

    /// <summary>Tolerancia ante relojes de dispositivos adelantados.</summary>
    public static readonly TimeSpan ToleranciaReloj = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Clave de idempotencia enviada por la app: un reenvío de la cola offline con el mismo
    /// RequestId no crea un evento duplicado.
    /// </summary>
    public Guid? RequestId { get; private set; }

    public CanalReporteEnum CanalReporte { get; private set; }
    public EstadoEventoEnum Estado { get; private set; }
    /// <summary>Solo en eventos completados. La existencia del tipo la valida la aplicación.</summary>
    public int? TipoCierreId { get; private set; }
    public virtual TipoCierre? TipoCierre { get; private set; }
    public Coordenada Ubicacion { get; private set; } = null!;
    public string? Direccion { get; private set; }

    public int MunicipioId { get; private set; }
    public virtual Municipio? Municipio { get; private set; }

    /// <summary>
    /// Tramo donde ocurrió el evento (opcional). Las estadísticas lo atribuyen al tramo de la
    /// unidad; este dato permite también atribuirlo al lugar.
    /// </summary>
    public int? TramoId { get; private set; }
    public virtual Tramo? Tramo { get; private set; }

    public string? Comentario { get; private set; }

    /// <summary>Cuándo se reportó el evento (UTC). No confundir con CreatedAt, que es cuándo se guardó.</summary>
    public DateTime FechaHoraReporteUtc { get; private set; }
    public DateTime? FechaHoraLlegadaUtc { get; private set; }
    public DateTime? FechaHoraCompletadoUtc { get; private set; }

    /// <summary>Urgencia para la central (ver <see cref="AplicarPrioridadAutomatica"/> y <see cref="CambiarPrioridad"/>).</summary>
    public PrioridadEventoEnum Prioridad { get; private set; } = PrioridadEventoEnum.Normal;

    /// <summary>La central fijó la prioridad: la regla automática ya no la cambia.</summary>
    public bool PrioridadManual { get; private set; }

    private readonly List<EventoUnidadInfo> _unidades = new();
    private readonly List<EventoVehiculoInfo> _vehiculos = new();
    private readonly List<EventoCiudadanoInfo> _ciudadanos = new();
    private readonly List<EventoEvidencia> _evidencias = new();
    private readonly List<EventoTipoEvento> _tipos = new();
    private readonly List<SolicitudApoyo> _solicitudesApoyo = new();
    private readonly List<ServicioGrua> _serviciosGrua = new();
    private readonly List<EventoHistorial> _historial = new();

    /// <summary>
    /// Personas con atención prehospitalaria que <see cref="ReemplazarDatos"/> conservó y que aún no se
    /// reenviaron en el mismo reemplazo (no se persiste: solo vive durante la operación).
    /// </summary>
    private readonly List<EventoCiudadanoInfo> _conservadas = new();

    public IReadOnlyCollection<EventoUnidadInfo> Unidades => _unidades.AsReadOnly();
    public IReadOnlyCollection<EventoVehiculoInfo> Vehiculos => _vehiculos.AsReadOnly();
    public IReadOnlyCollection<EventoCiudadanoInfo> Ciudadanos => _ciudadanos.AsReadOnly();
    public IReadOnlyCollection<EventoEvidencia> Evidencias => _evidencias.AsReadOnly();

    /// <summary>Pedidos de apoyo (ambulancia o grúa) de la unidad en campo (ver <see cref="SolicitarApoyo"/>).</summary>
    public IReadOnlyCollection<SolicitudApoyo> SolicitudesApoyo => _solicitudesApoyo.AsReadOnly();

    /// <summary>Vehículos remolcados por la grúa de apoyo. No se cargan con el evento: aquí solo los que agregó esta operación.</summary>
    public IReadOnlyCollection<ServicioGrua> ServiciosGrua => _serviciosGrua.AsReadOnly();

    /// <summary>
    /// Historial del evento (historico.eventos_historial). Al modificar un evento no se carga: aquí solo están las
    /// líneas que agregó esta operación, que se insertan al guardar. Para leerlo completo, consultar la tabla.
    /// </summary>
    public IReadOnlyCollection<EventoHistorial> Historial => _historial.AsReadOnly();

    /// <summary>
    /// Tipos atendidos (un evento puede tener varios, como en SiGAV 1.0): una fila por tipo y por quién
    /// lo recibió, el evento en general o uno de sus vehículos o personas (<see cref="EventoVehiculoInfo.Tipos"/>,
    /// <see cref="EventoCiudadanoInfo.Tipos"/>). Un mismo tipo puede repetirse; para los tipos del evento
    /// use <see cref="TipoEventoIds"/>.
    /// </summary>
    public IReadOnlyCollection<EventoTipoEvento> Tipos => _tipos.AsReadOnly();

    /// <summary>Tipos del evento, sin repetir. Nunca vacío.</summary>
    public IReadOnlyCollection<int> TipoEventoIds => _tipos.Select(t => t.TipoEventoId).Distinct().ToList();

    public EventoUnidadInfo UnidadPrincipal => _unidades.Single(u => u.Rol == RolUnidadEventoEnum.Principal);

    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public int CreatedBy { get; set; }
    public int? UpdatedBy { get; set; }

    // Requerido por EF Core
    private Evento() { }

    /// <summary>
    /// Registra un evento con su unidad principal. <paramref name="unidadPrincipal"/> debe traer
    /// su denominación cargada (se guarda como foto en la participación).
    /// </summary>
    public static Evento Registrar(
        Guid? requestId,
        CanalReporteEnum canalReporte,
        Coordenada ubicacion,
        int municipioId,
        int? tramoId,
        string? direccion,
        string? comentario,
        DateTime fechaHoraReporteUtc,
        IEnumerable<int> tipoEventoIds,
        Unidad unidadPrincipal,
        int agenteId,
        DateTime ahoraUtc)
    {
        if (requestId == Guid.Empty) throw new DomainException("La clave de idempotencia (RequestId) no es válida.");
        if (!Enum.IsDefined(canalReporte)) throw new DomainException("El canal de reporte no es válido.");
        ArgumentNullException.ThrowIfNull(ubicacion);

        var evento = new Evento
        {
            RequestId = requestId,
            CanalReporte = canalReporte,
            Estado = EstadoEventoEnum.Pendiente,
            FechaHoraReporteUtc = ValidarFecha(fechaHoraReporteUtc, ahoraUtc, "de reporte"),
            IsActive = true
        };

        evento.AsignarUbicacion(ubicacion, municipioId, tramoId, direccion);
        evento.Comentario = Normalizar(comentario, ComentarioMaxLength, "comentario");
        evento.AgregarTiposGenerales(tipoEventoIds);
        evento._unidades.Add(EventoUnidadInfo.Crear(unidadPrincipal, agenteId, RolUnidadEventoEnum.Principal));

        return evento;
    }

    // ---------------------------------------------------------------- Ciclo de vida

    /// <summary>La unidad llegó al lugar: Pendiente → En curso.</summary>
    public void IniciarAtencion(DateTime llegadaUtc, DateTime ahoraUtc)
    {
        AsegurarActivo();
        if (Estado != EstadoEventoEnum.Pendiente)
            throw new DomainException("Solo un evento pendiente puede pasar a en curso.");

        var llegada = ValidarFecha(llegadaUtc, ahoraUtc, "de llegada");
        if (llegada < FechaHoraReporteUtc)
            throw new DomainException("La llegada no puede ser anterior al reporte.");

        FechaHoraLlegadaUtc = llegada;
        // Llegar al lugar implica que vio el aviso, aunque la app no lo haya confirmado antes
        RegistrarRecibido(UnidadPrincipal, ahoraUtc);
        CambiarEstado(EstadoEventoEnum.EnCurso, llegada, UnidadPrincipal.UnidadId);
    }

    /// <summary>
    /// La central avisó a la unidad que debe atender el evento (asignación, reasignación o apoyo designado) y
    /// espera que confirme desde la app que lo vio (<see cref="ConfirmarRecibido"/>).
    /// </summary>
    public void EsperarAcuse(int unidadId, DateTime ahoraUtc)
    {
        AsegurarActivo();
        var participacion = _unidades.FirstOrDefault(u => u.UnidadId == unidadId && u.RetiradaUtc is null)
            ?? throw new DomainException("La unidad no participa en este evento.");
        participacion.EsperarAcuse(ahoraUtc);
    }

    /// <summary>
    /// La unidad confirma desde la app que vio el aviso de la central. Devuelve false si no había acuse pendiente
    /// (ya lo confirmó o no se le pidió): repetirlo no cambia nada ni deja otra línea en el historial.
    /// </summary>
    public bool ConfirmarRecibido(int unidadId, DateTime ahoraUtc)
    {
        var participacion = _unidades.FirstOrDefault(u => u.UnidadId == unidadId)
            ?? throw new DomainException("La unidad no participa en este evento.");
        return RegistrarRecibido(participacion, ahoraUtc);
    }

    /// <summary>
    /// La unidad sale hacia el lugar: la principal de un evento pendiente o un apoyo solicitado que aún no
    /// llega. Cuenta también como acuse del aviso. Devuelve false si ya estaba en camino (idempotente).
    /// </summary>
    public bool MarcarEnCamino(int unidadId, DateTime ahoraUtc)
    {
        AsegurarActivo();
        if (Estado == EstadoEventoEnum.Completado)
            throw new DomainException("El evento ya fue completado.");
        var participacion = _unidades.FirstOrDefault(u => u.UnidadId == unidadId && u.RetiradaUtc is null)
            ?? throw new DomainException("La unidad no participa en este evento.");

        var porLlegar = participacion.Rol == RolUnidadEventoEnum.ApoyoSolicitado
            || (participacion.Rol == RolUnidadEventoEnum.Principal && Estado == EstadoEventoEnum.Pendiente);
        if (!porLlegar) throw new DomainException("La unidad ya está en el lugar.");

        if (!participacion.MarcarEnCamino(ahoraUtc)) return false;
        // Salir implica que vio el aviso, aunque la app no lo haya confirmado antes
        RegistrarRecibido(participacion, ahoraUtc);
        AgregarHistorial(AccionHistorialEventoEnum.EnCamino, participacion.EnCaminoUtc, unidadId,
            datos: new { avisadaUtc = participacion.AvisadaUtc });
        return true;
    }

    private bool RegistrarRecibido(EventoUnidadInfo participacion, DateTime ahoraUtc)
    {
        if (!participacion.ConfirmarRecibido(ahoraUtc)) return false;
        AgregarHistorial(AccionHistorialEventoEnum.Recibido, participacion.RecibidoUtc, participacion.UnidadId,
            datos: new { avisadaUtc = participacion.AvisadaUtc });
        return true;
    }

    /// <summary>
    /// La unidad ya tomó los datos y da seguridad en el lugar mientras llega el apoyo que pidió (grúa o
    /// ambulancia): En curso → En espera de apoyo. Requiere las solicitudes cargadas y un apoyo en camino
    /// (un pedido pendiente o una unidad designada que aún no llega).
    /// </summary>
    public void MarcarEnEsperaApoyo(DateTime ahoraUtc)
    {
        AsegurarActivo();
        if (Estado != EstadoEventoEnum.EnCurso)
            throw new DomainException("Solo un evento en curso puede pasar a en espera de apoyo.");
        if (!HayApoyoEnCamino)
            throw new DomainException("No hay apoyo en camino: pida la grúa o la ambulancia antes de marcar la espera.");

        CambiarEstado(EstadoEventoEnum.EnEsperaApoyo, ahoraUtc, UnidadPrincipal.UnidadId);
    }

    /// <summary>La unidad retoma la atención sin esperar más: En espera de apoyo → En curso.</summary>
    public void ReanudarAtencion(DateTime ahoraUtc, string? motivo = null)
    {
        AsegurarActivo();
        if (Estado != EstadoEventoEnum.EnEsperaApoyo)
            throw new DomainException("El evento no está en espera de apoyo.");

        CambiarEstado(EstadoEventoEnum.EnCurso, ahoraUtc, UnidadPrincipal.UnidadId, motivo);
    }

    /// <summary>Hay un pedido de apoyo sin designar o una unidad designada que aún no llega.</summary>
    private bool HayApoyoEnCamino =>
        _solicitudesApoyo.Any(s => s.Pendiente)
        || _unidades.Any(u => u.Rol == RolUnidadEventoEnum.ApoyoSolicitado && u.RetiradaUtc is null);

    /// <summary>
    /// Cierra el evento. Puede completarse sin haber estado en curso (p. ej. el ciudadano
    /// resolvió antes de que llegara la unidad).
    /// </summary>
    public void Completar(DateTime completadoUtc, int tipoCierreId, DateTime ahoraUtc)
    {
        AsegurarActivo();
        if (Estado == EstadoEventoEnum.Completado) throw new DomainException("El evento ya está completado.");
        if (tipoCierreId <= 0) throw new DomainException("El tipo de cierre no es válido.");

        var completado = ValidarFecha(completadoUtc, ahoraUtc, "de cierre");
        if (completado < (FechaHoraLlegadaUtc ?? FechaHoraReporteUtc))
            throw new DomainException("El cierre no puede ser anterior a la llegada ni al reporte.");

        FechaHoraCompletadoUtc = completado;
        // Si cambia el tipo, la navegación cargada deja de corresponder
        if (TipoCierre?.Id != tipoCierreId) TipoCierre = null;
        TipoCierreId = tipoCierreId;
        var anterior = Estado;
        Estado = EstadoEventoEnum.Completado;
        AgregarHistorial(AccionHistorialEventoEnum.Completado, completado, UnidadPrincipal.UnidadId,
            datos: new { estadoAnterior = anterior, tipoCierreId, completadoUtc = completado });
    }

    /// <summary>Anulación lógica (el "remove" de SiGAV 1.0): deja de contar en estadísticas.</summary>
    public void Anular(DateTime? ahoraUtc = null, string? motivo = null)
    {
        if (!IsActive) return;
        IsActive = false;
        AgregarHistorial(AccionHistorialEventoEnum.Anulado, ahoraUtc, motivo: motivo, datos: new { estado = Estado });
    }

    // ---------------------------------------------------------------- Prioridad

    /// <summary>
    /// Prioridad según lo que se sabe del evento: crítica si hay heridos (pacientes o personas con atención)
    /// o se pidió ambulancia; alta si es un accidente; normal si no. Solo sube (nunca baja una que ya se
    /// calculó) y no toca la que fijó la central. <paramref name="esAccidente"/>: algún tipo del evento es
    /// de la categoría accidente (el dominio solo conoce los Ids de los tipos). Requiere las personas y las
    /// solicitudes cargadas.
    /// </summary>
    public void AplicarPrioridadAutomatica(bool esAccidente, DateTime? ahoraUtc = null)
    {
        var hayHeridos = _ciudadanos.Any(c => c.Rol == RolCiudadanoEnum.Paciente || c.Atencion is not null);
        var ambulancia = _solicitudesApoyo.Any(s => s.Tipo == TipoApoyoEnum.Ambulancia);
        var sugerida = hayHeridos || ambulancia
            ? PrioridadEventoEnum.Critica
            : esAccidente ? PrioridadEventoEnum.Alta : PrioridadEventoEnum.Normal;
        SubirPrioridad(sugerida, ahoraUtc);
    }

    /// <summary>La central fija la prioridad; desde entonces la regla automática no la cambia.</summary>
    public void CambiarPrioridad(PrioridadEventoEnum prioridad, DateTime ahoraUtc, string? motivo = null)
    {
        AsegurarActivo();
        if (!Enum.IsDefined(prioridad)) throw new DomainException("La prioridad no es válida.");

        PrioridadManual = true;
        if (prioridad == Prioridad) return;

        var anterior = Prioridad;
        Prioridad = prioridad;
        AgregarHistorial(AccionHistorialEventoEnum.PrioridadCambiada, ahoraUtc, motivo: motivo,
            datos: new { anterior, nueva = prioridad, automatica = false });
    }

    private void SubirPrioridad(PrioridadEventoEnum sugerida, DateTime? ahoraUtc)
    {
        if (PrioridadManual || sugerida <= Prioridad) return;

        var anterior = Prioridad;
        Prioridad = sugerida;
        // Al registrar, la prioridad inicial va en la línea "Registrado": no hace falta otra
        if (Id > 0 || _historial.Count > 0)
            AgregarHistorial(AccionHistorialEventoEnum.PrioridadCambiada, ahoraUtc,
                datos: new { anterior, nueva = sugerida, automatica = true });
    }

    // ---------------------------------------------------------------- Unidad responsable

    /// <summary>
    /// Pasa el evento a otra unidad: la central lo reasigna (p. ej. de una motorizada a una móvil) o, con
    /// <paramref name="traspaso"/>, la unidad en campo lo entrega a la ambulancia que ya llegó y que lo
    /// cerrará. La anterior queda como apoyo retirado (conserva su llegada). Requiere la nueva unidad con su
    /// denominación cargada si aún no participa.
    /// - Traspaso: la nueva debe estar en el lugar como apoyo; el estado y la llegada no cambian.
    /// - Reasignación: requiere motivo. Si la nueva no estaba en el lugar, el evento vuelve a pendiente
    ///   hasta que llegue (su llegada será la del evento).
    /// </summary>
    public void CambiarUnidadPrincipal(Unidad nueva, int agenteId, DateTime ahoraUtc, bool traspaso, string? motivo = null)
    {
        AsegurarActivo();
        ArgumentNullException.ThrowIfNull(nueva);
        if (Estado == EstadoEventoEnum.Completado)
            throw new DomainException("El evento ya fue completado: no se puede cambiar la unidad.");

        var anterior = UnidadPrincipal;
        if (anterior.UnidadId == nueva.Id)
            throw new DomainException($"La unidad '{nueva.Ficha}' ya es la responsable del evento.");

        var existente = _unidades.FirstOrDefault(u => u.UnidadId == nueva.Id);
        var enElLugar = existente is { Rol: RolUnidadEventoEnum.Apoyo, LlegadaUtc: not null, RetiradaUtc: null };
        if (traspaso && !enElLugar)
            throw new DomainException($"La unidad '{nueva.Ficha}' debe haber llegado al lugar para recibir el evento.");
        if (!traspaso && string.IsNullOrWhiteSpace(motivo))
            throw new DomainException("Indique el motivo de la reasignación.");

        var estadoAnterior = Estado;
        anterior.DejarDeSerPrincipal(FechaHoraLlegadaUtc, ahoraUtc);
        if (existente is not null) existente.HacerPrincipal(agenteId);
        else _unidades.Add(EventoUnidadInfo.Crear(nueva, agenteId, RolUnidadEventoEnum.Principal));

        // La nueva unidad tiene que llegar: el evento la espera como a una asignada
        if (!traspaso && !enElLugar && Estado != EstadoEventoEnum.Pendiente)
        {
            Estado = EstadoEventoEnum.Pendiente;
            FechaHoraLlegadaUtc = null;
        }

        AgregarHistorial(traspaso ? AccionHistorialEventoEnum.Traspasado : AccionHistorialEventoEnum.Reasignado, ahoraUtc, nueva.Id, motivo,
            new
            {
                unidadAnteriorId = anterior.UnidadId,
                unidadNuevaId = nueva.Id,
                fichaNueva = nueva.Ficha,
                agenteId,
                estadoAnterior,
                estadoNuevo = Estado
            });
    }

    // ---------------------------------------------------------------- Datos

    /// <summary>
    /// Dónde ocurrió el evento. Se reemplaza completa: coordenada, municipio, tramo (opcional)
    /// y dirección de referencia. La existencia de municipio y tramo la valida la aplicación.
    /// </summary>
    public void AsignarUbicacion(Coordenada ubicacion, int municipioId, int? tramoId, string? direccion)
    {
        AsegurarActivo();
        ArgumentNullException.ThrowIfNull(ubicacion);
        if (municipioId <= 0) throw new DomainException("El municipio es requerido.");
        if (tramoId is <= 0) throw new DomainException("El tramo no es válido.");

        Ubicacion = ubicacion;
        // Si cambia el municipio o el tramo, la navegación cargada deja de corresponder
        if (Municipio?.Id != municipioId) Municipio = null;
        MunicipioId = municipioId;
        if (Tramo?.Id != tramoId) Tramo = null;
        TramoId = tramoId;
        Direccion = Normalizar(direccion, DireccionMaxLength, "dirección");
    }

    /// <summary>
    /// La unidad completa en campo un evento que le asignó el call center: se reemplazan ubicación,
    /// dirección, comentario y tipos, y se quitan vehículos y personas para volver a agregarlos con
    /// <see cref="AgregarVehiculo"/> y <see cref="AgregarCiudadano"/>. Las evidencias se conservan,
    /// sin la persona o el vehículo que tenían. <paramref name="requestId"/> es la clave con que la
    /// app reintenta el envío: queda como la del evento para reconocer el reenvío.
    /// Excepción: las personas con atención prehospitalaria no se quitan (la ambulancia de apoyo pudo
    /// registrarla y la app de la unidad principal no la conoce). Si se reenvían, <see cref="AgregarCiudadano"/>
    /// actualiza sus datos y conserva la atención; si no, quedan como estaban, sin vehículo ni tipos.
    /// </summary>
    public void ReemplazarDatos(
        Guid requestId,
        Coordenada ubicacion,
        int municipioId,
        int? tramoId,
        string? direccion,
        string? comentario,
        IEnumerable<int> tipoEventoIds)
    {
        AsegurarActivo();
        if (Estado == EstadoEventoEnum.Completado)
            throw new DomainException("El evento ya fue completado y no puede modificarse.");
        if (requestId == Guid.Empty) throw new DomainException("La clave de idempotencia (RequestId) no es válida.");

        AsignarUbicacion(ubicacion, municipioId, tramoId, direccion);
        Comentario = Normalizar(comentario, ComentarioMaxLength, "comentario");
        RequestId = requestId;

        var conservadas = _ciudadanos.Where(c => c.Atencion is not null).ToList();
        foreach (var evidencia in _evidencias)
        {
            if (evidencia.EventoCiudadanoId is { } ciudadanoId && conservadas.Any(c => c.Id == ciudadanoId))
                evidencia.DesvincularVehiculo();
            else
                evidencia.Desvincular();
        }

        _tipos.Clear();
        _ciudadanos.RemoveAll(c => c.Atencion is null);
        foreach (var persona in conservadas) persona.Desvincular();
        _conservadas.Clear();
        _conservadas.AddRange(conservadas);
        _vehiculos.Clear();
        AgregarTiposGenerales(tipoEventoIds);
    }

    /// <summary>
    /// Deja en el historial la foto del evento recién registrado ("Registrado"). Se llama al terminar de
    /// armarlo (con sus vehículos y personas); una sola vez.
    /// </summary>
    public void ConfirmarRegistro(DateTime ahoraUtc)
    {
        if (_historial.Any(h => h.Accion == AccionHistorialEventoEnum.Registrado)) return;
        AgregarHistorial(AccionHistorialEventoEnum.Registrado, ahoraUtc, UnidadPrincipal.UnidadId, datos: Foto());
    }

    /// <summary>
    /// Deja en el historial la foto del evento tal como lo envió la unidad ("DatosActualizados"), después de
    /// <see cref="ReemplazarDatos"/> y de volver a agregar vehículos y personas.
    /// </summary>
    public void ConfirmarDatosActualizados(DateTime ahoraUtc)
        => AgregarHistorial(AccionHistorialEventoEnum.DatosActualizados, ahoraUtc, UnidadPrincipal.UnidadId,
            datos: new { requestId = RequestId, evento = Foto() });

    /// <summary>
    /// Los datos del evento en este momento, para el historial: permite ver cómo estaba y comparar con lo
    /// que se corrigió después. Guarda Ids de catálogo; los nombres los resuelve quien lo muestra.
    /// </summary>
    private object Foto() => new
    {
        estado = Estado,
        prioridad = Prioridad,
        canalReporte = CanalReporte,
        latitud = Ubicacion?.Latitud,
        longitud = Ubicacion?.Longitud,
        municipioId = MunicipioId,
        tramoId = TramoId,
        direccion = Direccion,
        comentario = Comentario,
        fechaHoraReporteUtc = FechaHoraReporteUtc,
        fechaHoraLlegadaUtc = FechaHoraLlegadaUtc,
        tipoEventoIds = TipoEventoIds.Order().ToList(),
        vehiculos = _vehiculos.Select((v, i) => new
        {
            indice = i + 1,
            id = v.Id > 0 ? v.Id : (int?)null,
            v.Datos.Placa,
            v.Datos.TipoVehiculoId,
            v.Datos.MarcaId,
            v.Datos.ModeloId,
            v.Datos.ColorId,
            v.Datos.MarcaTexto,
            v.Datos.ModeloTexto,
            v.Datos.ColorTexto,
            tipoEventoIds = v.Tipos.Select(t => t.TipoEventoId).Order().ToList()
        }).ToList(),
        ciudadanos = _ciudadanos.Select(c => new
        {
            id = c.Id > 0 ? c.Id : (int?)null,
            rol = c.Rol,
            c.Persona.Identificacion,
            c.Persona.Nombre,
            c.Persona.Apellido,
            sexo = c.Persona.Sexo,
            c.Persona.Edad,
            c.Persona.Telefono,
            c.Persona.NacionalidadId,
            desconocida = c.Persona.EsDesconocida,
            vehiculo = c.Vehiculo is { } veh ? _vehiculos.IndexOf(veh) + 1 : (int?)null,
            conAtencion = c.Atencion is not null,
            tipoEventoIds = c.Tipos.Select(t => t.TipoEventoId).Order().ToList()
        }).ToList()
    };

    /// <summary>
    /// Agrega una unidad de apoyo que ya está en el lugar o, con <paramref name="yaLlego"/> = false, un apoyo
    /// solicitado (ambulancia o grúa), que confirma su llegada con <see cref="ConfirmarLlegadaApoyo"/>.
    /// <paramref name="tipo"/>: el tipo de apoyo de la unidad; designarla atiende el pedido pendiente de
    /// ese tipo. Un evento completado ya no admite apoyos solicitados.
    /// </summary>
    public EventoUnidadInfo AgregarUnidadApoyo(Unidad unidad, int agenteId, DateTime ahoraUtc, bool yaLlego = true, TipoApoyoEnum? tipo = null)
    {
        AsegurarActivo();
        ArgumentNullException.ThrowIfNull(unidad);
        if (!yaLlego && Estado == EstadoEventoEnum.Completado)
            throw new DomainException("El evento ya fue completado: no se puede solicitar apoyo.");
        if (_unidades.Any(u => u.UnidadId == unidad.Id))
            throw new DomainException($"La unidad '{unidad.Ficha}' ya participa en el evento.");

        var apoyo = EventoUnidadInfo.CrearApoyo(unidad, agenteId, yaLlego, ahoraUtc);
        _unidades.Add(apoyo);

        // Designar la unidad atiende el pedido pendiente de su tipo que hizo la unidad en campo
        if (!yaLlego && tipo is { } tipoApoyo)
            foreach (var solicitud in _solicitudesApoyo.Where(s => s.Pendiente && s.Tipo == tipoApoyo))
                solicitud.Atender(ahoraUtc);

        AgregarHistorial(yaLlego ? AccionHistorialEventoEnum.ApoyoAgregado : AccionHistorialEventoEnum.ApoyoDesignado, ahoraUtc, unidad.Id,
            datos: new { tipo, ficha = unidad.Ficha, agenteId });
        return apoyo;
    }

    /// <summary>
    /// La unidad en campo pide apoyo (ambulancia o grúa). Requiere las solicitudes cargadas. Solo una
    /// pendiente por tipo a la vez y no con el evento completado.
    /// </summary>
    public SolicitudApoyo SolicitarApoyo(TipoApoyoEnum tipo, int unidadId, int agenteId, DateTime ahoraUtc, int? cantidadPacientes, string? comentario)
    {
        AsegurarActivo();
        if (Estado == EstadoEventoEnum.Completado)
            throw new DomainException("El evento ya fue completado: no se puede solicitar apoyo.");
        if (_unidades.All(u => u.UnidadId != unidadId))
            throw new DomainException("La unidad no participa en este evento.");
        if (_solicitudesApoyo.Any(s => s.Pendiente && s.Tipo == tipo))
            throw new DomainException(tipo == TipoApoyoEnum.Grua
                ? "Ya hay una solicitud de grúa pendiente para este evento."
                : "Ya hay una solicitud de ambulancia pendiente para este evento.");

        var solicitud = SolicitudApoyo.Crear(tipo, unidadId, agenteId, ahoraUtc, cantidadPacientes, comentario);
        _solicitudesApoyo.Add(solicitud);
        AgregarHistorial(AccionHistorialEventoEnum.ApoyoSolicitado, ahoraUtc, unidadId,
            datos: new { tipo, cantidadPacientes, comentario = solicitud.Comentario });

        // Pedir ambulancia: hay heridos
        if (tipo == TipoApoyoEnum.Ambulancia) SubirPrioridad(PrioridadEventoEnum.Critica, ahoraUtc);
        return solicitud;
    }

    /// <summary>
    /// El apoyo solicitado llegó al lugar (guarda la hora para medir el tiempo de respuesta). Si el evento
    /// lo esperaba y no queda otro apoyo en camino, vuelve a en curso.
    /// </summary>
    public void ConfirmarLlegadaApoyo(int unidadId, DateTime llegadaUtc)
    {
        AsegurarActivo();
        var participacion = _unidades.FirstOrDefault(u => u.UnidadId == unidadId && u.Rol == RolUnidadEventoEnum.ApoyoSolicitado)
            ?? throw new DomainException("La unidad no tiene un apoyo solicitado en este evento.");

        participacion.ConfirmarLlegada(llegadaUtc);
        RegistrarRecibido(participacion, llegadaUtc);
        AgregarHistorial(AccionHistorialEventoEnum.ApoyoLlego, participacion.LlegadaUtc, unidadId);

        if (Estado == EstadoEventoEnum.EnEsperaApoyo && !HayApoyoEnCamino)
            CambiarEstado(EstadoEventoEnum.EnCurso, participacion.LlegadaUtc, unidadId);
    }

    /// <summary>
    /// La unidad de apoyo (p. ej. la ambulancia) terminó su parte y se retira: queda libre aunque el evento
    /// siga abierto. Se admite con el evento completado (la ambulancia puede terminar después).
    /// </summary>
    public void RetirarApoyo(int unidadId, DateTime ahoraUtc)
    {
        AsegurarActivo();
        var participacion = _unidades.FirstOrDefault(u => u.UnidadId == unidadId)
            ?? throw new DomainException("La unidad no participa en este evento.");

        // Repetirlo no cambia nada ni deja otra línea en el historial
        if (participacion.RetiradaUtc is not null) return;
        participacion.Retirar(ahoraUtc);
        AgregarHistorial(AccionHistorialEventoEnum.ApoyoRetirado, participacion.RetiradaUtc, unidadId);
    }

    /// <summary>
    /// La grúa de apoyo registra el vehículo que remolcó y a dónde lo llevó. Registrarlo implica que llegó: si
    /// era un apoyo solicitado, se confirma su llegada. Se admite con el evento completado. La idempotencia
    /// (requestId) la comprueba la aplicación: los servicios no se cargan con el evento.
    /// </summary>
    public ServicioGrua RegistrarServicioGrua(
        int unidadId, string? placa, string? vehiculo, string destino, string? comentario, DateTime ahoraUtc, Guid? requestId = null)
    {
        AsegurarActivo();
        var participacion = _unidades.FirstOrDefault(u => u.UnidadId == unidadId)
            ?? throw new DomainException("La unidad no participa en este evento.");
        if (participacion.Rol == RolUnidadEventoEnum.Principal)
            throw new DomainException("El servicio de grúa lo registra la grúa de apoyo.");
        if (participacion.Rol == RolUnidadEventoEnum.ApoyoSolicitado)
            ConfirmarLlegadaApoyo(unidadId, ahoraUtc);

        var servicio = ServicioGrua.Crear(unidadId, participacion.AgenteId, placa, vehiculo, destino, comentario, ahoraUtc, requestId);
        _serviciosGrua.Add(servicio);
        AgregarHistorial(AccionHistorialEventoEnum.ServicioGrua, ahoraUtc, unidadId, datos: new
        {
            placa = servicio.Placa,
            vehiculo = servicio.Vehiculo,
            destino = servicio.Destino,
            comentario = servicio.Comentario
        });
        return servicio;
    }

    /// <summary>
    /// Cambia el agente que atiende el evento por parte de la unidad (p. ej. el componente se queda
    /// en el lugar mientras el otro agente va a otro evento). Un evento completado ya no cambia.
    /// </summary>
    public void CambiarAgenteUnidad(int unidadId, int agenteId)
    {
        AsegurarActivo();
        if (Estado == EstadoEventoEnum.Completado)
            throw new DomainException("No se puede cambiar el agente de un evento completado.");

        var participacion = _unidades.FirstOrDefault(u => u.UnidadId == unidadId)
            ?? throw new DomainException("La unidad no participa en este evento.");

        var anterior = participacion.AgenteId;
        participacion.CambiarAgente(agenteId);
        if (anterior != agenteId)
            AgregarHistorial(AccionHistorialEventoEnum.AgenteCambiado, null, unidadId,
                datos: new { agenteAnteriorId = anterior, agenteNuevoId = agenteId });
    }

    // ---------------------------------------------------------------- Vehículos y personas

    /// <summary>
    /// Agrega un vehículo involucrado. Devuelve la participación para asociarle personas con
    /// <see cref="AgregarCiudadano"/>. <paramref name="vehiculoHistorico"/> vincula el maestro
    /// cuando la placa ya es conocida; <paramref name="tipoEventoIds"/> son los tipos atendidos a
    /// este vehículo, de entre los del evento.
    /// </summary>
    public EventoVehiculoInfo AgregarVehiculo(
        DatosVehiculo datos,
        Vehiculo? vehiculoHistorico = null,
        IEnumerable<int>? tipoEventoIds = null)
    {
        AsegurarActivo();
        ArgumentNullException.ThrowIfNull(datos);
        if (_vehiculos.Count >= MaxVehiculos)
            throw new DomainException($"No se pueden registrar más de {MaxVehiculos} vehículos en un evento.");
        if (datos.Placa is { } placa && _vehiculos.Any(v => v.Datos.Placa == placa))
            throw new DomainException($"El vehículo con placa '{placa}' ya está registrado en el evento.");

        var tipos = TiposDelEvento(tipoEventoIds, "del vehículo");
        var vehiculo = EventoVehiculoInfo.Crear(datos, vehiculoHistorico);
        _vehiculos.Add(vehiculo);
        foreach (var id in tipos) vehiculo.AgregarTipo(AgregarTipo(id, vehiculo: vehiculo));
        return vehiculo;
    }

    /// <summary>
    /// Agrega una persona involucrada. Conductor y pasajero van en un <paramref name="vehiculo"/>
    /// de este evento (máximo un conductor por vehículo); un peatón, en ninguno.
    /// <paramref name="ciudadano"/> vincula el maestro cuando la persona ya existe;
    /// <paramref name="tipoEventoIds"/> son los tipos atendidos a esta persona, de entre los del evento;
    /// <paramref name="atencion"/>, la atención prehospitalaria. Si la persona es una de las que
    /// <see cref="ReemplazarDatos"/> conservó por tener atención, se actualiza esa misma persona: sin
    /// <paramref name="atencion"/> conserva la que tenía.
    /// </summary>
    public EventoCiudadanoInfo AgregarCiudadano(
        RolCiudadanoEnum rol,
        DatosPersona persona,
        EventoVehiculoInfo? vehiculo = null,
        Ciudadano? ciudadano = null,
        IEnumerable<int>? tipoEventoIds = null,
        AtencionPrehospitalaria? atencion = null)
    {
        AsegurarActivo();
        ArgumentNullException.ThrowIfNull(persona);

        var conservada = _conservadas.FirstOrDefault(c => atencion?.RequestId is { } clave && c.Atencion?.RequestId == clave)
            ?? _conservadas.FirstOrDefault(c => c.EsLaMismaPersona(persona));
        if (conservada is null && _ciudadanos.Count >= MaxCiudadanos)
            throw new DomainException($"No se pueden registrar más de {MaxCiudadanos} personas en un evento.");

        if (persona.Identificacion is { } identificacion
            && _ciudadanos.Any(c => c != conservada && c.Persona.Identificacion == identificacion))
            throw new DomainException($"La persona '{identificacion}' ya está registrada en el evento.");

        if (vehiculo is not null)
        {
            if (!_vehiculos.Contains(vehiculo))
                throw new DomainException("El vehículo de la persona no está registrado en este evento.");
            if (rol == RolCiudadanoEnum.Conductor
                && _ciudadanos.Any(c => c != conservada && c.Rol == RolCiudadanoEnum.Conductor && ReferenceEquals(c.Vehiculo, vehiculo)))
                throw new DomainException($"El vehículo {vehiculo.Datos.Placa ?? "sin placa"} ya tiene un conductor.");
        }

        var tipos = TiposDelEvento(tipoEventoIds, "de la persona");
        EventoCiudadanoInfo participacion;
        if (conservada is not null)
        {
            _conservadas.Remove(conservada);
            conservada.Actualizar(rol, persona, vehiculo, ciudadano);
            participacion = conservada;
        }
        else
        {
            participacion = EventoCiudadanoInfo.Crear(rol, persona, vehiculo, ciudadano);
            _ciudadanos.Add(participacion);
        }

        if (atencion is not null) participacion.RegistrarAtencion(atencion);
        foreach (var id in tipos) participacion.AgregarTipo(AgregarTipo(id, ciudadano: participacion));
        return participacion;
    }

    /// <summary>
    /// La ambulancia registra (o actualiza) la atención prehospitalaria de una persona del evento sin
    /// tocar el resto: es lo que puede hacer una unidad de apoyo, que no completa el evento. La persona
    /// se busca por la clave de la atención y luego por identificación o nombre; si no está, se agrega
    /// sin vehículo con <paramref name="rolNuevo"/>. <paramref name="eventoCiudadanoId"/> indica la persona del evento (p. ej.
    /// uno de los heridos sin identificar del reporte rápido); sin indicarla y sin coincidencia, se usa el primer
    /// paciente desconocido aún sin atención en vez de agregar otro. Se admite en eventos completados (la ambulancia
    /// suele terminar el registro al entregar al paciente, después del cierre de la unidad principal).
    /// </summary>
    public EventoCiudadanoInfo RegistrarAtencion(
        DatosPersona persona,
        AtencionPrehospitalaria atencion,
        Ciudadano? ciudadano = null,
        RolCiudadanoEnum rolNuevo = RolCiudadanoEnum.Paciente,
        int? eventoCiudadanoId = null)
    {
        AsegurarActivo();
        ArgumentNullException.ThrowIfNull(persona);
        ArgumentNullException.ThrowIfNull(atencion);

        var existente = _ciudadanos.FirstOrDefault(c => atencion.RequestId is { } clave && c.Atencion?.RequestId == clave);
        if (existente is null && eventoCiudadanoId is { } indicadoId)
            existente = _ciudadanos.FirstOrDefault(c => c.Id == indicadoId)
                ?? throw new DomainException("La persona indicada no está registrada en este evento.");
        existente ??= _ciudadanos.FirstOrDefault(c => c.EsLaMismaPersona(persona))
            ?? _ciudadanos.FirstOrDefault(c => c.Persona.EsDesconocida && c.Atencion is null && c.Rol == RolCiudadanoEnum.Paciente);
        if (existente is null)
        {
            var nueva = AgregarCiudadano(rolNuevo, persona, ciudadano: ciudadano, atencion: atencion);
            HistorialAtencion(nueva, atencion, agregada: true);
            return nueva;
        }

        // La ambulancia solo completa la identidad de quien estaba registrado como desconocido (p. ej. un
        // paciente que llegó inconsciente); los datos que registró la unidad principal no se pisan.
        if (existente.Persona.EsDesconocida && !persona.EsDesconocida)
        {
            if (persona.Identificacion is { } identificacion
                && _ciudadanos.Any(c => c != existente && c.Persona.Identificacion == identificacion))
                throw new DomainException($"La persona '{identificacion}' ya está registrada en el evento.");
            existente.Actualizar(existente.Rol, persona, existente.Vehiculo, ciudadano);
        }

        existente.RegistrarAtencion(atencion);
        HistorialAtencion(existente, atencion, agregada: false);
        return existente;
    }

    // ---------------------------------------------------------------- Correcciones de la central

    /// <summary>
    /// La central corrige los datos de una persona del evento (identificación, nombre, teléfono...), con
    /// motivo; también con el evento completado. El rol, el vehículo y la atención no cambian. En el
    /// historial queda cada campo con su valor anterior y el nuevo; <paramref name="describir"/> da el
    /// nombre de un catálogo (campo, id) para guardarlo legible. Devuelve false si no cambió nada.
    /// Requiere las personas cargadas.
    /// </summary>
    public bool CorregirPersona(
        int eventoCiudadanoId,
        DatosPersona persona,
        Ciudadano? ciudadano,
        string motivo,
        DateTime ahoraUtc,
        Func<string, int?, string?>? describir = null)
    {
        AsegurarActivo();
        ArgumentNullException.ThrowIfNull(persona);
        AsegurarMotivo(motivo, "la corrección");

        var participacion = _ciudadanos.FirstOrDefault(c => c.Id == eventoCiudadanoId)
            ?? throw new DomainException("La persona indicada no está registrada en este evento.");
        if (persona.Identificacion is { } identificacion
            && _ciudadanos.Any(c => c != participacion && c.Persona.Identificacion == identificacion))
            throw new DomainException($"La persona '{identificacion}' ya está registrada en el evento.");

        var antes = participacion.Persona;
        var cambios = Cambios(describir,
            ("identificacion", antes.Identificacion, persona.Identificacion, null),
            ("nombre", antes.Nombre, persona.Nombre, null),
            ("apellido", antes.Apellido, persona.Apellido, null),
            ("sexo", antes.Sexo, persona.Sexo, null),
            ("telefono", antes.Telefono, persona.Telefono, null),
            ("nacionalidad", antes.NacionalidadId, persona.NacionalidadId, "nacionalidad"),
            ("edad", antes.Edad, persona.Edad, null));
        if (cambios.Count == 0) return false;

        participacion.Actualizar(participacion.Rol, persona, participacion.Vehiculo, ciudadano);
        AgregarHistorial(AccionHistorialEventoEnum.Correccion, ahoraUtc, motivo: motivo, datos: new
        {
            entidad = "persona",
            eventoCiudadanoId,
            rol = participacion.Rol,
            cambios
        });
        return true;
    }

    /// <summary>
    /// La central corrige los datos de un vehículo del evento (placa, tipo, marca, modelo, color), con
    /// motivo; igual que <see cref="CorregirPersona"/>. Requiere los vehículos cargados.
    /// </summary>
    public bool CorregirVehiculo(
        int eventoVehiculoId,
        DatosVehiculo datos,
        Vehiculo? vehiculoHistorico,
        string motivo,
        DateTime ahoraUtc,
        Func<string, int?, string?>? describir = null)
    {
        AsegurarActivo();
        ArgumentNullException.ThrowIfNull(datos);
        AsegurarMotivo(motivo, "la corrección");

        var vehiculo = _vehiculos.FirstOrDefault(v => v.Id == eventoVehiculoId)
            ?? throw new DomainException("El vehículo indicado no está registrado en este evento.");

        var antes = vehiculo.Datos;
        var cambios = Cambios(describir,
            ("placa", antes.Placa, datos.Placa, null),
            ("tipoVehiculo", antes.TipoVehiculoId, datos.TipoVehiculoId, "tipoVehiculo"),
            ("marca", antes.MarcaId, datos.MarcaId, "marca"),
            ("modelo", antes.ModeloId, datos.ModeloId, "modelo"),
            ("color", antes.ColorId, datos.ColorId, "color"),
            ("marcaTexto", antes.MarcaTexto, datos.MarcaTexto, null),
            ("modeloTexto", antes.ModeloTexto, datos.ModeloTexto, null),
            ("colorTexto", antes.ColorTexto, datos.ColorTexto, null));
        if (cambios.Count == 0) return false;

        vehiculo.Corregir(datos, vehiculoHistorico);
        AgregarHistorial(AccionHistorialEventoEnum.Correccion, ahoraUtc, motivo: motivo, datos: new
        {
            entidad = "vehiculo",
            eventoVehiculoId,
            cambios
        });
        return true;
    }

    /// <summary>Un cambio de un campo en una corrección, legible (los catálogos con su nombre).</summary>
    private sealed record CambioCampo(string Campo, object? Antes, object? Despues);

    private static List<CambioCampo> Cambios(
        Func<string, int?, string?>? describir,
        params (string Campo, object? Antes, object? Despues, string? Catalogo)[] campos)
    {
        var cambios = new List<CambioCampo>();
        foreach (var (campo, antes, despues, catalogo) in campos)
        {
            if (Equals(antes, despues)) continue;
            cambios.Add(catalogo is not null && describir is not null
                ? new CambioCampo(campo, describir(catalogo, (int?)antes) ?? antes, describir(catalogo, (int?)despues) ?? despues)
                : new CambioCampo(campo, antes, despues));
        }
        return cambios;
    }

    private static void AsegurarMotivo(string? motivo, string que)
    {
        if (string.IsNullOrWhiteSpace(motivo)) throw new DomainException($"Indique el motivo de {que}.");
    }

    /// <summary>
    /// Agrega una foto o firma ya guardada en el almacenamiento (<paramref name="ubicacion"/> es su
    /// clave). Requiere los ciudadanos, vehículos y evidencias cargados: la persona o el vehículo
    /// indicados deben ser de este evento.
    /// </summary>
    public EventoEvidencia AgregarEvidencia(
        TipoEvidenciaEnum tipo,
        string ubicacion,
        string contentType,
        long tamanoBytes,
        DateTime registradaUtc,
        Guid? requestId = null,
        int? eventoCiudadanoId = null,
        int? eventoVehiculoId = null)
    {
        AsegurarActivo();
        if (_evidencias.Count >= MaxEvidencias)
            throw new DomainException($"No se pueden registrar más de {MaxEvidencias} evidencias en un evento.");

        EventoCiudadanoInfo? ciudadano = null;
        if (eventoCiudadanoId is { } ciudadanoId)
            ciudadano = _ciudadanos.FirstOrDefault(c => c.Id == ciudadanoId)
                ?? throw new DomainException("La persona indicada no está registrada en este evento.");

        EventoVehiculoInfo? vehiculo = null;
        if (eventoVehiculoId is { } vehiculoId)
            vehiculo = _vehiculos.FirstOrDefault(v => v.Id == vehiculoId)
                ?? throw new DomainException("El vehículo indicado no está registrado en este evento.");

        var evidencia = EventoEvidencia.Crear(tipo, ubicacion, contentType, tamanoBytes, registradaUtc, requestId, ciudadano, vehiculo);
        _evidencias.Add(evidencia);
        AgregarHistorial(AccionHistorialEventoEnum.EvidenciaAgregada, registradaUtc,
            datos: new { tipo, requestId, eventoCiudadanoId, eventoVehiculoId, contentType, tamanoBytes });
        return evidencia;
    }

    // ---------------------------------------------------------------- Reglas internas

    /// <summary>Tipos con que se registra el evento (sin duplicados). Al menos uno.</summary>
    private void AgregarTiposGenerales(IEnumerable<int> tipoEventoIds)
    {
        var ids = (tipoEventoIds ?? []).Distinct().ToList();
        if (ids.Count == 0) throw new DomainException("El evento debe tener al menos un tipo de evento.");
        if (ids.Any(id => id <= 0)) throw new DomainException("Hay tipos de evento no válidos.");

        foreach (var id in ids) AgregarTipo(id);
    }

    /// <summary>Tipos de un vehículo o persona, sin duplicados: deben ser tipos de este evento.</summary>
    private List<int> TiposDelEvento(IEnumerable<int>? tipoEventoIds, string de)
    {
        var ids = (tipoEventoIds ?? []).Distinct().ToList();
        var delEvento = TipoEventoIds;
        if (ids.Any(id => !delEvento.Contains(id)))
            throw new DomainException($"Los tipos {de} deben estar entre los tipos del evento.");
        return ids;
    }

    /// <summary>
    /// Agrega la fila del tipo. Si es de un vehículo o persona, la fila general del mismo tipo sobra
    /// (el tipo sigue siendo del evento a través de ellos) y se quita.
    /// </summary>
    private EventoTipoEvento AgregarTipo(int tipoEventoId, EventoVehiculoInfo? vehiculo = null, EventoCiudadanoInfo? ciudadano = null)
    {
        if (vehiculo is not null || ciudadano is not null)
            _tipos.RemoveAll(t => t.EsGeneral && t.TipoEventoId == tipoEventoId);

        var tipo = new EventoTipoEvento(tipoEventoId, vehiculo, ciudadano);
        _tipos.Add(tipo);
        return tipo;
    }

    /// <summary>Cambia el estado y lo deja en el historial (si de verdad cambia).</summary>
    private void CambiarEstado(EstadoEventoEnum nuevo, DateTime? fechaUtc, int? unidadId, string? motivo = null)
    {
        if (Estado == nuevo) return;
        var anterior = Estado;
        Estado = nuevo;
        AgregarHistorial(AccionHistorialEventoEnum.EstadoCambiado, fechaUtc, unidadId, motivo, new { anterior, nuevo });
    }

    private void HistorialAtencion(EventoCiudadanoInfo persona, AtencionPrehospitalaria atencion, bool agregada)
        => AgregarHistorial(AccionHistorialEventoEnum.AtencionRegistrada, null, datos: new
        {
            ciudadanoId = persona.Id > 0 ? persona.Id : (int?)null,
            rol = persona.Rol,
            desconocida = persona.Persona.EsDesconocida,
            atencionRequestId = atencion.RequestId,
            personaAgregada = agregada
        });

    /// <summary>
    /// Agrega una línea al historial. Sin <paramref name="fechaUtc"/>, la hora es la de guardado; quién y
    /// desde dónde lo completa la persistencia con la sesión (<see cref="EventoHistorial.CompletarAutor"/>).
    /// </summary>
    private void AgregarHistorial(
        AccionHistorialEventoEnum accion,
        DateTime? fechaUtc,
        int? unidadId = null,
        string? motivo = null,
        object? datos = null)
        => _historial.Add(EventoHistorial.Crear(accion, fechaUtc, unidadId, motivo, datos));

    private void AsegurarActivo()
    {
        if (!IsActive) throw new DomainException("El evento está anulado.");
    }

    private static DateTime ValidarFecha(DateTime fecha, DateTime ahoraUtc, string descripcion)
    {
        if (fecha.Kind == DateTimeKind.Local) fecha = fecha.ToUniversalTime();
        var utc = DateTime.SpecifyKind(fecha, DateTimeKind.Utc);

        if (utc == default) throw new DomainException($"La fecha {descripcion} es requerida.");
        if (utc > ahoraUtc + ToleranciaReloj) throw new DomainException($"La fecha {descripcion} no puede estar en el futuro.");

        return utc;
    }
    private static string? Normalizar(string? valor, int maxLength, string campo)
    {
        if (string.IsNullOrWhiteSpace(valor)) return null;

        var normalizado = valor.Trim();
        if (normalizado.Length > maxLength)
            throw new DomainException($"El {campo} no puede exceder {maxLength} caracteres.");

        return normalizado;
    }
}
