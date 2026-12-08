using Domain.Entities.Operaciones;
using Domain.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Persistance.Operaciones;

public class UnidadRepository(SiGAVContext context) : IUnidadRepository
{
    public Task<Unidad?> GetByIdAsync(int id, CancellationToken cancellationToken = default)
        => context.Unidades.FirstOrDefaultAsync(u => u.Id == id, cancellationToken);

    public Task<Unidad?> GetConDenominacionAsync(int id, CancellationToken cancellationToken = default)
        => context.Unidades
            .Include(u => u.Denominacion)
            .FirstOrDefaultAsync(u => u.Id == id, cancellationToken);

    public Task<Unidad?> GetByFichaAsync(string ficha, CancellationToken cancellationToken = default)
        => context.Unidades.FirstOrDefaultAsync(u => u.Ficha == ficha, cancellationToken);

    public Task<bool> ExisteFichaAsync(string ficha, int? excluirUnidadId = null, CancellationToken cancellationToken = default)
        => context.Unidades.AnyAsync(u => u.Ficha.ToUpper() == ficha.ToUpper() && (excluirUnidadId == null || u.Id != excluirUnidadId), cancellationToken);

    public Task<List<Unidad>> GetActivasConDenominacionAsync(int denominacionId, CancellationToken cancellationToken = default)
        => context.Unidades.Where(u => u.DenominacionId == denominacionId && u.IsActive).ToListAsync(cancellationToken);

    public Task<List<Unidad>> GetByFichasAsync(IReadOnlyCollection<string> fichas, CancellationToken cancellationToken = default)
    {
        var mayusculas = fichas.Select(f => f.ToUpperInvariant()).Distinct().ToList();
        return context.Unidades.Where(u => mayusculas.Contains(u.Ficha.ToUpper())).ToListAsync(cancellationToken);
    }

    public Task<List<Unidad>> GetActivasConDenominacionesAsync(IReadOnlyCollection<int> denominacionIds, CancellationToken cancellationToken = default)
        => context.Unidades
            .Where(u => u.IsActive && u.DenominacionId != null && denominacionIds.Contains(u.DenominacionId.Value))
            .ToListAsync(cancellationToken);

    public void Add(Unidad unidad) => context.Unidades.Add(unidad);

    // UPDATE condicional: la base serializa las dos escrituras, así que de dos logins a la vez solo uno
    // encuentra la fila libre
    public async Task<bool> ReservarSesionMovilAsync(int unidadId, int agenteId, DateTime ahoraUtc, CancellationToken cancellationToken = default)
    {
        var vencidaAntesDe = ahoraUtc - Unidad.VigenciaReservaSesion;
        var filas = await context.Unidades
            .Where(u => u.Id == unidadId
                && (u.SesionMovilAgenteId == null
                    || u.SesionMovilAgenteId == agenteId
                    || u.SesionMovilIniciadaUtc == null
                    || u.SesionMovilIniciadaUtc <= vencidaAntesDe))
            .ExecuteUpdateAsync(s => s
                .SetProperty(u => u.SesionMovilAgenteId, agenteId)
                .SetProperty(u => u.SesionMovilIniciadaUtc, ahoraUtc), cancellationToken);
        return filas == 1;
    }

    public Task LiberarSesionMovilAsync(int unidadId, int? agenteId = null, CancellationToken cancellationToken = default)
        => context.Unidades
            .Where(u => u.Id == unidadId && u.SesionMovilAgenteId != null && (agenteId == null || u.SesionMovilAgenteId == agenteId))
            .ExecuteUpdateAsync(s => s
                .SetProperty(u => u.SesionMovilAgenteId, (int?)null)
                .SetProperty(u => u.SesionMovilIniciadaUtc, (DateTime?)null), cancellationToken);
}
