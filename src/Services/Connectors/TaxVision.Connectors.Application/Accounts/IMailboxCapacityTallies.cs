namespace TaxVision.Connectors.Application.Accounts;

/// <summary>Lee, para la conciliación diaria, cada oficina con buzones vivos o unidades vivas en el libro.</summary>
public interface IMailboxCapacityTallies
{
    Task<IReadOnlyList<MailboxCapacityTally>> ListAsync(CancellationToken ct);
}
