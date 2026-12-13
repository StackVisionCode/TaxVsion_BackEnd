using BuildingBlocks.Infrastructure.Email;
using MimeKit;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Application.Sending;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Domain.ValueObjects;

namespace TaxVision.Postmaster.Infrastructure.Sending;

/// <summary>
/// Arma el <see cref="MimeMessage"/> final a partir de un <see cref="SentMessage"/> ya resuelto.
/// Extraído de <c>SmtpEmailSender</c> (Fase 3) para que Fase 5 pueda reutilizarlo con
/// <see cref="InlineAssetBytes"/> reales (logos vía CID) sin duplicar la construcción del cuerpo.
/// Cuando hay imágenes inline, MimeKit arma automáticamente un <c>multipart/related</c>.
/// </summary>
public static class MimeMessageBuilder
{
    public const string CorrelationHeaderName = "X-TaxVision-Message-Id";

    public static MimeMessage Build(
        SentMessage message,
        RenderedContent content,
        ResolvedEmailProvider provider,
        IReadOnlyList<InlineAssetBytes> inlineAssets,
        IReadOnlyList<OutboundAttachmentBytes> attachments
    )
    {
        var mimeMessage = new MimeMessage();
        mimeMessage.From.Add(
            new MailboxAddress(provider.FromDisplayName ?? message.FromDisplayName, provider.FromAddress)
        );
        if (message.ReplyTo is not null)
            mimeMessage.ReplyTo.Add(MailboxAddress.Parse(message.ReplyTo));

        AddRecipients(mimeMessage, message);
        // Nuestro id en el Message-ID y en un header propio: con él atamos cada aviso del proveedor a este correo.
        var ourMessageId = OurMessageId.For(message.Id, provider.FromAddress);
        mimeMessage.MessageId = ourMessageId.ToString();
        mimeMessage.Headers.Add(CorrelationHeaderName, ourMessageId.CorrelationHeaderValue);
        mimeMessage.Subject = content.Subject;
        mimeMessage.Body = BuildBody(content, inlineAssets, attachments);
        return mimeMessage;
    }

    private static MimeEntity BuildBody(
        RenderedContent content,
        IReadOnlyList<InlineAssetBytes> inlineAssets,
        IReadOnlyList<OutboundAttachmentBytes> attachments
    )
    {
        // CA-11: los enlaces con token no pasan por el rastreo de clics del relay.
        var bodyBuilder = new BodyBuilder
        {
            HtmlBody = TokenLinkTracking.MarkTokenLinks(content.Html),
            TextBody = content.Text,
        };
        foreach (var asset in inlineAssets)
            AddLinkedResource(bodyBuilder, asset);
        foreach (var attachment in attachments)
            bodyBuilder.Attachments.Add(
                attachment.Filename,
                attachment.Content,
                ContentType.Parse(attachment.ContentType)
            );

        return bodyBuilder.ToMessageBody();
    }

    private static void AddLinkedResource(BodyBuilder bodyBuilder, InlineAssetBytes asset)
    {
        var resource = bodyBuilder.LinkedResources.Add(
            asset.FileName,
            asset.Bytes,
            ContentType.Parse(asset.ContentType)
        );
        resource.ContentId = asset.ContentId;
        resource.ContentDisposition = new ContentDisposition(ContentDisposition.Inline);
    }

    private static void AddRecipients(MimeMessage mimeMessage, SentMessage message)
    {
        // Recipients marcados Suppressed (chequeo previo al send, Fase 7) nunca reciben el MIME real.
        foreach (var recipient in message.Recipients.Where(r => r.Status != RecipientStatus.Suppressed))
        {
            var mailbox = new MailboxAddress(recipient.DisplayName, recipient.Address);
            switch (recipient.Type)
            {
                case RecipientType.To:
                    mimeMessage.To.Add(mailbox);
                    break;
                case RecipientType.Cc:
                    mimeMessage.Cc.Add(mailbox);
                    break;
                case RecipientType.Bcc:
                    mimeMessage.Bcc.Add(mailbox);
                    break;
            }
        }
    }
}
