using Wolverine;
using Wolverine.RabbitMQ;
using Wolverine.RabbitMQ.Internal;

namespace BuildingBlocks.Web.Hosting;

/// <summary>
/// Transporte RabbitMQ común a los servicios .NET, con las confirmaciones de publicación activadas.
///
/// <para>
/// Wolverine 6.14 abre los canales sin confirmaciones por defecto: <c>BasicPublishAsync</c> vuelve en
/// cuanto el mensaje sale por el socket y el outbox durable borra la fila como enviada. Si el broker
/// rechaza la publicación después (canal cerrado por permisos, exchange inexistente), el mensaje se
/// pierde sin reintento. Medido en T-2 de Client Forms (2026-10-23): `Completed` y `CustomerCreated`
/// desaparecieron del outbox con el canal cerrado por un 403.
/// </para>
///
/// <para>
/// Con las confirmaciones rastreadas, la publicación espera el ack del broker y un rechazo llega como
/// excepción: el outbox conserva la fila y Wolverine reintenta.
/// </para>
///
/// <para>Uso: <c>options.UseTaxVisionRabbitMq(rabbitUri);</c> en lugar de <c>UseRabbitMq(...).AutoProvision()</c>.</para>
///
/// <para>
/// También enciende el acuse del retiro (<see cref="OffboardingStepAcknowledgements"/>): todo servicio con este
/// bootstrap acusa sus handlers de <c>UserOffboardedIntegrationEvent</c> sin tocarlos.
/// </para>
///
/// <para>
/// Agentes de envío siempre vivos y outbox que se reenvía solo (producción 2026-11-30): Wolverine 6.14 cierra por
/// inactividad (5 min) el agente de un destino poco usado y el envío siguiente falla sin reintento
/// («Channel has not been started for this sender»); los mensajes quedaban en el outbox para siempre.
/// </para>
/// </summary>
public static class RabbitMqTransportExtensions
{
    public static readonly TimeSpan SendingAgentIdleTimeout = TimeSpan.FromDays(365);
    public static readonly TimeSpan OutboxStaleTime = TimeSpan.FromMinutes(10);

    public static RabbitMqTransportExpression UseTaxVisionRabbitMq(this WolverineOptions options, Uri rabbitUri)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(rabbitUri);

        options.AcknowledgeOffboardingSteps();
        // Pocos destinos fijos: no se cierran por inactividad. Lo que quede atascado en el outbox se reenvía.
        options.Durability.SendingAgentIdleTimeout = SendingAgentIdleTimeout;
        options.Durability.OutboxStaleTime = OutboxStaleTime;
        return options
            .UseRabbitMq(rabbitUri)
            .AutoProvision()
            .ConfigureChannelCreation(channel =>
            {
                channel.PublisherConfirmationsEnabled = true;
                channel.PublisherConfirmationTrackingEnabled = true;
            });
    }

    public static RabbitMqTransportExpression UseTaxVisionRabbitMq(this WolverineOptions options, string rabbitUri) =>
        options.UseTaxVisionRabbitMq(new Uri(rabbitUri));
}
