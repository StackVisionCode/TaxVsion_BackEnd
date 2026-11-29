using System.Text.RegularExpressions;

namespace TaxVision.Scribe.Application.Templates.Validation;

/// <summary>Regla concreta incumplida (para el log de auditoría de la version y, más adelante, el frontend de admin).</summary>
public sealed record EmailHtmlSafetyIssue(string Code, string Message);

/// <summary>
/// Resultado del preflight: <see cref="Errors"/> no vacío bloquea el publish; <see cref="Warnings"/>
/// no bloquea, solo se registra.
/// </summary>
public sealed record EmailHtmlSafetyValidationOutcome(
    bool IsAcceptable,
    IReadOnlyList<EmailHtmlSafetyIssue> Errors,
    IReadOnlyList<EmailHtmlSafetyIssue> Warnings
);

/// <summary>
/// Preflight de seguridad/compatibilidad de HTML de email (Fase 4.6, §Scribe_Email_Style_Guide.md).
/// Las reglas de CSS/imágenes son regex sobre el string; las de contenido activo (XSS) parsean el
/// HTML con AngleSharp (<see cref="EmailHtmlActiveContentInspector"/>). Lo usan publish/validate de
/// plantillas y layouts.
/// </summary>
public sealed partial class EmailHtmlSafetyValidator
{
    public EmailHtmlSafetyValidationOutcome Validate(string html)
    {
        html ??= string.Empty;
        var errors = new List<EmailHtmlSafetyIssue>();
        var warnings = new List<EmailHtmlSafetyIssue>();

        CheckFlexbox(html, errors);
        CheckGrid(html, errors);
        CheckPositionAbsolute(html, errors);
        CheckPositionFixed(html, errors);
        CheckExternalStylesheet(html, errors);
        EmailHtmlActiveContentInspector.Inspect(html, errors);
        CheckRemoteImages(html, errors);
        CheckRemoteResources(html, errors);
        CheckImageDimensions(html, warnings);

        return new EmailHtmlSafetyValidationOutcome(errors.Count == 0, errors, warnings);
    }

    private static void CheckFlexbox(string html, List<EmailHtmlSafetyIssue> errors)
    {
        if (DisplayFlexPattern().IsMatch(html))
            errors.Add(
                new EmailHtmlSafetyIssue("EmailHtmlSafety.Flexbox", "display: flex is not supported by Outlook/Gmail.")
            );
    }

    private static void CheckGrid(string html, List<EmailHtmlSafetyIssue> errors)
    {
        if (DisplayGridPattern().IsMatch(html))
            errors.Add(
                new EmailHtmlSafetyIssue("EmailHtmlSafety.Grid", "display: grid is not supported by Outlook/Gmail.")
            );
    }

    private static void CheckPositionAbsolute(string html, List<EmailHtmlSafetyIssue> errors)
    {
        if (PositionAbsolutePattern().IsMatch(html))
            errors.Add(
                new EmailHtmlSafetyIssue(
                    "EmailHtmlSafety.PositionAbsolute",
                    "position: absolute is not reliably supported by email clients."
                )
            );
    }

    private static void CheckPositionFixed(string html, List<EmailHtmlSafetyIssue> errors)
    {
        if (PositionFixedPattern().IsMatch(html))
            errors.Add(
                new EmailHtmlSafetyIssue(
                    "EmailHtmlSafety.PositionFixed",
                    "position: fixed is not reliably supported by email clients."
                )
            );
    }

    private static void CheckExternalStylesheet(string html, List<EmailHtmlSafetyIssue> errors)
    {
        if (ExternalStylesheetPattern().IsMatch(html))
            errors.Add(
                new EmailHtmlSafetyIssue(
                    "EmailHtmlSafety.ExternalStylesheet",
                    "External stylesheets (<link rel=\"stylesheet\">) are stripped by most email clients."
                )
            );
    }

    private static void CheckRemoteImages(string html, List<EmailHtmlSafetyIssue> errors)
    {
        if (RemoteImagePattern().IsMatch(html))
            errors.Add(
                new EmailHtmlSafetyIssue(
                    "EmailHtmlSafety.RemoteImage",
                    "Images must be referenced via cid: (inline attachment), not http(s):// — Outlook classic blocks remote images by default."
                )
            );
    }

