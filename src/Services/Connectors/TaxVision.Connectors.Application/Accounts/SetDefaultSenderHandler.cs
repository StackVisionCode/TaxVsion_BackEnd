using BuildingBlocks.Common;
using BuildingBlocks.Messaging.ConnectorsIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Connectors.Domain.Accounts;
using Wolverine;

namespace TaxVision.Connectors.Application.Accounts;

/// <summary>
/// SCR-PC: la oficina elige su buzón de envío. Solo uno de oficina, activo y de la misma oficina (INV-7); el anterior
/// se desmarca. Guarda y después publica el aviso de conexión de las cuentas afectadas para que Postmaster lo proyecte.
/// </summary>
public static class SetDefaultSenderHandler
{
    public static async Task<Result<DefaultSenderResult>> Handle(
        SetDefaultSenderCommand command,
        ITenantEmailAccountRepository accounts,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        var mailboxes = await accounts.ListByTenantAsync(command.TenantId, ct);
        var chosen = mailboxes.FirstOrDefault(a => a.Id == command.AccountId);
        if (chosen is null)
            return Result.Failure<DefaultSenderResult>(
                new Error("TenantEmailAccount.NotFound", "The mailbox was not found.")
            );

        var marked = chosen.MarkAsDefaultSender();
        if (marked.IsFailure)
            return Result.Failure<DefaultSenderResult>(marked.Error);

        var previous = ClearOthers(mailboxes, chosen);
        await unitOfWork.SaveChangesAsync(ct);
        foreach (var account in previous.Append(chosen))
            await bus.PublishAsync(ConnectedNotice(account, correlation.CorrelationId));

        return Result.Success(new DefaultSenderResult(chosen.Id, chosen.EmailAddress));
    }

    private static List<TenantEmailAccount> ClearOthers(
        IReadOnlyList<TenantEmailAccount> mailboxes,
        TenantEmailAccount chosen
    )
    {
        var previous = mailboxes.Where(a => a.Id != chosen.Id && a.IsDefaultSender).ToList();
        foreach (var account in previous)
            account.ClearDefaultSender();
        return previous;
    }

    // Mismo aviso que al conectar: Postmaster lo aplica sobre su proyección (idempotente por cuenta).
    private static ConnectorsTenantEmailAccountConnectedIntegrationEvent ConnectedNotice(
        TenantEmailAccount account,
        string correlationId
    ) =>
        new()
        {
            CorrelationId = correlationId,
            TenantId = account.TenantId,
            AccountId = account.Id,
            EmailAddress = account.EmailAddress,
            ProviderCode = account.ProviderCode.ToString(),
            ConnectedAtUtc = account.ConnectedAtUtc ?? account.CreatedAtUtc,
            OwnerUserId = account.OwnerUserId,
            IsOffice = account.IsOffice,
            IsDefaultSender = account.IsDefaultSender,
        };
}
