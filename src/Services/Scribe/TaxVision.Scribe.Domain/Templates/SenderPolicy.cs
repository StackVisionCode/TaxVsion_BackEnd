namespace TaxVision.Scribe.Domain.Templates;

/// <summary>
/// Por dónde puede salir el correo de una clave (SCR-004). Viaja como texto en el render y en el pedido de envío;
/// el carril real lo decide Postmaster con esta política, el derecho de la oficina y su buzón.
/// </summary>
public enum SenderPolicy
{
    /// <summary>Identidad, seguridad y avisos de la plataforma: siempre el sistema con su marca.</summary>
    SystemOnly,

    /// <summary>Enlaces a firma, documentos, formularios, citas y reuniones: el sistema con la marca de la oficina.</summary>
    SystemBranded,

    /// <summary>Correo de la oficina a su cliente: su buzón si tiene derecho y conexión; si no, el sistema.</summary>
    OfficePreferred,
}