    // 03 §7.5: un recurso remoto por cualquier vía es un píxel de rastreo. Solo cid: o data: de imagen; los
    // enlaces <a href> no cuentan. El <img src="http..."> literal ya lo marca CheckRemoteImages.
    private static void CheckRemoteResources(string html, List<EmailHtmlSafetyIssue> errors)
    {
        var kind = RemoteResourceKind(html);
        if (kind is not null)
            errors.Add(
                new EmailHtmlSafetyIssue(
                    "EmailHtmlSafety.RemoteResource",
                    $"Remote resources are not allowed in email ({kind}). Reference images via cid: (inline attachment)."
                )
            );
    }

    private static string? RemoteResourceKind(string html)
    {
        foreach (Match tag in TagPattern().Matches(html))
        foreach (Match attribute in ResourceAttributePattern().Matches(tag.Groups["attributes"].Value))
        {
            var kind = RemoteAttributeKind(
                tag.Groups["tag"].Value,
                attribute.Groups["name"].Value.ToLowerInvariant(),
                AttributeValue(attribute)
            );
            if (kind is not null)
                return kind;
        }

        foreach (Match url in CssUrlPattern().Matches(html))
            if (!IsEmbedded(url.Groups["value"].Value))
                return "css url()";
        return null;
    }

    private static string? RemoteAttributeKind(string tag, string attribute, string value)
    {
        if (attribute == "srcset")
            return "srcset";
        if (value.StartsWith("{{", StringComparison.Ordinal) || value.StartsWith("{%", StringComparison.Ordinal))
            return "variable as source";
        if (value.StartsWith("//", StringComparison.Ordinal))
            return "protocol-relative URL";
        if (attribute is "background" or "poster" && !IsEmbedded(value))
            return attribute;
        var isHttp =
            value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        return attribute == "src" && isHttp && !tag.Equals("img", StringComparison.OrdinalIgnoreCase) ? "src" : null;
    }

    private static string AttributeValue(Match attribute) =>
        (
            attribute.Groups["dq"].Success ? attribute.Groups["dq"].Value
            : attribute.Groups["sq"].Success ? attribute.Groups["sq"].Value
            : attribute.Groups["bare"].Value
        ).Trim();

    private static bool IsEmbedded(string value) =>
        value.StartsWith("cid:", StringComparison.OrdinalIgnoreCase)
        || value.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase);

    private static void CheckImageDimensions(string html, List<EmailHtmlSafetyIssue> warnings)
    {
        foreach (Match imgTag in ImgTagPattern().Matches(html))
        {
            if (WidthAttributePattern().IsMatch(imgTag.Value) && HeightAttributePattern().IsMatch(imgTag.Value))
                continue;

            warnings.Add(
                new EmailHtmlSafetyIssue(
                    "EmailHtmlSafety.ImageMissingDimensions",
                    "One or more <img> tags are missing width/height attributes; some clients reflow layout before the image loads."
                )
            );
            return;
        }
    }

    [GeneratedRegex(@"display\s*:\s*flex", RegexOptions.IgnoreCase)]
    private static partial Regex DisplayFlexPattern();

    [GeneratedRegex(@"display\s*:\s*grid", RegexOptions.IgnoreCase)]
    private static partial Regex DisplayGridPattern();

    [GeneratedRegex(@"position\s*:\s*absolute", RegexOptions.IgnoreCase)]
    private static partial Regex PositionAbsolutePattern();

    [GeneratedRegex(@"position\s*:\s*fixed", RegexOptions.IgnoreCase)]
    private static partial Regex PositionFixedPattern();

    [GeneratedRegex(@"<link[^>]+rel\s*=\s*[""']stylesheet[""']", RegexOptions.IgnoreCase)]
    private static partial Regex ExternalStylesheetPattern();

    [GeneratedRegex(@"<img\b[^>]*\bsrc\s*=\s*[""']https?://", RegexOptions.IgnoreCase)]
    private static partial Regex RemoteImagePattern();

    [GeneratedRegex(@"<img\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ImgTagPattern();

    [GeneratedRegex(@"<(?<tag>[a-zA-Z][\w:-]*)\b(?<attributes>[^>]*)>")]
    private static partial Regex TagPattern();

    [GeneratedRegex(
        @"(?<![\w-])(?<name>src|srcset|background|poster)\s*=\s*(?:""(?<dq>[^""]*)""|'(?<sq>[^']*)'|(?<bare>[^\s>]+))",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex ResourceAttributePattern();

    [GeneratedRegex(@"url\(\s*[""']?\s*(?<value>[^)""'\s]*)", RegexOptions.IgnoreCase)]
    private static partial Regex CssUrlPattern();

    [GeneratedRegex(@"\bwidth\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex WidthAttributePattern();

    [GeneratedRegex(@"\bheight\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex HeightAttributePattern();
}
