using Microsoft.EntityFrameworkCore;
using TaxVision.Correspondence.Application.Abstractions;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.Runtime;

namespace TaxVision.Correspondence.Infrastructure.Persistence;

/// <summary>Sobre el DbContext del scope: la acción sigue viendo el borrador que el handler ya cargó.</summary>
public sealed class OutboxUnit(IDbContextOutbox<CorrespondenceDbContext> outbox) : IOutboxUnit
{
    public async Task RunAsync(Func<IMessageBus, CancellationToken, Task<bool>> work, CancellationToken ct = default)
    {
        await using var transaction = await outbox.DbContext.Database.BeginTransactionAsync(ct);
        if (await work(outbox, ct))
            // Una petición puede usar varias unidades: por defecto Wolverine solo envía la primera.
            await outbox.SaveChangesAndFlushMessagesAsync(MultiFlushMode.AllowMultiples, ct);
    }
}
