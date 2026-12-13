using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Signature.Application.Purge;
using TaxVision.Signature.Domain.Projections;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Requests.ValueObjects;
using TaxVision.Signature.Infrastructure.Purge;

namespace TaxVision.Signature.Tests.Integration;

/// <summary>
/// PB-07 contra una base temporal propia: "Delete client" quita los datos personales de los firmantes del cliente,
/// respeta el legal hold, no toca a otros firmantes, clientes ni oficinas, y los holds dicen la última declaración
/// firmada.
/// </summary>
public sealed class SignatureCustomerErasureConsumerTests : IAsyncLifetime
{
    private readonly SignatureTemporaryDatabase _database = new();
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly Guid _customer = Guid.NewGuid();
    private readonly Guid _anotherCustomer = Guid.NewGuid();
    private readonly Guid _erasureId = Guid.NewGuid();
    private readonly DateTime _returnSignedAt = DateTime.UtcNow.AddYears(-1);

    private Guid _returnSigner;
    private Guid _pendingSigner;
    private Guid _spouseSigner;
    private Guid _heldSigner;
    private Guid _anotherCustomerSigner;
    private Guid _otherOfficeSigner;

    public async Task InitializeAsync()
    {
        await _database.CreateAsync();

        _returnSigner = await SeedAsync(
            _tenant,
            _customer,
            completedAt: _returnSignedAt,
            formHint: OfficialFormHint.Form8878Or8879
        );
        (_pendingSigner, _spouseSigner) = await SeedPendingWithSpouseAsync();
        _heldSigner = await SeedAsync(_tenant, _customer, completedAt: DateTime.UtcNow.AddDays(-10), legalHold: true);
        _anotherCustomerSigner = await SeedAsync(_tenant, _anotherCustomer, completedAt: DateTime.UtcNow.AddDays(-5));
        _otherOfficeSigner = await SeedAsync(
            _other,
            _customer,
            completedAt: DateTime.UtcNow.AddDays(-1),
            formHint: OfficialFormHint.Form1040Family
        );

        await using var db = _database.NewContext(Guid.Empty);
        db.CustomerEmailProjections.Add(
            CustomerEmailProjection.ForNewCustomer(_tenant, _customer, "client@example.test", "Client Name")
        );
        db.CustomerEmailProjections.Add(
            CustomerEmailProjection.ForNewCustomer(_other, _customer, "client@example.test", "Client Name")
        );
        await db.SaveChangesAsync();
        await ExecuteAsync(
            """
            INSERT INTO dbo.SignedFieldValues (Id, SignerId, FieldId, Value, CapturedAtUtc)
            SELECT NEWID(), s.Id, f.Id, N'Client Name', SYSUTCDATETIME()
              FROM dbo.Signers s JOIN dbo.SignatureFields f ON f.SignerId = s.Id
            """
        );
    }

    public Task DisposeAsync() => _database.DropAsync();

