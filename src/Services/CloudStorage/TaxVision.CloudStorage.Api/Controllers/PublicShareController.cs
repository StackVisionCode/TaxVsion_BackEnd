using System.IO.Compression;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Sharing;
using TaxVision.CloudStorage.Domain.Sharing;
using Wolverine;

namespace TaxVision.CloudStorage.Api.Controllers;

/// <summary>
/// Fase C3 — endpoint PUBLICO de resolucion de token. Sin [Authorize], rate
/// limited por IP+ruta. Respuestas uniformes: nunca distingue "no existe" de
/// "revocado/expirado/agotado" (anti-enumeracion, ver ResolvePublicShareHandler).
/// </summary>
[ApiController]
[Route("storage")]
[AllowAnonymous]
[EnableRateLimiting("share-public")]
public sealed class PublicShareController(
    IMessageBus bus,
    IObjectStorage storage,
    IOptions<CloudStorageOptions> storageOptions,
    IOptions<PublicShareConflictRetryOptions> conflictRetry
) : ControllerBase
{
    /// <summary>Fase C4 — fileId es obligatorio cuando el token es de un link de tipo Folder (ver FolderShareCoverage).</summary>
    [HttpGet("public/{token}")]
    [RateLimitExempt(
        "Endpoint anonimo (sin JWT) — TieredRateLimitEvaluator solo soporta particion por Tenant/User, "
            + "asi que [RateLimit] fallaria abierto aqui. La proteccion real la da el limiter nativo "
            + "[EnableRateLimiting(\"share-public\")] (IP+ruta, 20/min FixedWindow), que se deja intacto."
    )]
    public async Task<IActionResult> ResolvePublic(
        string token,
        [FromQuery] string? email,
        [FromQuery] Guid? fileId,
        [FromQuery] string? grant,
        [FromQuery] string? unlock,
        CancellationToken ct
    )
    {
        var result = await InvokeWithConflictRetryAsync<ShareAccessResult>(
            new ResolvePublicShareQuery(token, unlock, email, fileId, RemoteIp(), UserAgent(), grant),
            ct
        );
        return result.Outcome switch
        {
            ShareAccessOutcome.Redirect => Redirect(result.PresignedUrl!),
            ShareAccessOutcome.PasswordRequired => StatusCode(
                StatusCodes.Status401Unauthorized,
                new { requiresPassword = true }
            ),
            _ => NotFound(),
        };
    }

    /// <summary>
    /// Descriptor no sensible para la landing pública (nombre/tamaño/permiso), sin servir el archivo.
    /// Si el link tiene contraseña y falta su pase, devuelve solo <c>requiresPassword</c> y omite el nombre. Token
    /// inválido/expirado/revocado → 404 uniforme (mismo anti-enumeración que ResolvePublic).
    /// </summary>
    [HttpGet("public/{token}/meta")]
    [RateLimitExempt(
        "Endpoint anonimo (sin JWT) — mismo criterio que ResolvePublic: lo protege el limiter nativo "
            + "[EnableRateLimiting(\"share-public\")] (IP+ruta), no [RateLimit] (que particiona por Tenant/User)."
    )]
    public async Task<IActionResult> ResolvePublicMeta(
        string token,
        [FromQuery] string? email,
        [FromQuery] Guid? fileId,
        [FromQuery] string? grant,
        [FromQuery] string? unlock,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<ShareMetaResult>(
            new ResolvePublicShareMetaQuery(token, email, fileId, grant, unlock),
            ct
        );
        return result.Outcome switch
        {
            ShareMetaOutcome.Available => Ok(
                new
                {
                    ready = true,
                    requiresPassword = false,
                    fileName = result.FileName,
                    sizeBytes = result.SizeBytes,
                    contentType = result.ContentType,
                    permission = result.Permission,
                    expiresAt = result.ExpiresAtUtc,
                }
            ),
            ShareMetaOutcome.PasswordRequired => Ok(new { ready = false, requiresPassword = true }),
            // SP-06: el destinatario externo primero pone el código que llega a su correo.
            ShareMetaOutcome.RecipientCodeRequired => Ok(
                new
                {
                    ready = false,
                    requiresPassword = false,
                    requiresCode = true,
                }
            ),
            _ => NotFound(),
        };
    }

    /// <summary>8.2 — navega el contenido de una carpeta compartida (subcarpetas + archivos), sin servir binarios.</summary>
    [HttpGet("public/{token}/folder")]
    [RateLimitExempt("Endpoint anonimo — lo protege el limiter nativo share-public (IP+ruta), no el tiered.")]
    public async Task<IActionResult> ResolvePublicFolder(
        string token,
        [FromQuery] string? email,
        [FromQuery] Guid? folderId,
        [FromQuery] string? grant,
        [FromQuery] string? unlock,
        CancellationToken ct
    )
    {
        var result = await InvokeWithConflictRetryAsync<PublicFolderContentsResult>(
            new ResolvePublicFolderContentsQuery(token, unlock, email, folderId, grant),
            ct
        );
        return result.Outcome switch
        {
            PublicFolderOutcome.Available => Ok(
                new
                {
                    folderId = result.FolderId,
                    folderName = result.FolderName,
                    isRecursive = result.IsRecursive,
                    permission = result.Permission,
                    expiresAt = result.ExpiresAtUtc,
                    breadcrumb = result.Breadcrumb,
                    subfolders = result.Subfolders,
                    files = result.Files,
                }
            ),
            PublicFolderOutcome.PasswordRequired => StatusCode(
                StatusCodes.Status401Unauthorized,
                new { requiresPassword = true }
            ),
            _ => NotFound(),
        };
    }

    /// <summary>8.2 — "Download all (ZIP)" de una carpeta compartida, streameado directo al Response.Body.</summary>
    [HttpGet("public/{token}/zip")]
    [EnableRateLimiting("share-public-zip")]
    [RateLimitExempt("Endpoint anonimo — lo protege el limiter nativo share-public-zip (6/min IP), no el tiered.")]
    public async Task<IActionResult> DownloadPublicFolderZip(
        string token,
        [FromQuery] string? email,
        [FromQuery] Guid? folderId,
        [FromQuery] string? grant,
        [FromQuery] string? unlock,
        CancellationToken ct
    )
    {
        var result = await InvokeWithConflictRetryAsync<PublicZipResult>(
            new PreparePublicFolderZipQuery(
                token,
                unlock,
                email,
                folderId,
                new RequestAuditContext(RemoteIp(), UserAgent(), token),
                grant
            ),
            ct
        );

        switch (result.Outcome)
        {
            case PublicZipOutcome.PasswordRequired:
                return StatusCode(StatusCodes.Status401Unauthorized, new { requiresPassword = true });
            case PublicZipOutcome.TooLarge:
                return StatusCode(
                    StatusCodes.Status413PayloadTooLarge,
                    new
                    {
                        code = "ShareLink.ZipTooLarge",
                        message = "This folder is too large to download as a single ZIP. Open it and download files individually.",
                    }
                );
            case PublicZipOutcome.Ready:
                break;
            default:
                return NotFound();
        }

        Response.ContentType = "application/zip";
        Response.Headers.ContentDisposition = $"attachment; filename=\"{result.ArchiveName}\"";
        // ZipArchive escribe el directorio central/data-descriptors de forma SÍNCRONA al cerrar; Kestrel
        // prohíbe IO síncrono por defecto (revienta con 500 a mitad del stream → "Network issue" en el
        // navegador). Se habilita solo para esta respuesta de streaming.
        HttpContext.Features.Get<IHttpBodyControlFeature>()!.AllowSynchronousIO = true;
        var mainBucket = storageOptions.Value.MainBucket;
        using (var zip = new ZipArchive(Response.Body, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in result.Plan!.Entries)
            {
                var zipEntry = zip.CreateEntry(entry.EntryName, CompressionLevel.Fastest);
                await using var entryStream = zipEntry.Open();
                await storage.DownloadAsync(mainBucket, entry.ObjectKey, entryStream, ct);
            }
        }
        return new EmptyResult();
    }

    public sealed record UnlockRequest(string? Password, string? Email, string? Grant);

    /// <summary>
    /// Cambia la contraseña por un pase temporal (<c>unlock</c>) que acompaña cada apertura: la contraseña va una
    /// sola vez, en el cuerpo. 400 = no coincide; 429 = demasiados intentos; 404 uniforme para lo demás.
    /// </summary>
    [HttpPost("public/{token}/unlock")]
    [RateLimitExempt(
        "Endpoint anonimo — lo protege el limiter nativo share-public (IP+ruta) y el bloqueo por intentos del enlace."
    )]
    public async Task<IActionResult> Unlock(string token, [FromBody] UnlockRequest request, CancellationToken ct)
    {
        var result = await InvokeWithConflictRetryAsync<ShareUnlockResult>(
            new UnlockPublicShareCommand(
                token,
                request.Password,
                request.Email,
                request.Grant,
                RemoteIp(),
                UserAgent()
            ),
            ct
        );
        return result.Outcome switch
        {
            ShareUnlockOutcome.Unlocked => Ok(new { unlock = result.Pass, expiresAt = result.ExpiresAtUtc }),
            ShareUnlockOutcome.WrongPassword => BadRequest(
                new { code = ShareErrors.PasswordInvalid.Code, message = ShareErrors.PasswordInvalid.Message }
            ),
            ShareUnlockOutcome.PasswordLocked => PasswordLocked(),
            _ => NotFound(),
        };
    }

    public sealed record RecipientCodeRequest(string? Email, string? Language);

    public sealed record RecipientCodeVerification(string? Email, string? Code);

    /// <summary>SP-06: manda el código al correo del destinatario externo. Siempre 202 (anti-enumeración).</summary>
    [HttpPost("public/{token}/recipient-code")]
    [RateLimitExempt(
        "Endpoint anonimo — lo protege el limiter nativo share-public (IP+ruta) y la espera por destinatario."
    )]
    public async Task<IActionResult> RequestRecipientCode(
        string token,
        [FromBody] RecipientCodeRequest request,
        CancellationToken ct
    )
    {
        await PublicShareConflictRetry.InvokeAsync(
            async attemptCt =>
            {
                await bus.InvokeAsync(
                    new RequestShareRecipientCodeCommand(token, request.Email, request.Language),
                    attemptCt
                );
                return true;
            },
            conflictRetry.Value.MaxAttempts,
            ct
        );
        return Accepted();
    }

    /// <summary>SP-06: cambia el código por un pase temporal que acompaña cada apertura del enlace.</summary>
    [HttpPost("public/{token}/recipient-code/verify")]
    [RateLimitExempt(
        "Endpoint anonimo — lo protege el limiter nativo share-public (IP+ruta) y el bloqueo a los 5 intentos."
    )]
    public async Task<IActionResult> VerifyRecipientCode(
        string token,
        [FromBody] RecipientCodeVerification request,
        CancellationToken ct
    )
    {
        var result = await InvokeWithConflictRetryAsync<BuildingBlocks.Results.Result<ShareRecipientGrantResponse>>(
            new VerifyShareRecipientCodeCommand(token, request.Email, request.Code),
            ct
        );
        if (result.IsSuccess)
            return Ok(new { grant = result.Value.Grant, expiresAt = result.Value.ExpiresAtUtc });
        var status =
            result.Error == ShareErrors.RecipientCodeLocked
                ? StatusCodes.Status429TooManyRequests
                : StatusCodes.Status400BadRequest;
        return StatusCode(status, new { code = result.Error.Code, message = result.Error.Message });
    }

    private Task<T> InvokeWithConflictRetryAsync<T>(object query, CancellationToken ct) =>
        PublicShareConflictRetry.InvokeAsync(
            token => bus.InvokeAsync<T>(query, token),
            conflictRetry.Value.MaxAttempts,
            ct
        );

    private string? RemoteIp() => HttpContext.Connection.RemoteIpAddress?.ToString();

    private string? UserAgent() => Request.Headers.UserAgent.ToString();

    /// <summary>Enlace bloqueado por contraseñas fallidas: 429 para que la página pida esperar, no otra contraseña.</summary>
    private ObjectResult PasswordLocked() =>
        StatusCode(
            StatusCodes.Status429TooManyRequests,
            new { code = ShareErrors.PasswordLocked.Code, message = ShareErrors.PasswordLocked.Message }
        );
}
