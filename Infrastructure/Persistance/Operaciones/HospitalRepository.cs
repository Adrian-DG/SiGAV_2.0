using Domain.Entities.Misc;
using Domain.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Persistance.Operaciones;

public class HospitalRepository(SiGAVContext context) : IHospitalRepository
{
    public Task<Hospital?> GetByIdAsync(int id, CancellationToken cancellationToken = default)
        => context.Hospitales.FirstOrDefaultAsync(h => h.Id == id, cancellationToken);

    /// <summary>
    /// Como en ZonaRepository: se compara en .NET para no depender de la intercalación (collation) de la
    /// base; el largo acota las candidatas.
    /// </summary>
    public async Task<bool> ExisteNombreAsync(string nombre, int? excluirId = null, CancellationToken cancellationToken = default)
    {
        var candidatos = await context.Hospitales
            .Where(h => h.Nombre.Length == nombre.Length && (excluirId == null || h.Id != excluirId))
            .Select(h => h.Nombre)
            .ToListAsync(cancellationToken);
        return candidatos.Any(n => string.Equals(n, nombre, StringComparison.CurrentCultureIgnoreCase));
    }

    public void Add(Hospital hospital) => context.Hospitales.Add(hospital);
}
