namespace Domain.Enums;

/// <summary>
/// Tipo de unidad de apoyo que pide la unidad en campo. Lo define el nivel de la denominación
/// (<see cref="Entities.Operaciones.NivelDenominacion.EsAmbulancia"/> / <see cref="Entities.Operaciones.NivelDenominacion.EsGrua"/>).
/// La ambulancia la designa Prehospitalaria; la grúa, el call center (R5).
/// </summary>
public enum TipoApoyoEnum
{
    Ambulancia = 1,
    Grua = 2
}
