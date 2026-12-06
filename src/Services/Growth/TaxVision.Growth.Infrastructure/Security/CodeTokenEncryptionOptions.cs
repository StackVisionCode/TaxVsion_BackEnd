namespace TaxVision.Growth.Infrastructure.Security;

public sealed class CodeTokenEncryptionOptions
{
    public const string SectionName = "Growth:Codes:TokenEncryption";

    /// <summary>Base64 de 32 bytes. Sin valor, la clave se deriva del pepper de hash de códigos.</summary>
    public string? Key { get; init; }
}
