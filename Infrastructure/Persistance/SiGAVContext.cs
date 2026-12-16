using Application.Contracts;
using Application.Exceptions;
using Infrastructure.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Domain.Entities.Calidad;
using Domain.Entities.Misc;
using Domain.Entities.Historico;
using Domain.Entities.Operaciones;
using Domain.Repositories;

namespace Infrastructure.Persistance;

public class SiGAVContext(DbContextOptions<SiGAVContext> options) : IdentityDbContext<AppUser, AppPermission, int>(options), IUnitOfWork, IReadDbContext
{
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        // El mapeo de cada entidad vive en Persistance/Configurations (IEntityTypeConfiguration<T>);
        // el dominio no conoce la base de datos.
        builder.ApplyConfigurationsFromAssembly(typeof(SiGAVContext).Assembly);

        RestringirBorradoEnCascada(builder);
    }

    /// <summary>
    /// Guardado de los casos de uso (Application solo conoce IUnitOfWork, no EF): las violaciones de
    /// restricciones se traducen a excepciones de aplicación para responder 409/400 en lugar de 500.
    /// </summary>
    async Task<int> IUnitOfWork.SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConcurrencyException("Otro usuario modificó el registro al mismo tiempo. Actualice y vuelva a intentar.", ex);
        }
        catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex))
        {
            throw new DuplicateKeyException("El registro ya existe (se intentó guardar un valor duplicado).", ex);
        }
        catch (DbUpdateException ex) when (DatabaseErrors.IsForeignKeyViolation(ex))
        {
            throw new InvalidReferenceException("Uno o más datos hacen referencia a registros que no existen.", ex);
        }
    }

    /// <summary>
    /// Todas las fechas con hora del modelo se guardan en UTC. Los proveedores (SQL Server
    /// incluido) las devuelven con Kind = Unspecified; aquí se marcan como UTC al leer para que
    /// se serialicen con "Z" y no se interpreten como hora local.
    /// </summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<UtcDateTimeConverter>();
    }

    private sealed class UtcDateTimeConverter() : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Utc ? v : DateTime.SpecifyKind(v.ToUniversalTime(), DateTimeKind.Utc),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    /// <summary>
    /// Borrar un catálogo o maestro del dominio (provincia, agente, unidad, color...) nunca debe
    /// arrastrar datos operativos: por convención EF pone Cascade en toda FK requerida. Aquí se
    /// cambia a Restrict salvo que la configuración lo declare explícitamente (colecciones propias
    /// de un agregado, como las unidades de un evento). Evita además las rutas de cascada múltiples
    /// que SQL Server rechaza.
    /// </summary>
    private static void RestringirBorradoEnCascada(ModelBuilder builder)
    {
        var foreignKeys = builder.Model.GetEntityTypes()
            .SelectMany(e => e.GetForeignKeys())
            .Where(fk => !fk.IsOwnership
                && fk.DeleteBehavior == DeleteBehavior.Cascade
                && fk.PrincipalEntityType.ClrType.Namespace?.StartsWith("Domain.", StringComparison.Ordinal) == true
                && ((IConventionForeignKey)fk).GetDeleteBehaviorConfigurationSource() != ConfigurationSource.Explicit);

        foreach (var foreignKey in foreignKeys.ToList())
            foreignKey.DeleteBehavior = DeleteBehavior.Restrict;
    }

    #region Entities

    // Misc
    public DbSet<TipoVehiculo> TipoVehiculos { get; set; }
    public DbSet<Domain.Entities.Misc.Color> Colores { get; set; }
    public DbSet<PrefijoPlaca> PrefijosPlaca { get; set; }
    public DbSet<Marca> Marcas { get; set; }
    public DbSet<Modelo> Modelos { get; set; }
    public DbSet<Provincia> Provincias { get; set; }
    public DbSet<Municipio> Municipios { get; set; }
    public DbSet<Nacionalidad> Nacionalidades { get; set; }
    public DbSet<Hospital> Hospitales { get; set; }
    public DbSet<Rango> Rangos { get; set; }
    public DbSet<Departamento> Departamentos { get; set; }
    
    // Historico
    public DbSet<Ciudadano> Ciudadanos { get; set; }
    public DbSet<Vehiculo>  Vehiculos { get; set; }
    public DbSet<EventoHistorial> EventosHistorial { get; set; }
    
    // Operaciones
    public DbSet<TipoEvento> TipoEventos { get; set; }
    public DbSet<TipoCierre> TiposCierre { get; set; }
    public DbSet<Evento> Eventos { get; set; }
    public DbSet<EventoCiudadanoInfo> EventoCiudadanos { get; set; }
    public DbSet<EventoVehiculoInfo> EventoVehiculos { get; set; }
    public DbSet<EventoUnidadInfo> EventoUnidades { get; set; }
    public DbSet<Agente> Agentes { get; set; }
    public DbSet<NivelDenominacion> NivelesDenominacion { get; set; }
    public DbSet<Unidad> Unidades { get; set; }
    public DbSet<Denominacion> Denominaciones { get; set; }
    public DbSet<DenominacionRegion> DenominacionRegiones { get; set; }
    public DbSet<DenominacionTramo> DenominacionTramos { get; set; }
    public DbSet<EventoTipoEvento> EventoTiposEvento { get; set; }
    public DbSet<EventoEvidencia> EventoEvidencias { get; set; }
    public DbSet<SolicitudApoyo> SolicitudesApoyo { get; set; }
    public DbSet<ServicioGrua> ServiciosGrua { get; set; }
    public DbSet<HistorialDenominacionUnidad> HistorialDenominaciones { get; set; }
    public DbSet<UnidadPosicion> UnidadPosiciones { get; set; }
    public DbSet<Flota> Flotas { get; set; }
    public DbSet<Tramo> Tramos { get; set; }
    public DbSet<Zona> Zonas { get; set; }

    // Calidad
    public DbSet<Encuesta> Encuestas { get; set; }
    public DbSet<EvaluacionCalidad> EvaluacionesCalidad { get; set; }

    #endregion

    #region Lectura (IReadDbContext)

    // Sin seguimiento: lo que se lee para una Query no puede terminar guardándose por accidente
    IQueryable<Provincia> IReadDbContext.Provincias => Provincias.AsNoTracking();
    IQueryable<Municipio> IReadDbContext.Municipios => Municipios.AsNoTracking();
    IQueryable<Nacionalidad> IReadDbContext.Nacionalidades => Nacionalidades.AsNoTracking();
    IQueryable<Hospital> IReadDbContext.Hospitales => Hospitales.AsNoTracking();
    IQueryable<Rango> IReadDbContext.Rangos => Rangos.AsNoTracking();
    IQueryable<Departamento> IReadDbContext.Departamentos => Departamentos.AsNoTracking();
    IQueryable<TipoVehiculo> IReadDbContext.TiposVehiculo => TipoVehiculos.AsNoTracking();
    IQueryable<Marca> IReadDbContext.Marcas => Marcas.AsNoTracking();
    IQueryable<Modelo> IReadDbContext.Modelos => Modelos.AsNoTracking();
    IQueryable<Domain.Entities.Misc.Color> IReadDbContext.Colores => Colores.AsNoTracking();
    IQueryable<PrefijoPlaca> IReadDbContext.PrefijosPlaca => PrefijosPlaca.AsNoTracking();
    IQueryable<Ciudadano> IReadDbContext.Ciudadanos => Ciudadanos.AsNoTracking();
    IQueryable<Vehiculo> IReadDbContext.Vehiculos => Vehiculos.AsNoTracking();
    IQueryable<Zona> IReadDbContext.Zonas => Zonas.AsNoTracking();
    IQueryable<Tramo> IReadDbContext.Tramos => Tramos.AsNoTracking();
    IQueryable<NivelDenominacion> IReadDbContext.NivelesDenominacion => NivelesDenominacion.AsNoTracking();
    IQueryable<Denominacion> IReadDbContext.Denominaciones => Denominaciones.AsNoTracking();
    IQueryable<Unidad> IReadDbContext.Unidades => Unidades.AsNoTracking();
    IQueryable<HistorialDenominacionUnidad> IReadDbContext.HistorialDenominaciones => HistorialDenominaciones.AsNoTracking();
    IQueryable<UnidadPosicion> IReadDbContext.UnidadPosiciones => UnidadPosiciones.AsNoTracking();
    IQueryable<Agente> IReadDbContext.Agentes => Agentes.AsNoTracking();
    IQueryable<TipoEvento> IReadDbContext.TiposEvento => TipoEventos.AsNoTracking();
    IQueryable<TipoCierre> IReadDbContext.TiposCierre => TiposCierre.AsNoTracking();
    IQueryable<Evento> IReadDbContext.Eventos => Eventos.AsNoTracking();
    IQueryable<EventoTipoEvento> IReadDbContext.EventoTiposEvento => EventoTiposEvento.AsNoTracking();
    IQueryable<EventoUnidadInfo> IReadDbContext.EventoUnidades => EventoUnidades.AsNoTracking();
    IQueryable<EventoCiudadanoInfo> IReadDbContext.EventoCiudadanos => EventoCiudadanos.AsNoTracking();
    IQueryable<EventoVehiculoInfo> IReadDbContext.EventoVehiculos => EventoVehiculos.AsNoTracking();
    IQueryable<SolicitudApoyo> IReadDbContext.SolicitudesApoyo => SolicitudesApoyo.AsNoTracking();
    IQueryable<ServicioGrua> IReadDbContext.ServiciosGrua => ServiciosGrua.AsNoTracking();
    IQueryable<EventoHistorial> IReadDbContext.EventosHistorial => EventosHistorial.AsNoTracking();
    IQueryable<Encuesta> IReadDbContext.Encuestas => Encuestas.AsNoTracking();
    IQueryable<EvaluacionCalidad> IReadDbContext.EvaluacionesCalidad => EvaluacionesCalidad.AsNoTracking();
    IQueryable<UsuarioLectura> IReadDbContext.Usuarios => Users.AsNoTracking().Select(u => new UsuarioLectura { Id = u.Id, UserName = u.UserName });

    #endregion
}