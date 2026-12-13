using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Signature.Domain.Delivery;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Infrastructure.Persistence;

namespace TaxVision.Signature.Infrastructure.Purge;

/// <summary>
/// PB-07: "Delete client" en Firmas. En cada solicitud con un firmante del cliente quita su nombre, correo, teléfono,
/// nombre tecleado, IP, user agent y los valores que capturó; borra sus desafíos de verificación, sus entregas y las
/// copias al cliente, y las proyecciones del cliente. Las solicitudes en legal hold no se tocan. La auditoría
/// encadenada (HMAC) y los consentimientos son evidencia ESIGN/§7216: se conservan tal cual.
/// </summary>
public sealed class SignatureCustomerErasureParticipant(SignatureDbContext db) : ICustomerErasureParticipant
{
    public const string ServiceName = "Signature";
    public const string RetainedLegalHold = "LegalHold";
    public const string RetainedEsignEvidence = "EsignEvidence";

    public string Service => ServiceName;

    public async Task<CustomerErasureOutcome> EraseAsync(Guid tenantId, Guid customerId, CancellationToken ct)
    {
        if (tenantId == Guid.Empty || tenantId == PlatformTenant.Id || customerId == Guid.Empty)
            return new CustomerErasureOutcome(0, 0);

        var requests = await db
            .SignatureRequests.IgnoreQueryFilters()
            .Where(r => r.TenantId == tenantId && r.Signers.Any(s => s.MappedCustomerId == customerId))
            .Include(r => r.Signers)
            .Include(r => r.CustomerCopies)
            .AsSplitQuery()
            .ToListAsync(ct);

        long anonymized = 0;
        var legalHold = false;
        List<Guid> signerIds = [];
        foreach (var request in requests)
        {
            var copiesBefore = request.CustomerCopies.Count;
            var erased = request.EraseCustomerData(customerId);
            if (erased.IsFailure)
            {
                legalHold = true;
                continue;
            }
            anonymized += erased.Value;
            signerIds.AddRange(request.Signers.Where(s => s.MappedCustomerId == customerId).Select(s => s.Id));
        }
        var copiesDeleted = db.ChangeTracker.Entries<CustomerFileCopy>().Count(e => e.State == EntityState.Deleted);

        // Lo que el firmante tecleó o dibujó en los campos.
        anonymized += await db.Set<SignedFieldValue>()
            .Where(v => signerIds.Contains(v.SignerId) && v.Value != string.Empty)
            .ExecuteUpdateAsync(set => set.SetProperty(v => v.Value, string.Empty), ct);

        long deleted = copiesDeleted;
        deleted += await db
            .SignerVerificationChallenges.Where(c => signerIds.Contains(c.SignerId))
            .ExecuteDeleteAsync(ct);
        var deliveries = db
            .SignedDocumentDeliveries.IgnoreQueryFilters()
            .Where(d => d.TenantId == tenantId && signerIds.Contains(d.SignerId));
        deleted += await db.Set<DeliveryItem>()
            .Where(i => deliveries.Any(d => d.Id == i.DeliveryId))
            .ExecuteDeleteAsync(ct);
        deleted += await deliveries.ExecuteDeleteAsync(ct);
        deleted += await db
            .CustomerEmailProjections.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId && p.CustomerId == customerId)
            .ExecuteDeleteAsync(ct);
        // Deja la marca de borrado: un snapshot de asignaciones tardío no lo vuelve a crear.
        deleted += await CustomerAssignmentErasure.ForgetCustomerAsync(db, tenantId, customerId, ct);

        List<string> retained = [];
        if (legalHold)
            retained.Add(RetainedLegalHold);
        if (requests.Count > 0)
            retained.Add(RetainedEsignEvidence);
        return new CustomerErasureOutcome(anonymized, deleted, 0, retained);
    }
}
