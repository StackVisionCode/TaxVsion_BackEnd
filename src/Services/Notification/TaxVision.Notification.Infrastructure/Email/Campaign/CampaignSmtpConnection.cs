using System.Net.Sockets;
using BuildingBlocks.Security;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace TaxVision.Notification.Infrastructure.Email.Campaign;

/// <summary>El servidor guardado desde la consola resuelve a una red interna o no resuelve.</summary>
public sealed class HostNotAllowedException() : Exception("The SMTP host doesn't resolve to a public address.");

/// <summary>
/// Conexión SMTP del correo de campañas. Con un servidor escrito en la consola conecta a la dirección ya validada, no al
/// nombre (SSRF); el de las variables de entorno se conecta como siempre.
/// </summary>
internal static class CampaignSmtpConnection
{
    public static async Task ConnectAsync(
        SmtpClient client,
        CampaignEmailOptions.SmtpOptions smtp,
        CancellationToken ct
    )
    {
        var secure = smtp.UseTls ? SecureSocketOptions.StartTls : SecureSocketOptions.Auto;
        if (!smtp.PublicHostOnly)
        {
            await client.ConnectAsync(smtp.Host, smtp.Port, secure, ct);
            return;
        }

        var addresses = await OutboundHostGuard.ResolveAllowedAsync(smtp.Host, ct: ct);
        if (addresses.Count == 0)
            throw new HostNotAllowedException();

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync([.. addresses], smtp.Port, ct);
            // El nombre sigue validando el certificado. Desde aquí el cliente cierra el socket.
            await client.ConnectAsync(socket, smtp.Host, smtp.Port, secure, ct);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
