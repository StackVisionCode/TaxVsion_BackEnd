using System.Linq.Expressions;
using BuildingBlocks.Platform;
using Microsoft.EntityFrameworkCore;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Infrastructure.Persistence;

namespace TaxVision.Postmaster.Infrastructure.Retention;

/// <summary>
/// NR-17: borra los envíos de la demo pública al vencer su plazo (D §1.4), con sus destinatarios, eventos, intentos,
/// avisos del proveedor e idempotencia. Cada lote es una transacción: o se va el envío entero o no se va.
/// </summary>
public sealed class DemoProspectSendRetentionPurger(PostmasterDbContext db)
{
    public async Task<int> PurgeAsync(DateTime nowUtc, int batchSize, CancellationToken ct)
    {
        var codeCutoff = nowUtc - DemoProspectRetention.VerificationCodeRetention;
        var demoCutoff = nowUtc.AddMonths(-DemoProspectRetention.RetentionMonths);

        var codes = await DeleteAsync(
            m => m.TemplateKey == DemoProspectRetention.VerificationCodeTemplate && m.QueuedAtUtc < codeCutoff,
            batchSize,
            ct
        );
        var rest = await DeleteAsync(
            m => m.TemplateKey!.StartsWith(DemoProspectRetention.TemplatePrefix) && m.QueuedAtUtc < demoCutoff,
            batchSize,
            ct
        );
        return codes + rest;
    }

    private async Task<int> DeleteAsync(
        Expression<Func<SentMessage, bool>> expired,
        int batchSize,
        CancellationToken ct
    )
    {
        var total = 0;
        while (!ct.IsCancellationRequested)
        {
            var ids = await db
                .SentMessages.IgnoreQueryFilters()
                .Where(expired)
                .OrderBy(m => m.QueuedAtUtc)
                .Select(m => m.Id)
                .Take(batchSize)
                .ToListAsync(ct);
            if (ids.Count == 0)
                return total;

            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                // Los avisos y la idempotencia guardan el id sin FK: se borran a mano, como en la purga de oficina.
                await db.DeliveryFeedbackReceipts.Where(r => ids.Contains(r.SentMessageId)).ExecuteDeleteAsync(ct);
                await db
                    .EmailIdempotencies.IgnoreQueryFilters()
                    .Where(i => i.SentMessageId != null && ids.Contains(i.SentMessageId.Value))
                    .ExecuteDeleteAsync(ct);
                await db
                    .DeliveryAttempts.IgnoreQueryFilters()
                    .Where(a => ids.Contains(a.SentMessageId))
                    .ExecuteDeleteAsync(ct);
                await db
                    .SentMessageEvents.IgnoreQueryFilters()
                    .Where(e => ids.Contains(e.SentMessageId))
                    .ExecuteDeleteAsync(ct);
                await db
                    .SentMessageRecipients.IgnoreQueryFilters()
                    .Where(r => ids.Contains(r.SentMessageId))
                    .ExecuteDeleteAsync(ct);
                await db.SentMessages.IgnoreQueryFilters().Where(m => ids.Contains(m.Id)).ExecuteDeleteAsync(ct);
                await transaction.CommitAsync(ct);
            }

            total += ids.Count;
            if (ids.Count < batchSize)
                return total;
        }

        return total;
    }
}
