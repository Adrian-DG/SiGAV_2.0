using System.ComponentModel.DataAnnotations;

namespace Infrastructure.Authentication;

/// <summary>
/// Parámetros de la app móvil que viajan en el token de la unidad al iniciar sesión (sección "AppMovil";
/// en un contenedor, p. ej. la variable de entorno AppMovil__EnvioAutomaticoEventosMinutos). Un cambio
/// llega a cada unidad con su próximo inicio de sesión.
/// </summary>
public class AppMovilOptions
{
    public const string SectionName = "AppMovil";

    /// <summary>
    /// Cada cuántos minutos la app envía sola los eventos cerrados que siguen en el teléfono y reintenta los
    /// que fallaron (sin red, timeout o servidor caído).
    /// </summary>
    [Range(1, 720)] public int EnvioAutomaticoEventosMinutos { get; set; } = 10;
}
