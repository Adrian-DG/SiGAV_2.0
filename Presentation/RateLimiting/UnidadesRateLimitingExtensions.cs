using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Application.Contracts.Authentication;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Presentation.RateLimiting;

/// <summary>
/// Limita las solicitudes de las unidades (token con sesion = movil) para que no saturen la API.
/// Cada unidad tiene su propio cupo; web y anónimos pasan sin límite.
/// </summary>
public static class UnidadesRateLimitingExtensions
{
    /// <summary>Política adicional para el reporte de posición: <c>[EnableRateLimiting(UnidadesRateLimitingExtensions.PosicionPolicy)]</c>.</summary>
    public const string PosicionPolicy = "UnidadPosicion";

    public static IServiceCollection AddUnidadesRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<UnidadesRateLimitingOptions>()
            .Bind(configuration.GetSection(UnidadesRateLimitingOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            // Límite general: aplica a cualquier endpoint (también al negotiate de SignalR)
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                var opciones = Opciones(context);
                if (!opciones.Enabled || ClaveUnidad(context.User) is not { } clave)
                    return RateLimitPartition.GetNoLimiter(string.Empty);

                return RateLimitPartition.GetTokenBucketLimiter(clave, _ => new TokenBucketRateLimiterOptions
                {
                    TokenLimit = opciones.TokenLimit,
                    TokensPerPeriod = opciones.TokensPerPeriod,
                    ReplenishmentPeriod = TimeSpan.FromSeconds(opciones.ReplenishmentPeriodSeconds),
                    QueueLimit = 0,
                    AutoReplenishment = true
                });
            });

            // Reporte de posición: la app lo manda cada ~30 s; más que eso es un cliente desbocado
            options.AddPolicy(PosicionPolicy, context =>
            {
                var opciones = Opciones(context);
                if (!opciones.Enabled || ClaveUnidad(context.User) is not { } clave)
                    return RateLimitPartition.GetNoLimiter(string.Empty);

                return RateLimitPartition.GetSlidingWindowLimiter(clave, _ => new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = opciones.PosicionPermitLimit,
                    Window = TimeSpan.FromSeconds(opciones.PosicionWindowSeconds),
                    SegmentsPerWindow = 6,
                    QueueLimit = 0,
                    AutoReplenishment = true
                });
            });

            options.OnRejected = async (rejected, cancellationToken) =>
            {
                var context = rejected.HttpContext;
                if (rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.Response.Headers.RetryAfter =
                        ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                context.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger(typeof(UnidadesRateLimitingExtensions))
                    .LogWarning("Límite de solicitudes excedido por {Unidad} en {Metodo} {Ruta}",
                        ClaveUnidad(context.User), context.Request.Method, context.Request.Path);

                // Mismo formato { message, errors } que ApiExceptionHandler
                await context.Response.WriteAsJsonAsync(new
                {
                    message = "La unidad está enviando demasiadas solicitudes. Intente de nuevo en unos segundos.",
                    errors = (object?)null
                }, cancellationToken);
            };
        });

        return services;
    }

    private static UnidadesRateLimitingOptions Opciones(HttpContext context)
        => context.RequestServices.GetRequiredService<IOptionsMonitor<UnidadesRateLimitingOptions>>().CurrentValue;

    /// <summary>
    /// Clave de la partición: la unidad del token móvil (una sesión por unidad), o el agente si faltara.
    /// Null para sesiones web, anónimas o con token inválido (esas no se limitan aquí).
    /// </summary>
    private static string? ClaveUnidad(ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated != true
            || user.FindFirst(SesionClaims.TipoSesion)?.Value != TiposSesion.Movil)
            return null;

        if (user.FindFirst(SesionClaims.UnidadId)?.Value is { Length: > 0 } unidadId) return $"unidad:{unidadId}";
        if (user.FindFirst(SesionClaims.Subject)?.Value is { Length: > 0 } agenteId) return $"agente:{agenteId}";
        return null;
    }
}
