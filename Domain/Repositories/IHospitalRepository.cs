using Domain.Entities.Misc;

namespace Domain.Repositories;

/// <summary>Catálogo de centros de salud (lado de escritura).</summary>
public interface IHospitalRepository
{
    /// <summary>Hospital activo o no.</summary>
    Task<Hospital?> GetByIdAsync(int id, CancellationToken cancellationToken = default);

    /// <summary>Entre todos los hospitales (activos o no), sin distinguir mayúsculas.</summary>
    Task<bool> ExisteNombreAsync(string nombre, int? excluirId = null, CancellationToken cancellationToken = default);

    void Add(Hospital hospital);
}
