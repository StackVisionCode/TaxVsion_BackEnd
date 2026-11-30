namespace TaxVision.Signature.Domain.Requests;

/// <summary>Formulario oficial del IRS que parece ser el documento (lista cerrada de <see cref="OfficialFormCatalog"/>).</summary>
public enum OfficialFormHint
{
    /// <summary>Form 1040, 1040-SR o 1040-X: aviso de declaración en papel.</summary>
    Form1040Family = 0,

    /// <summary>Form 8453: no se firma y va por correo; aviso.</summary>
    Form8453 = 1,

    /// <summary>Form 8878 u 8879: solo decide el pie, sin aviso.</summary>
    Form8878Or8879 = 2,
}
