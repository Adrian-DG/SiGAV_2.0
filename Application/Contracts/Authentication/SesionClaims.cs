namespace Application.Contracts.Authentication;

/// <summary>
/// Nombres de los claims que viajan en el JWT. Se usan tal cual (sin el mapeo a
/// ClaimTypes de .NET) tanto al emitir como al validar el token.
/// </summary>
public static class SesionClaims
{
    // Estándar (RFC 7519)
    public const string Subject = "sub";
    public const string TokenId = "jti";
    public const string Name = "name";
    public const string Audience = "aud";
    public const string IssuedAt = "iat";

    /// <summary>Tipo de sesión: <see cref="TiposSesion.Web"/> o <see cref="TiposSesion.Movil"/>.</summary>
    public const string TipoSesion = "sesion";
    public const string NombreCompleto = "nombre";
    public const string Rango = "rango";

    // Sesión web (front desk)
    public const string Permiso = "permission";
    public const string DepartamentoId = "departamentoId";
    public const string Institucion = "institucion";

    // Sesión móvil (unidad en campo)
    public const string UnidadId = "unidadId";
    public const string Ficha = "ficha";
    /// <summary>AreaOperativaEnum del agente (6 = PreHospitalaria): qué formularios muestra la app.</summary>
    public const string AreaOperativa = "area";
    /// <summary>"true" si el agente tiene acceso total (ve todos los formularios de la app).</summary>
    public const string AccesoTotal = "accesoTotal";
    /// <summary>Minutos entre envíos automáticos de los eventos que siguen en el teléfono (AppMovil).</summary>
    public const string EnvioAutomaticoEventosMinutos = "envioEventosMin";

    // Componente: segundo agente que opera la unidad (opcional)
    public const string ComponenteId = "componenteId";
    public const string ComponenteIdentificacion = "componenteCedula";
    public const string ComponenteNombre = "componenteNombre";
    public const string ComponenteRango = "componenteRango";
    public const string ComponenteInstitucion = "componenteInstitucion";
    public const string ComponenteAreaOperativa = "componenteArea";
}

public static class TiposSesion
{
    public const string Web = "web";
    public const string Movil = "movil";
}

/// <summary>
/// Políticas de autorización disponibles para los controladores.
/// </summary>
public static class SesionPolicies
{
    /// <summary>Solo usuarios de la aplicación web (front desk).</summary>
    public const string Web = "SesionWeb";

    /// <summary>Solo unidades de la app móvil.</summary>
    public const string Movil = "SesionMovil";

    /// <summary>Cualquier sesión válida, web o móvil.</summary>
    public const string Operativa = "SesionOperativa";

    private const string PrefijoPermiso = "Permiso:";

    /// <summary>Política de un permiso de <see cref="Permisos"/>: sesión web que tenga ese permiso.</summary>
    public static string ConPermiso(string permiso) => PrefijoPermiso + permiso;

    /// <summary>Lee de vuelta una política de <see cref="ConPermiso"/> (para documentarla en OpenAPI).</summary>
    public static bool EsDePermiso(string politica, out string permiso)
    {
        var esPermiso = politica.StartsWith(PrefijoPermiso, StringComparison.Ordinal);
        permiso = esPermiso ? politica[PrefijoPermiso.Length..] : string.Empty;
        return esPermiso;
    }
}
