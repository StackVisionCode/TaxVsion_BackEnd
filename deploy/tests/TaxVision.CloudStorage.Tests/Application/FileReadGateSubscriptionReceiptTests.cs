using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Exports;
using TaxVision.CloudStorage.Domain.Files;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>El recibo de la suscripción lo entrega PaymentApp al administrador; en Documents no existe para nadie.</summary>
public sealed class FileReadGateSubscriptionReceiptTests
{
    [Fact]
    public void A_person_cannot_open_a_subscription_receipt()
    {
        var person = new StorageActorScope(false, null) { HidesOwnerMediated = true };

        Assert.False(person.CanAccess(Receipt()));
    }

    [Fact]
    public void A_service_still_opens_it()
    {
        var service = new StorageActorScope(false, null) { IsService = true };

        Assert.True(service.CanAccess(Receipt()));
    }

    [Fact]
    public void A_client_receipt_keeps_the_usual_rule()
    {
        Assert.False(FileReadGate.IsOwnerMediated(OwnerMediatedFiles.Create(OwnerType.Customer, FolderType.Receipts)));
    }

    [Fact]
    public void The_office_export_still_includes_it()
    {
        Assert.False(OfficeFilesExportPolicy.IsMemberPrivate(OwnerType.SaaSPayment, FolderType.SaaSReceipts, null));
    }

    private static FileObject Receipt() =>
        OwnerMediatedFiles.Create(OwnerType.SaaSPayment, FolderType.SaaSReceipts, available: true);
}
