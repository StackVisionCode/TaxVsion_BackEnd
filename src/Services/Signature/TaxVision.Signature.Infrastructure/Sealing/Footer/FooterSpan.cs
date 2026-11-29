namespace TaxVision.Signature.Infrastructure.Sealing.Footer;

/// <summary>Un tramo del pie con su estilo: la marca, el texto o el fragmento del hash.</summary>
public sealed record FooterSpan(string Text, FooterSpanStyle Style);
