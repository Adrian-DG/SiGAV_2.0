using Application.Contracts;
using Application.Contracts.Authentication;
using Domain.Entities.Historico;
using Domain.Enums;
using Domain.Abstraction;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Infrastructure.Persistance.Interceptors;

/// <summary>
/// Completa los campos de auditoría de toda entidad <see cref="IAuditableMetadata"/>
/// (en SiGAV 1.0 se asignaban a mano en cada repositorio, con UsuarioId = 1).
/// </summary>
public class AuditableEntityInterceptor(ICurrentUserService currentUser, TimeProvider timeProvider) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        ApplyAudit(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        ApplyAudit(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private void ApplyAudit(DbContext? context)
    {
        if (context is null) return;

        // Los registros de auditoría solo pueden insertarse
        var alterado = context.ChangeTracker.Entries<IRegistroInmutable>()
            .FirstOrDefault(e => e.State is EntityState.Modified or EntityState.Deleted);
        if (alterado is not null)
            throw new InvalidOperationException(
                $"'{alterado.Metadata.ClrType.Name}' es un registro de auditoría inmutable: no puede modificarse ni eliminarse.");

        var ahoraUtc = timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        // Historial de eventos: quién y desde dónde, con la sesión que guarda (el dominio no la conoce)
        var origen = currentUser.TipoSesion switch
        {
            TiposSesion.Web => OrigenCambioEnum.Web,
            TiposSesion.Movil => OrigenCambioEnum.App,
            _ => OrigenCambioEnum.Sistema
        };
        foreach (var entry in context.ChangeTracker.Entries<EventoHistorial>().Where(e => e.State == EntityState.Added))
            entry.Entity.CompletarAutor(origen, currentUser.UserId, currentUser.AgenteId, currentUser.UnidadId, ahoraUtc);

        foreach (var entry in context.ChangeTracker.Entries<IAuditableMetadata>())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    entry.Entity.CreatedAt = ahoraUtc;
                    entry.Entity.CreatedBy = userId;
                    break;
                case EntityState.Modified:
                    entry.Entity.UpdatedAt = ahoraUtc;
                    entry.Entity.UpdatedBy = userId;
                    break;
            }
        }
    }
}
