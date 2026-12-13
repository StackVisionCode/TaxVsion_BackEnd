using System.Reflection;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Files.Commands;
using TaxVision.CloudStorage.Application.Files.SignedDocuments;
using TaxVision.CloudStorage.Domain.Files;

namespace TaxVision.CloudStorage.Tests.Application.SignedDocuments;

/// <summary>
/// PB-11: el PDF firmado y el acta no se mandan a la papelera desde la biblioteca mientras su solicitud de firma
/// esté en plazo o bajo legal hold; la respuesta dice el motivo. CP-16: la purga de Firmas sí los borra.
/// </summary>
public sealed class SignedDocumentDeletionTests
{
    private static readonly StorageActorScope Staff = new(false, null);
    private static readonly RequestAuditContext Audit = new("127.0.0.1", "tests", "corr-pb11");

    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _request = Guid.NewGuid();
    private readonly FakeFileObjectRepository _files = new();
    private readonly FakeSignatureRequestRetentions _retentions;
    private readonly FakeMessageBus _bus = new();

    public SignedDocumentDeletionTests() => _retentions = new FakeSignatureRequestRetentions(_files);

    [Theory]
    [InlineData("sealed")]
    [InlineData("certificate")]
    public async Task A_signed_file_within_its_retention_is_not_deleted(string role)
    {
        var file = Signed(role);
        Retain(DateTime.UtcNow.AddYears(6), legalHold: false);

        var result = await DeleteAsync(file);

        Assert.Equal(FileErrors.SignatureRetention, result.Error);
        Assert.Equal(FileStatus.Available, file.Status);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task A_signed_file_whose_request_is_on_legal_hold_is_not_deleted_even_after_its_retention()
    {
        var file = Signed("sealed");
        Retain(DateTime.UtcNow.AddDays(-1), legalHold: true);

        var result = await DeleteAsync(file);

        Assert.Equal(FileErrors.SignatureLegalHold, result.Error);
        Assert.Equal(FileStatus.Available, file.Status);
    }

    // Sin dato de Firmas (solicitudes anteriores al cambio) no se borra: se asume en plazo.
    [Fact]
    public async Task A_signed_file_without_retention_data_is_kept()
    {
        var file = Signed("sealed");

        var result = await DeleteAsync(file);

        Assert.Equal(FileErrors.SignatureRetention, result.Error);
    }

    [Fact]
    public async Task A_signed_file_past_its_retention_goes_to_the_recycle_bin()
    {
        var file = Signed("certificate");
        Retain(DateTime.UtcNow.AddDays(-1), legalHold: false);

        var result = await DeleteAsync(file);

        Assert.True(result.IsSuccess);
        Assert.Equal(FileStatus.SoftDeleted, file.Status);
    }

    [Fact]
    public async Task The_original_to_sign_is_not_protected()
    {
        var file = Signed("original");

        var result = await DeleteAsync(file);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task A_newer_retention_state_replaces_the_stored_one_and_an_older_one_is_ignored()
    {
        var now = DateTime.UtcNow;
        await RetentionChangedAsync(now.AddYears(7), legalHold: true, changedAtUtc: now);
        await RetentionChangedAsync(now.AddYears(7), legalHold: false, changedAtUtc: now.AddMinutes(-5));

        var stored = Assert.Single(_retentions.Rows);
        Assert.True(stored.LegalHold);

        await RetentionChangedAsync(now.AddYears(7), legalHold: false, changedAtUtc: now.AddMinutes(1));
        Assert.False(Assert.Single(_retentions.Rows).LegalHold);
    }

    // CP-16: la purga de la solicitud manda a la papelera el PDF firmado, el acta, el original y las imágenes
    // de firma, y olvida su plazo. Un archivo de otra solicitud no se toca.
    [Fact]
    public async Task Purging_the_request_deletes_its_pdfs_certificate_and_signature_images()
    {
        var sealedFile = Signed("sealed");
        var certificate = Signed("certificate");
        var original = Signed("original");
        var image = File(OwnerType.Signature, Guid.NewGuid());
        var other = Signed("sealed", requestId: Guid.NewGuid());
        Retain(DateTime.UtcNow.AddDays(-1), legalHold: false);

        await PurgedAsync(image.Id);

        Assert.All(
            new[] { sealedFile, certificate, original, image },
            file => Assert.Equal(FileStatus.SoftDeleted, file.Status)
        );
        Assert.Equal(FileStatus.Available, other.Status);
        Assert.Empty(_retentions.Rows);
        Assert.Equal(4, _bus.Published.OfType<FileDeletedIntegrationEvent>().Count());
    }

    private FileObject Signed(string role, Guid? requestId = null)
    {
        var file = File(OwnerType.Customer, Guid.NewGuid());
        Assert.True(
            file.DeclareSource(
                FileSourceDeclaration.Create("signature", "signature_request", requestId ?? _request, role, null).Value,
                DateTime.UtcNow
            ).IsSuccess
        );
        return file;
    }

    private FileObject File(OwnerType owner, Guid ownerId)
    {
        var now = DateTime.UtcNow;
        var file = FileObject
            .Register(
                Guid.NewGuid(),
                _tenant,
                owner,
                ownerId,
                FolderType.Signatures,
                2026,
                ObjectKey.Create($"tenants/{_tenant:N}/signatures/{Guid.NewGuid():N}.pdf").Value,
                "return_Signed.pdf",
                "application/pdf",
                10,
                Guid.NewGuid(),
                now,
                now.AddHours(1)
            )
            .Value;
        Assert.True(file.MarkPendingScan(now).IsSuccess);
        Assert.True(file.MarkScanning().IsSuccess);
        Assert.True(
            file.MarkAvailable(ChecksumSha256.Create(new string('a', 64)).Value, "application/pdf", now).IsSuccess
        );
        _files.Seed(file);
        return file;
    }

    private void Retain(DateTime retainUntilUtc, bool legalHold) =>
        _retentions.Add(
            SignatureRequestRetention.Create(
                _tenant,
                _request,
                retainUntilUtc.AddYears(-7),
                retainUntilUtc,
                legalHold,
                DateTime.UtcNow
            )
        );

    private Task<Result> DeleteAsync(FileObject file) =>
        InvokeAsync<Result>(
            typeof(DeleteFileHandler),
            new DeleteFileCommand(_tenant, Guid.NewGuid(), Staff, file.Id, Audit)
        );

    private Task RetentionChangedAsync(DateTime retainUntilUtc, bool legalHold, DateTime changedAtUtc) =>
        InvokeAsync<object>(
            typeof(SignatureRequestRetentionChangedConsumer),
            new SignatureRequestRetentionChangedIntegrationEvent
            {
                TenantId = _tenant,
                SignatureRequestId = _request,
                CompletedAtUtc = retainUntilUtc.AddYears(-7),
                RetainUntilUtc = retainUntilUtc,
                LegalHold = legalHold,
                ChangedAtUtc = changedAtUtc,
            }
        );

    private Task PurgedAsync(params Guid[] imageFileIds) =>
        InvokeAsync<object>(
            typeof(SignatureRequestPurgedConsumer),
            new SignatureRequestPurgedIntegrationEvent
            {
                TenantId = _tenant,
                CorrelationId = "corr-cp16",
                SignatureRequestId = _request,
                PurgedAtUtc = DateTime.UtcNow,
                SignatureImageFileIds = imageFileIds,
            }
        );

    // Invoca el Handle del mensaje resolviendo sus parámetros por tipo.
    private async Task<T> InvokeAsync<T>(Type handler, object message)
    {
        object[] services =
        [
            _files,
            _retentions,
            new FakeStorageAuditRepository(),
            new FakeStoragePlatformSettingsProvider(),
            new FakeSystemClock(DateTime.UtcNow),
            new FakeUnitOfWork(),
            _bus,
            new NoopCorrelation(),
            NullLogger<SignatureRequestRetention>.Instance,
        ];
        var method = handler
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(candidate =>
                candidate.Name == "Handle" && candidate.GetParameters()[0].ParameterType == message.GetType()
            );
        var arguments = method
            .GetParameters()
            .Select(parameter =>
                parameter.Position == 0 ? message
                : parameter.ParameterType == typeof(CancellationToken) ? CancellationToken.None
                : services.FirstOrDefault(parameter.ParameterType.IsInstanceOfType)
                    ?? throw new InvalidOperationException($"Sin doble para {parameter.ParameterType.Name}.")
            )
            .ToArray();
        var task = (Task)method.Invoke(null, arguments)!;
        await task;
        return task.GetType().GetProperty("Result")?.GetValue(task) is T value ? value : default!;
    }

    private sealed class NoopCorrelation : ICorrelationContext
    {
        public string CorrelationId { get; private set; } = "corr-1";

        public void Set(string correlationId) => CorrelationId = correlationId;

        public IDisposable Push(string correlationId)
        {
            CorrelationId = correlationId;
            return new Scope();
        }

        private sealed class Scope : IDisposable
        {
            public void Dispose() { }
        }
    }
}

/// <summary>Plazos en memoria; los archivos de la purga salen del repositorio de archivos falso.</summary>
internal sealed class FakeSignatureRequestRetentions(FakeFileObjectRepository files)
    : ISignatureRequestRetentionRepository
{
    public List<SignatureRequestRetention> Rows { get; } = [];

    public Task<SignatureRequestRetention?> GetAsync(Guid tenantId, Guid signatureRequestId, CancellationToken ct) =>
        Task.FromResult(Rows.FirstOrDefault(row => row.TenantId == tenantId && row.Id == signatureRequestId));

    public void Add(SignatureRequestRetention retention) => Rows.Add(retention);

    public void Remove(SignatureRequestRetention retention) => Rows.Remove(retention);

    public Task<IReadOnlyList<FileObject>> ListFilesForPurgeAsync(
        Guid tenantId,
        Guid signatureRequestId,
        IReadOnlyCollection<Guid> signatureImageFileIds,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<FileObject>>(
            files
                .All()
                .Where(file =>
                    file.TenantId == tenantId
                    && (
                        (
                            file.SourceResourceType == SignedDocumentGuard.SignatureRequestResource
                            && file.SourceResourceId == signatureRequestId
                        ) || (signatureImageFileIds.Contains(file.Id) && file.OwnerType == OwnerType.Signature)
                    )
                )
                .ToList()
        );
}
