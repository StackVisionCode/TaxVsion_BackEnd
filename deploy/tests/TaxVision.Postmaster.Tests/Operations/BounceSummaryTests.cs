using System.Text.Json;
using TaxVision.Postmaster.Application.Operations;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Infrastructure.Persistence.Operations;

namespace TaxVision.Postmaster.Tests.Operations;

/// <summary>V2-F8-L06: rebotes y quejas de una oficina para la consola, solo metadatos y destinatario enmascarado.</summary>
public sealed class BounceSummaryTests
{
    private static readonly string[] ForbiddenMembers =
    [
        "Address",
        "Email",
        "Subject",
        "Body",
        "DisplayName",
        "ErrorReason",
        "Diagnostic",
        "From",
        "ReplyTo",
        "Metadata",
    ];

    [Fact]
    public async Task Masks_recipients()
    {
        await using var db = OperationsTestData.NewDb();
        var tenantId = Guid.NewGuid();
        await OperationsTestData.SentAsync(db, tenantId, "jane.doe@client-mail.com", DeliveryOutcome.HardBounced);
        await OperationsTestData.SentAsync(db, tenantId, "spam.reporter@client-mail.com", DeliveryOutcome.Complained);
        await OperationsTestData.SentAsync(db, tenantId, "happy@client-mail.com", DeliveryOutcome.Delivered);

        var summary = await HandleAsync(db, tenantId);

        Assert.Equal(1, summary.HardBounced);
        Assert.Equal(1, summary.Complained);
        Assert.Equal(2, summary.Recent.Count);
        Assert.Contains(summary.Recent, r => r.MaskedRecipient == "j***@client-mail.com" && r.Outcome == "HardBounced");
        Assert.Contains(summary.Recent, r => r.MaskedRecipient == "s***@client-mail.com" && r.Outcome == "Complained");

        var json = JsonSerializer.Serialize(summary);
        Assert.DoesNotContain("jane.doe", json);
        Assert.DoesNotContain("spam.reporter", json);
        Assert.DoesNotContain("Jane Customer", json);
        Assert.DoesNotContain("2025 return", json);
        Assert.DoesNotContain("user unknown", json);
    }

    [Fact]
    public async Task Only_counts_the_office_of_the_route()
    {
        await using var db = OperationsTestData.NewDb();
        var tenantId = Guid.NewGuid();
        await OperationsTestData.SentAsync(db, Guid.NewGuid(), "other@client-mail.com", DeliveryOutcome.HardBounced);

        var summary = await HandleAsync(db, tenantId);

        Assert.Equal(0, summary.HardBounced);
        Assert.Empty(summary.Recent);
    }

    [Theory]
    [InlineData(typeof(TenantBounceSummary))]
    [InlineData(typeof(BounceEntry))]
    public void Has_no_content_fields(Type dto) =>
        Assert.DoesNotContain(
            dto.GetProperties(),
            p => ForbiddenMembers.Any(f => p.Name.Equals(f, StringComparison.OrdinalIgnoreCase))
        );

    private static Task<TenantBounceSummary> HandleAsync(
        TaxVision.Postmaster.Infrastructure.Persistence.PostmasterDbContext db,
        Guid tenantId
    ) =>
        GetTenantBounceSummaryHandler.Handle(
            new GetTenantBounceSummaryQuery(tenantId),
            new PostmasterOperationsReader(db),
            OperationsTestData.Clock,
            CancellationToken.None
        );
}
