using TaxVision.Scribe.Application.Rendering;

namespace TaxVision.Scribe.Application.Branding;

/// <summary>
/// HTML de la vista previa: el CRM lo pinta en un <c>iframe</c> con <c>sandbox</c> y <c>srcdoc</c>. <c>Images</c> dice
/// qué archivo de marca es cada <c>cid:</c> (en el correo real va adjunto; en la vista previa el CRM lo pide por URL).
/// </summary>
public sealed record EmailPreviewResponse(
    string Subject,
    string Html,
    string? SenderPolicy,
    IReadOnlyList<EmailPreviewImage> Images
)
{
    public static EmailPreviewResponse From(RenderedContent rendered) =>
        new(
            rendered.Subject,
            rendered.Html,
            rendered.SenderPolicy,
            rendered.InlineAssets.Select(a => new EmailPreviewImage(a.ContentId, a.CloudStorageFileId)).ToList()
        );
}

/// <summary>Imagen <c>cid:{ContentId}</c> del correo y el archivo de marca que la sirve.</summary>
public sealed record EmailPreviewImage(string ContentId, Guid FileId);
