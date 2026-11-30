using BuildingBlocks.Domain;

namespace TaxVision.CloudStorage.Domain.Providers;

/// <summary>
/// Una transición de una conexión de External Drive: fecha, motivo y actor (<c>system</c> o el id del usuario).
/// Fila propia, sin clave foránea: el historial sobrevive cuando la conexión se borra o se reemplaza.
/// </summary>
public sealed class CloudConnectionAuditEntry : TenantEntity
{
    public const string SystemActor = "system";
    public const int ActorMaxLength = 64;
    public const int DetailMaxLength = 256;

    private CloudConnectionAuditEntry() { }

    public Guid ConnectionId { get; private set; }
    public string Provider { get; private set; } = string.Empty;
    public CloudConnectionState? FromState { get; private set; }
    public CloudConnectionState ToState { get; private set; }
    public CloudConnectionStateReason Reason { get; private set; }
    public string Actor { get; private set; } = SystemActor;
    public DateTime OccurredAtUtc { get; private set; }

    /// <summary>Dato técnico opcional, p. ej. el resultado de la revocación en el proveedor.</summary>
    public string? Detail { get; private set; }

    /// <summary>Alta por OAuth: no hay estado anterior.</summary>
    public static CloudConnectionAuditEntry ForConnect(TenantCloudConnection connection, string actor) =>
        Record(connection, null, CloudConnectionStateReason.Connected, actor, connection.ConnectedAtUtc);

    internal static CloudConnectionAuditEntry Record(
        TenantCloudConnection connection,
        CloudConnectionState? from,
        CloudConnectionStateReason reason,
        string actor,
        DateTime occurredAtUtc
    )
    {
        var entry = new CloudConnectionAuditEntry
        {
            Id = Guid.NewGuid(),
            ConnectionId = connection.Id,
            Provider = connection.Provider,
            FromState = from,
            ToState = connection.State,
            Reason = reason,
            Actor = string.IsNullOrWhiteSpace(actor) ? SystemActor : Truncate(actor.Trim(), ActorMaxLength),
            OccurredAtUtc = DateTime.SpecifyKind(occurredAtUtc, DateTimeKind.Utc),
        };
        entry.SetTenant(connection.TenantId);
        return entry;
    }

    public void AddDetail(string detail) => Detail = Truncate(detail, DetailMaxLength);

    private static string Truncate(string value, int max) => value.Length > max ? value[..max] : value;
}
