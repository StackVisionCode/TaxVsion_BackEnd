using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using TaxVision.PaymentClient.Domain.PaymentLinks;
using TaxVision.PaymentClient.Domain.ValueObjects;
using TaxVision.PaymentClient.Infrastructure.Persistence.Repositories;

namespace TaxVision.PaymentClient.Tests.Integration;

/// <summary>Contra el SQL Server real: la fila del enlace guarda solo la huella del token (PW-12).</summary>
public sealed class PaymentLinkTokenStorageIntegrationTests : IAsyncLifetime
{
    private readonly Guid _tenantId = Guid.NewGuid();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = PaymentClientTestDatabase.NewContext(_tenantId);
        await db.PaymentLinks.IgnoreQueryFilters().Where(l => l.TenantId == _tenantId).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Stored_row_does_not_contain_the_raw_token_and_the_token_still_finds_the_link()
    {
        var token = PaymentLinkToken.Generate();
        var link = PaymentLink
            .Create(
                _tenantId,
                null,
                Money.Create(15000, "USD").Value,
                PaymentPurpose.Create(PaymentPurposeKind.InvoicePayment, $"inv-{Guid.NewGuid():N}").Value,
                token,
                TimeSpan.FromDays(7),
                Guid.NewGuid(),
                DateTime.UtcNow
            )
            .Value;
        await using (var db = PaymentClientTestDatabase.NewContext(_tenantId))
        {
            db.PaymentLinks.Add(link);
            await db.SaveChangesAsync();
        }

        var columns = await ReadRawRowAsync(link.Id);

        Assert.DoesNotContain(columns, value => value.Contains(token.Value, StringComparison.Ordinal));
        await using var read = PaymentClientTestDatabase.NewContext(_tenantId);
        var found = await new PaymentLinkRepository(read).GetByTokenAsync(token.Value);
        Assert.Equal(link.Id, found?.Id);
    }

    private static async Task<List<string>> ReadRawRowAsync(Guid id)
    {
        await using var connection = new SqlConnection(PaymentClientTestDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM PaymentLinks WHERE Id = @id";
        command.Parameters.AddWithValue("@id", id);
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<string>();
        while (await reader.ReadAsync())
            for (var i = 0; i < reader.FieldCount; i++)
                values.Add(Convert.ToString(reader.GetValue(i)) ?? string.Empty);
        return values;
    }
}
