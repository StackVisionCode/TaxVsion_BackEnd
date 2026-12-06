using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BuildingBlocks.Results;

namespace TaxVision.PaymentApp.Application.Admin.Queries;

/// <summary>Auditoría propia de un cobro (NEW-PAY-10).</summary>
public sealed record ListPaymentAuditAdminQuery(Guid PaymentId);

/// <summary>Una entrada de auditoría; los payloads salen sin referencias de método, tokens, PAN ni motivos crudos.</summary>
public sealed record PaymentAuditEntryAdminResponse(
    DateTime OccurredAtUtc,
    string Action,
    Guid? ActorUserId,
    string ActorType,
    string? Reason,
    string? BeforePayload,
    string? AfterPayload,
    string? CorrelationId
);

public static partial class ListPaymentAuditAdminHandler
{
    public static async Task<Result<IReadOnlyList<PaymentAuditEntryAdminResponse>>> Handle(
        ListPaymentAuditAdminQuery query,
        ISaaSPaymentAdminReader reader,
        CancellationToken ct
    )
    {
        var entries = await reader.ListAuditAsync(query.PaymentId, ct);

        IReadOnlyList<PaymentAuditEntryAdminResponse> rows = entries
            .OrderBy(e => e.OccurredAtUtc)
            .Select(e => new PaymentAuditEntryAdminResponse(
                e.OccurredAtUtc,
                e.Action.ToString(),
                e.ActorUserId == Guid.Empty ? null : e.ActorUserId,
                e.ActorType,
                e.Reason,
                Redact(e.BeforePayload),
                Redact(e.AfterPayload),
                e.CorrelationId
            ))
            .ToList();
        return Result.Success(rows);
    }

    [GeneratedRegex(
        @"[Mm]ethodReference|[Tt]oken|(^|[a-z])[Pp]an([A-Z]|$)|[Tt]axpayerId|[Ff]ailureReason|[Ff]ailureMessage|[Rr]esponseBody|[Ii]dempotencyKey"
    )]
    private static partial Regex SecretKey();

    // Quita del JSON las claves con PII de pago (regla de F6); si no es JSON no se expone.
    internal static string? Redact(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
            return null;

        try
        {
            var node = JsonNode.Parse(payload);
            Strip(node);
            return node?.ToJsonString();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void Strip(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).Where(k => SecretKey().IsMatch(k)).ToList())
                    obj.Remove(key);
                foreach (var child in obj.Select(p => p.Value).ToList())
                    Strip(child);
                break;
            case JsonArray array:
                foreach (var child in array)
                    Strip(child);
                break;
        }
    }
}