    [Fact(Timeout = 120_000)]
    public async Task Erases_the_customer_signers_and_keeps_legal_holds()
    {
        var ack = await EraseAsync(_tenant, _customer, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("Signature", ack.Service);
        Assert.Equal(_erasureId, ack.ErasureId);
        // Dos firmantes y sus dos valores capturados.
        Assert.Equal(4, ack.AnonymizedRecords);
        Assert.Contains(SignatureCustomerErasureParticipant.RetainedLegalHold, ack.Retained);
        Assert.Contains(SignatureCustomerErasureParticipant.RetainedEsignEvidence, ack.Retained);

        foreach (var signerId in new[] { _returnSigner, _pendingSigner })
        {
            var signer = await SignerAsync(signerId);
            Assert.Equal($"deleted-{signerId:N}@erased.invalid", signer.Email);
            Assert.Equal(Signer.ErasedFullName, signer.FullName);
            Assert.Null(signer.Phone);
            Assert.Null(signer.ClientIp);
            Assert.Null(signer.UserAgent);
            Assert.Equal(string.Empty, await FieldValueAsync(signerId));
        }
        foreach (var signerId in new[] { _spouseSigner, _heldSigner, _anotherCustomerSigner, _otherOfficeSigner })
        {
            var signer = await SignerAsync(signerId);
            Assert.EndsWith("@example.test", signer.Email);
            Assert.NotEqual(Signer.ErasedFullName, signer.FullName);
            Assert.Equal("Client Name", await FieldValueAsync(signerId));
        }
        Assert.Equal("+15555550100", (await SignerAsync(_heldSigner)).Phone);

        await using var db = _database.NewContext(Guid.Empty);
        var projections = await db.CustomerEmailProjections.IgnoreQueryFilters().ToListAsync();
        Assert.Equal(_other, Assert.Single(projections).TenantId);
    }

    [Fact(Timeout = 120_000)]
    public async Task A_late_assignment_snapshot_does_not_bring_the_client_back()
    {
        await EraseAsync(_tenant, _customer, attempt: 1);

        await using (var db = _database.NewContext(Guid.Empty))
            await CustomerAssignmentsProjectionConsumer.Handle(
                new CustomerAssignmentsChangedIntegrationEvent
                {
                    TenantId = _tenant,
                    CustomerId = _customer,
                    AssigneeUserIds = [Guid.NewGuid()],
                    Version = DateTime.UtcNow.AddDays(1),
                },
                new CustomerAssignmentProjectionStore(db),
                db,
                new CorrelationContext(),
                CancellationToken.None
            );

        await using var check = _database.NewContext(Guid.Empty);
        Assert.False(
            await check
                .CustomerAssignmentProjections.IgnoreQueryFilters()
                .AnyAsync(a => a.TenantId == _tenant && a.CustomerId == _customer && a.UserId != Guid.Empty)
        );
    }

    [Fact(Timeout = 120_000)]
    public async Task Second_request_is_harmless()
    {
        await EraseAsync(_tenant, _customer, attempt: 1);

        var retry = await EraseAsync(_tenant, _customer, attempt: 2);

        Assert.NotNull(retry);
        Assert.Equal(0, retry.AnonymizedRecords);
        Assert.Equal(0, retry.DeletedRecords);
        Assert.Contains(SignatureCustomerErasureParticipant.RetainedLegalHold, retry.Retained);
    }

    [Fact(Timeout = 120_000)]
    public async Task Platform_tenant_or_empty_customer_erase_nothing()
    {
        Assert.Null(await EraseAsync(PlatformTenant.Id, _customer, attempt: 1));
        Assert.Null(await EraseAsync(_tenant, Guid.Empty, attempt: 1));
        Assert.EndsWith("@example.test", (await SignerAsync(_returnSigner)).Email);
    }

    [Fact(Timeout = 120_000)]
    public async Task Holds_count_legal_holds_and_the_last_signed_return_of_the_office()
    {
        await using var db = _database.NewContext(Guid.Empty);
        var reader = new CustomerErasureHoldsReader(db);

        var holds = await reader.ReadAsync(_tenant, _customer, CancellationToken.None);
        var anotherCustomer = await reader.ReadAsync(_tenant, _anotherCustomer, CancellationToken.None);
        var unknown = await reader.ReadAsync(_tenant, Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(1, holds.LegalHolds);
        // La solicitud en legal hold es más nueva pero no es una declaración; la de la otra oficina no cuenta.
        Assert.Equal(_returnSignedAt, holds.LastReturnSignedAtUtc!.Value, TimeSpan.FromSeconds(1));
        Assert.Equal(new CustomerErasureHoldsResponse(0, null), anotherCustomer);
        Assert.Equal(new CustomerErasureHoldsResponse(0, null), unknown);
    }

    // Las declaraciones firmadas antes de guardar la marca del formulario se reconocen por su nombre.
    [Theory(Timeout = 120_000)]
    [InlineData("Form 8879", "Return")]
    [InlineData("Return", "Form_1040_2025.pdf")]
    public async Task Holds_recognize_a_signed_return_without_form_hint_by_name(string title, string documentTitle)
    {
        var customer = Guid.NewGuid();
        var signedAt = DateTime.UtcNow.AddMonths(-2);
        await SeedAsync(_tenant, customer, signedAt, title: title, documentTitle: documentTitle);
        await SeedAsync(_tenant, customer, DateTime.UtcNow.AddDays(-3), title: "Engagement letter");

        await using var db = _database.NewContext(Guid.Empty);
        var holds = await new CustomerErasureHoldsReader(db).ReadAsync(_tenant, customer, CancellationToken.None);

        Assert.NotNull(holds.LastReturnSignedAtUtc);
        Assert.Equal(signedAt, holds.LastReturnSignedAtUtc.Value, TimeSpan.FromSeconds(1));
    }

    private async Task<CustomerErasureStepCompletedIntegrationEvent?> EraseAsync(
        Guid tenant,
        Guid customer,
        int attempt
    )
    {
        await using var db = _database.NewContext(Guid.Empty);
        await using var tx = await db.Database.BeginTransactionAsync();
        var ack = await SignatureCustomerErasureConsumer.Handle(
            new CustomerErasureRequestedIntegrationEvent
            {
                TenantId = tenant,
                CustomerId = customer,
                ErasureId = _erasureId,
                RequestedByUserId = Guid.NewGuid(),
                RequestedAtUtc = DateTime.UtcNow,
                Attempt = attempt,
            },
            new SignatureCustomerErasureParticipant(db),
            db,
            NullLogger<CustomerErasureRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );
        await tx.CommitAsync();
        return ack;
    }

    // Solicitud de un firmante mapeado al cliente, completada si se pide.
    private async Task<Guid> SeedAsync(
        Guid tenant,
        Guid customer,
        DateTime completedAt,
        OfficialFormHint? formHint = null,
        bool legalHold = false,
        string title = "Return",
        string documentTitle = "Return"
    )
    {
        var (request, signer) = Draft(tenant, customer, formHint, title, documentTitle);
        Assert.True(request.Send(completedAt.AddDays(-1)).IsSuccess);
        Assert.True(request.MarkSignerSigned(signer.Id, completedAt, "127.0.0.1", "tests").IsSuccess);
        if (legalHold)
            Assert.True(request.PlaceLegalHold(Guid.NewGuid(), "Litigation").IsSuccess);
        await SaveAsync(tenant, request);
        return signer.Id;
    }

    private async Task<(Guid Client, Guid Spouse)> SeedPendingWithSpouseAsync()
    {
        var (request, signer) = Draft(_tenant, _customer, null);
        var spouse = request
            .AddSigner(
                TestSignatureLimits.Default,
                SignerEmail.Create("spouse@example.test").Value,
                SignerFullName.Create("Spouse Name").Value,
                null
            )
            .Value;
        Assert.True(
            request
                .PlaceField(
                    TestSignatureLimits.MaxFieldsPerSigner,
                    spouse.Id,
                    request.Documents[0].Id,
                    SignatureFieldKind.Signature,
                    FieldPosition.Create(1, 0.5, 0.1, 0.2, 0.05).Value,
                    null,
                    true
                )
                .IsSuccess
        );
        Assert.True(request.Send(DateTime.UtcNow.AddDays(-1)).IsSuccess);
        await SaveAsync(_tenant, request);
        return (signer.Id, spouse.Id);
    }

    private static (SignatureRequest Request, Signer Signer) Draft(
        Guid tenant,
        Guid customer,
        OfficialFormHint? formHint,
        string title = "Return",
        string documentTitle = "Return"
    )
    {
        var limits = TestSignatureLimits.Default;
        var request = SignatureRequest
            .CreateDraft(limits, tenant, Guid.NewGuid(), title, null, "Fiscal", 72, false, false, false)
            .Value;
        var document = request.AddDocument(limits, Guid.NewGuid(), documentTitle).Value;
        var signer = request
            .AddSigner(
                limits,
                SignerEmail.Create("client@example.test").Value,
                SignerFullName.Create("Client Name").Value,
                customer,
                SignerPhoneNumber.Create("+15555550100").Value
            )
            .Value;
        Assert.True(
            request
                .PlaceField(
                    TestSignatureLimits.MaxFieldsPerSigner,
                    signer.Id,
                    document.Id,
                    SignatureFieldKind.Signature,
                    FieldPosition.Create(1, 0.1, 0.1, 0.2, 0.05).Value,
                    null,
                    true
                )
                .IsSuccess
        );
        Assert.True(
            request
                .AttachVerifiedDocument(
                    document.Id,
                    VerifiedDocument.Create(DocumentHash.Create(new string('a', 64)).Value, 5, formHint).Value
                )
                .IsSuccess
        );
        return (request, signer);
    }

    private async Task SaveAsync(Guid tenant, SignatureRequest request)
    {
        await using var db = _database.NewContext(tenant);
        db.SignatureRequests.Add(request);
        await db.SaveChangesAsync();
    }

    private async Task<(string Email, string FullName, string? Phone, string? ClientIp, string? UserAgent)> SignerAsync(
        Guid signerId
    )
    {
        await using var connection = new SqlConnection(_database.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT Email, FullName, PhoneNumber, ClientIp, UserAgent FROM dbo.Signers WHERE Id = @id";
        command.Parameters.AddWithValue("@id", signerId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        string? Nullable(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
        return (reader.GetString(0), reader.GetString(1), Nullable(2), Nullable(3), Nullable(4));
    }

    private async Task<string> FieldValueAsync(Guid signerId)
    {
        await using var connection = new SqlConnection(_database.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT TOP 1 Value FROM dbo.SignedFieldValues WHERE SignerId = @id";
        command.Parameters.AddWithValue("@id", signerId);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqlConnection(_database.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
