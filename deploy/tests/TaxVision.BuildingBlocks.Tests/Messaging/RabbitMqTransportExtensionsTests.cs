using BuildingBlocks.Web.Hosting;
using Wolverine;
using Xunit;
using Xunit.Abstractions;

namespace TaxVision.BuildingBlocks.Tests.Messaging;

/// <summary>
/// Todo servicio .NET abre RabbitMQ por <see cref="RabbitMqTransportExtensions.UseTaxVisionRabbitMq(Wolverine.WolverineOptions, Uri)"/>,
/// que activa las confirmaciones de publicación.
///
/// <para>
/// Sin confirmaciones, Wolverine 6.14 da por enviado lo que el broker rechaza después y el outbox
/// borra la fila: medido en T-2 de Client Forms con un canal cerrado por 403. Un <c>UseRabbitMq</c>
/// directo en un servicio nuevo volvería a ese comportamiento sin que nada lo note.
/// </para>
/// </summary>
public sealed class RabbitMqTransportExtensionsTests(ITestOutputHelper output)
{
    private static DirectoryInfo RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!;
    }

    private static IEnumerable<FileInfo> SourceFiles() =>
        new DirectoryInfo(Path.Combine(RepositoryRoot().FullName, "src"))
            .EnumerateFiles("*.cs", SearchOption.AllDirectories)
            .Where(f =>
                !f.FullName.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                && !f.FullName.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
            );

    [Fact]
    public void NingunServicioAbreRabbitMqSinElHelperCompartido()
    {
        var offenders = SourceFiles()
            .Where(f => f.Name != "RabbitMqTransportExtensions.cs")
            .Where(f => File.ReadAllText(f.FullName).Contains(".UseRabbitMq(", StringComparison.Ordinal))
            .Select(f => f.FullName)
            .Order()
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            "Estos archivos abren RabbitMQ con UseRabbitMq(...) en vez de "
                + $"{nameof(RabbitMqTransportExtensions.UseTaxVisionRabbitMq)}(...), que activa las confirmaciones "
                + "de publicación:\n  "
                + string.Join("\n  ", offenders)
        );
    }

    [Fact]
    public void LosServiciosConRabbitMqUsanElHelper()
    {
        var users = SourceFiles()
            .Where(f =>
                File.ReadAllText(f.FullName)
                    .Contains(nameof(RabbitMqTransportExtensions.UseTaxVisionRabbitMq), StringComparison.Ordinal)
            )
            .Count(f => f.Name != "RabbitMqTransportExtensions.cs");

        output.WriteLine($"Servicios que abren RabbitMQ con confirmaciones: {users}");
        Assert.True(users > 0, "Ningún servicio usa el helper: el test buscaría en el sitio equivocado.");
    }

    // Producción 2026-11-30: Wolverine cerró por inactividad el agente de campaigns-dispatch y el envío siguiente
    // falló sin reintento (los mensajes quedaron en el outbox). El helper deja los agentes vivos y reenvía lo atascado.
    [Fact]
    public void Idle_sending_agents_are_kept_and_stuck_outbox_messages_are_pushed_again()
    {
        var options = new WolverineOptions();

        options.UseTaxVisionRabbitMq("amqp://localhost");

        Assert.True(options.Durability.SendingAgentIdleTimeout >= TimeSpan.FromDays(365));
        Assert.Equal(TimeSpan.FromMinutes(10), options.Durability.OutboxStaleTime);
    }

    // CP-13 (D-41): la cola de mensajes muertos guarda el cuerpo completo (con datos personales); caduca a los 30 días.
    [Fact]
    public void Dead_letters_expire_after_the_retention_period()
    {
        var options = new WolverineOptions();

        options.UseTaxVisionRabbitMq("amqp://localhost");

        Assert.True(options.Durability.DeadLetterQueueExpirationEnabled);
        Assert.Equal(TimeSpan.FromDays(30), options.Durability.DeadLetterQueueExpiration);
    }

    // CP-13 (D-114): los mensajes muertos anteriores a D-41 no tienen caducidad; el relleno se la pone al arrancar.
    [Fact]
    public void Dead_letters_saved_before_the_expiration_get_one_at_startup()
    {
        var options = new WolverineOptions();

        options.UseTaxVisionRabbitMq("amqp://localhost");

        Assert.Contains(
            options.Services,
            d =>
                d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)
                && d.ImplementationType == typeof(DeadLetterExpirationBackfillService)
        );
    }

    [Theory]
    [InlineData(null, 30)]
    [InlineData("", 30)]
    [InlineData("abc", 30)]
    [InlineData("0", 30)]
    [InlineData("7", 7)]
    [InlineData("90", 90)]
    [InlineData("400", 30)]
    public void Dead_letter_retention_can_be_changed_by_configuration(string? configured, int expectedDays)
    {
        Assert.Equal(TimeSpan.FromDays(expectedDays), RabbitMqTransportExtensions.DeadLetterRetentionFrom(configured));
    }
}
