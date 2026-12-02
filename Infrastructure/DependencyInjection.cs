using Infrastructure.Persistance.Calidad;
using Application.Contracts;
using Infrastructure.Almacenamiento;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Application.Contracts.Authentication;
using Domain.Repositories;
using Infrastructure.Authentication;
using Infrastructure.Helpers;
using Infrastructure.HojasCalculo;
using Infrastructure.Identity;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Infrastructure.Persistance;
using Infrastructure.Persistance.Authentication;
using Infrastructure.Persistance.Historico;
using Infrastructure.Persistance.Interceptors;
using Infrastructure.Persistance.Operaciones;
using Infrastructure.Persistance.Seeding;
using Infrastructure.Reportes;
using Infrastructure.Services;

namespace Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration, IWebHostEnvironment environment)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUserService, CurrentUserService>();
        services.AddScoped<AuditableEntityInterceptor>();
        // Requiere IMonitorTiempoReal (lo registra Presentation, junto a los hubs de SignalR)
        services.AddScoped<CambiosTiempoRealInterceptor>();


        services.AddDbContext<SiGAVContext>((sp, opt) =>
        {
            var connectionString = environment.IsProduction()
                ? configuration.GetConnectionString("ProductionConnection")
                : configuration.GetConnectionString("DevelopmentConnection");

            opt.UsarSqlServer(connectionString);
            opt.AddInterceptors(
                sp.GetRequiredService<AuditableEntityInterceptor>(),
                sp.GetRequiredService<CambiosTiempoRealInterceptor>());
            opt.EnableDetailedErrors();
        });

        //services.AddDbContext<SiGAVContext>((sp, opt) =>
        //{
        //    var connectionString = environment.IsProduction()
        //        ? configuration.GetConnectionString("ProductionConnection")
        //        : configuration.GetConnectionString("DevelopmentConnection");

        //    opt.UsarSqlite(connectionString);
        //    opt.AddInterceptors(sp.GetRequiredService<AuditableEntityInterceptor>());
        //    opt.EnableDetailedErrors();
        //});
    

        // Mismo contexto por request: escritura (IUnitOfWork + repositorios) y lectura (Queries)
        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<SiGAVContext>());
        services.AddScoped<IReadDbContext>(sp => sp.GetRequiredService<SiGAVContext>());

        services.AddIdentityCore<AppUser>()
            .AddRoles<AppPermission>()
            .AddEntityFrameworkStores<SiGAVContext>();

        services.AddJwtAuthentication(configuration);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IJwtBearerHelper, JwtBearerHelper>();
        services.AddScoped<IAuthRepository, AuthRepository>();
        services.AddScoped<IUsuariosRepository, UsuariosRepository>();

        // Repositorios del dominio (lado de escritura). La lectura la hacen las Queries con IReadDbContext.
        services.AddScoped<IUnidadRepository, UnidadRepository>();
        services.AddScoped<IUnidadPosicionRepository, UnidadPosicionRepository>();
        services.AddScoped<IDenominacionRepository, DenominacionRepository>();
        services.AddScoped<IZonaRepository, ZonaRepository>();
        services.AddScoped<IHospitalRepository, HospitalRepository>();
        services.AddScoped<IAgenteRepository, AgenteRepository>();
        services.AddScoped<IEventoRepository, EventoRepository>();
        services.AddScoped<IHistoricoRepository, HistoricoRepository>();
        services.AddScoped<IEncuestaRepository, EncuestaRepository>();
        services.AddScoped<IEvaluacionCalidadRepository, EvaluacionCalidadRepository>();

        // Cargas masivas desde Excel y sus plantillas
        services.AddSingleton<IHojaCalculo, HojaCalculoXlsx>();

        // Formulario de asistencia de un evento en PDF (QuestPDF)
        services.AddSingleton<IReporteAsistencia, ReporteAsistenciaPdf>();

        // Archivos de las evidencias (fuera de la base de datos)
        services.AddAlmacenamiento(configuration, environment);

        // Carga inicial (catálogos, administrador y datos de prueba) al arrancar
        services.AddSeeding(configuration);

        return services;
    }
}
