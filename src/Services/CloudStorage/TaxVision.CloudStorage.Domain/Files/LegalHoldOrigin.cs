namespace TaxVision.CloudStorage.Domain.Files;

/// <summary>PC-05: quién puso el legal hold. Solo ese origen lo quita.</summary>
public enum LegalHoldOrigin
{
    Firm,
    TaxOffix,
    Dmca,
}
