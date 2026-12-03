using Domain.Abstraction;
using Domain.Enums;

namespace Domain.Entities.Operaciones;

/// <summary>
/// Catálogo de niveles de denominación (antes TipoUnidad): Encargado Regional, Encargado de
/// Tramo, Móvil, Motorizada, Ambulancia... Pertenece a la denominación, no a la ficha.
/// </summary>
public class NivelDenominacion : NamedMetadata
{
    public JerarquiaEnum Jerarquia { get; set; } = JerarquiaEnum.Unidad;

    /// <summary>
    /// Reemplaza la lista fija de Ids de ambulancia de SiGAV 1.0 (6, 14 y 15).
    /// </summary>
    public bool EsAmbulancia { get; set; }

    /// <summary>Unidades de este nivel van como apoyo de grúa (las designa el call center).</summary>
    public bool EsGrua { get; set; }

    public bool EsEncargado => Jerarquia != JerarquiaEnum.Unidad;

    /// <summary>Tipo de apoyo que presta una unidad de este nivel, o null si no es una unidad de apoyo.</summary>
    public TipoApoyoEnum? TipoApoyo => EsAmbulancia ? TipoApoyoEnum.Ambulancia : EsGrua ? TipoApoyoEnum.Grua : null;
}
