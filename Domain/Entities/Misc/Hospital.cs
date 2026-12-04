using Domain.Abstraction;
using Domain.Exceptions;

namespace Domain.Entities.Misc;

/// <summary>
/// Centro de salud que recibe a los pacientes trasladados por las ambulancias (Hospital en SiGAV 1.0,
/// que lo agrupaba por RegionMacro; aquí se ubica por provincia, de la que se deriva la región).
/// </summary>
public class Hospital : NamedMetadata
{
    public const int NombreMaxLength = 150;

    /// <summary>Provincia donde está el centro (opcional: permite ofrecer primero los cercanos).</summary>
    public int? ProvinciaId { get; set; }
    public virtual Provincia? Provincia { get; set; }

    /// <summary>Alta desde front desk: queda activo. La unicidad del nombre la valida la aplicación.</summary>
    public static Hospital Crear(string nombre, int? provinciaId)
    {
        var hospital = new Hospital { Nombre = string.Empty, IsActive = true };
        hospital.Actualizar(nombre, provinciaId);
        return hospital;
    }

    public void Actualizar(string nombre, int? provinciaId)
    {
        var normalizado = string.Join(' ', (nombre ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (normalizado.Length == 0) throw new DomainException("El nombre del centro de salud es requerido.");
        if (normalizado.Length > NombreMaxLength)
            throw new DomainException($"El nombre del centro de salud no puede exceder {NombreMaxLength} caracteres.");
        if (provinciaId is <= 0) throw new DomainException("La provincia no es válida.");

        Nombre = normalizado;
        // Si cambia la provincia, la navegación cargada deja de corresponder
        if (Provincia?.Id != provinciaId) Provincia = null;
        ProvinciaId = provinciaId;
    }

    /// <summary>Un centro desactivado deja de ofrecerse para nuevos traslados; los registrados lo conservan.</summary>
    public void CambiarEstado(bool activo) => IsActive = activo;
}
