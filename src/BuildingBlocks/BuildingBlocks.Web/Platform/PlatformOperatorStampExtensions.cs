using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BuildingBlocks.Web.Platform;

/// <summary>
/// V2-F2-L04: arma el sello del operador para el comando. Null si la auditoría del servicio está apagada
/// (<c>PlatformAudit:Enabled</c>) o si quien llama no es PlatformAdmin.
/// </summary>
public static class PlatformOperatorStampExtensions
{
    public static PlatformOperatorStamp? GetPlatformOperatorStamp(this HttpContext context)
    {
        // Sin contenedor (contexto armado a mano) no hay auditoría que sellar.
        var services = (IServiceProvider?)context.RequestServices;
        var options = services?.GetService<IOptions<PlatformAuditOptions>>()?.Value;
        if (options is not { Enabled: true })
            return null;
        if (!context.User.IsPlatformAdmin() || !context.User.TryGetUserId(out var operatorUserId))
            return null;

        var correlation = services!.GetService<ICorrelationContext>()?.CorrelationId;
        return new PlatformOperatorStamp(
            operatorUserId,
            context.Connection.RemoteIpAddress?.ToString(),
            string.IsNullOrEmpty(correlation) ? context.TraceIdentifier : correlation,
            context.GetPlatformTicket(),
            options.RequireTicketForOfficeActions
        );
    }

    /// <summary>F1-10 (PC-03): ticket de la cabecera, ya validado; null si falta o no es válido.</summary>
    public static string? GetPlatformTicket(this HttpContext context) =>
        PlatformTicket.Normalize(context.Request.Headers[PlatformTicket.HeaderName].ToString());
}
