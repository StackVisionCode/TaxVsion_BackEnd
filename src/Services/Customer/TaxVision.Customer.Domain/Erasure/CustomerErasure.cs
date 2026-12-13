using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Customer.Domain.Erasure;

/// <summary>
/// PB-07: una corrida de "Delete client". Customer borra lo suyo en la misma transacción y cada servicio de
/// <see cref="ParticipantServices"/> acusa con su paso. Termina cuando acusaron todos.
/// </summary>
public sealed class CustomerErasure : TenantEntity
{
    /// <summary>Servicios que anonimizan al cliente y acusan (carpeta en src/Services).</summary>
    public static readonly IReadOnlyList<string> ParticipantServices =
    [
        "CloudStorage",
        "Signature",
        "Billing",
        "Notes",
        "Communication",
        "FinancialInsights",
        "Calendar",
        "Tasks",
        "Correspondence",
        "Campaigns",
        "Sms",
        "Auth",
        "Notification",
        "Reminder",
        "Documents",
        "Postmaster",
    ];

    private readonly List<CustomerErasureStep> _steps = [];

    private CustomerErasure() { }

    public Guid CustomerId { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid RequestedByUserId { get; private set; }

    public DateTime RequestedAtUtc { get; private set; }

    /// <summary>Solicitud de privacidad que lo originó, si la hubo.</summary>
    public Guid? PrivacyRequestId { get; private set; }

    public int Attempt { get; private set; }
    public DateTime? LastAttemptAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }

    /// <summary>Último acuse: cada acuse toca la fila para que dos acuses a la vez choquen por RowVersion.</summary>
    public DateTime? LastAcknowledgedAtUtc { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public IReadOnlyCollection<CustomerErasureStep> Steps => _steps.AsReadOnly();

    public IReadOnlyList<string> PendingServices =>
        ParticipantServices.Where(s => _steps.All(step => step.Service != s)).ToList();

    public static Result<CustomerErasure> Start(
        Guid tenantId,
        Guid customerId,
        Guid requestedByUserId,
        DateTime nowUtc,
        Guid? privacyRequestId = null
    )
    {
        if (tenantId == Guid.Empty || customerId == Guid.Empty)
            return Result.Failure<CustomerErasure>(new Error("Customer.Erasure.Customer", "Customer is required."));
        if (requestedByUserId == Guid.Empty)
            return Result.Failure<CustomerErasure>(
                new Error("Customer.Erasure.RequestedBy", "RequestedByUserId is required.")
            );

        var erasure = new CustomerErasure
        {
            CustomerId = customerId,
            RequestedByUserId = requestedByUserId,
            RequestedAtUtc = nowUtc,
            PrivacyRequestId = privacyRequestId,
            Attempt = 1,
            LastAttemptAtUtc = nowUtc,
        };
        erasure.SetTenant(tenantId);
        return Result.Success(erasure);
    }

    /// <summary>Registra el acuse de un servicio. Idempotente: un acuse repetido no cambia nada (false).</summary>
    public bool RecordStep(
        string service,
        DateTime completedAtUtc,
        long anonymizedRecords,
        long deletedRecords,
        int deletedFiles,
        IReadOnlyList<string> retained
    )
    {
        if (string.IsNullOrWhiteSpace(service) || _steps.Any(s => s.Service == service))
            return false;

        _steps.Add(
            CustomerErasureStep.Create(
                TenantId,
                Id,
                service,
                completedAtUtc,
                anonymizedRecords,
                deletedRecords,
                deletedFiles,
                retained
            )
        );
        LastAcknowledgedAtUtc = completedAtUtc;
        if (CompletedAtUtc is null && PendingServices.Count == 0)
            CompletedAtUtc = completedAtUtc;
        return true;
    }

    /// <summary>Vuelve a pedir el borrado a los servicios que no acusaron.</summary>
    public Result<int> Retry(DateTime nowUtc)
    {
        if (CompletedAtUtc is not null)
            return Result.Failure<int>(
                new Error("Customer.Erasure.AlreadyCompleted", "Every service already confirmed the deletion.")
            );
        Attempt++;
        LastAttemptAtUtc = nowUtc;
        return Result.Success(Attempt);
    }
}

/// <summary>PB-07: acuse de un servicio en una corrida de borrado.</summary>
public sealed class CustomerErasureStep : TenantEntity
{
    public const int MaxRetainedLength = 500;

    private CustomerErasureStep() { }

    public Guid ErasureId { get; private set; }
    public string Service { get; private set; } = default!;
    public DateTime CompletedAtUtc { get; private set; }
    public long AnonymizedRecords { get; private set; }
    public long DeletedRecords { get; private set; }
    public int DeletedFiles { get; private set; }

    /// <summary>Lo que el servicio conservó, separado por comas.</summary>
    public string? Retained { get; private set; }

    internal static CustomerErasureStep Create(
        Guid tenantId,
        Guid erasureId,
        string service,
        DateTime completedAtUtc,
        long anonymizedRecords,
        long deletedRecords,
        int deletedFiles,
        IReadOnlyList<string> retained
    )
    {
        var joined = retained.Count == 0 ? null : string.Join(',', retained);
        var step = new CustomerErasureStep
        {
            ErasureId = erasureId,
            Service = service.Trim(),
            CompletedAtUtc = completedAtUtc,
            AnonymizedRecords = anonymizedRecords,
            DeletedRecords = deletedRecords,
            DeletedFiles = deletedFiles,
            Retained = joined is { Length: > MaxRetainedLength } ? joined[..MaxRetainedLength] : joined,
        };
        step.SetTenant(tenantId);
        return step;
    }
}
