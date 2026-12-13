using Amazon.S3;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Minio;
using Minio.DataModel;
using Minio.DataModel.Args;
using Minio.DataModel.ILM;
using Minio.DataModel.Tags;
using Minio.Exceptions;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

public sealed class MinioObjectStorage(
    IMinioClient client,
    [FromKeyedServices("public")] IMinioClient publicClient,
    IAmazonS3 s3
) : IObjectStorage, IObjectPrefixSweeper
{
    public async Task<int> DeleteUnderPrefixAsync(
        string bucket,
        string prefix,
        IReadOnlySet<string> keep,
        CancellationToken ct
    )
    {
        // Se lista primero y se borra después: borrar mientras se pagina el listado puede saltar claves.
        var versions = new List<(string Key, string? VersionId)>();
        await foreach (var item in s3.ListAllVersionsAsync(bucket, prefix, ct))
        {
            if (item.Key.StartsWith(prefix, StringComparison.Ordinal) && !keep.Contains(item.Key))
                versions.Add((item.Key, string.IsNullOrEmpty(item.VersionId) ? null : item.VersionId));
        }

        foreach (var (key, versionId) in versions)
        {
            var args = new RemoveObjectArgs().WithBucket(bucket).WithObject(key);
            await client.RemoveObjectAsync(versionId is null ? args : args.WithVersionId(versionId), ct);
        }
        return versions.Select(v => v.Key).Distinct(StringComparer.Ordinal).Count();
    }

    public async Task<PresignedUpload> CreateUploadPolicyAsync(
        string bucket,
        string objectKey,
        string contentType,
        long exactSizeBytes,
        TimeSpan lifetime,
        CancellationToken ct
    )
    {
        ct.ThrowIfCancellationRequested();
        var policy = new PostPolicy();
        policy.SetBucket(bucket);
        policy.SetKey(objectKey);
        policy.SetExpires(DateTime.UtcNow.Add(lifetime));
        policy.SetContentType(contentType);

        // S3 aplica content-length-range al cuerpo multipart completo, no solo al archivo.
        // Se admite margen para los campos y boundaries; CompleteUploadHandler comprueba
        // después que el objeto tenga exactamente el tamaño declarado.
        const long multipartOverheadBytes = 64 * 1024;
        policy.SetContentRange(exactSizeBytes, checked(exactSizeBytes + multipartOverheadBytes));

        // URL presignada -> debe apuntar al dominio publico que el navegador puede
        // alcanzar directo, no a la red interna de Docker.
        var (url, formData) = await publicClient.PresignedPostPolicyAsync(policy);

        // El SDK de MinIO agrega la condicion Content-Type al policy firmado (SetContentType
        // arriba) pero NO devuelve ese campo en formData — solo los campos de firma
        // (bucket/key/policy/x-amz-*). Sin esto, ningun caller (Postman, un frontend) puede
        // satisfacer su propio policy: el POST a MinIO siempre rechaza con
        // AccessDenied "Policy Condition failed" por falta del campo Content-Type.
        var result = new Dictionary<string, string>(formData, StringComparer.Ordinal)
        {
            ["Content-Type"] = contentType,
        };
        return new PresignedUpload(url, result);
    }

    public async Task<Uri> PresignGetAsync(string bucket, string objectKey, TimeSpan lifetime, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var url = await publicClient.PresignedGetObjectAsync(
            new PresignedGetObjectArgs().WithBucket(bucket).WithObject(objectKey).WithExpiry((int)lifetime.TotalSeconds)
        );
        return new Uri(url);
    }

    public async Task<Uri> PresignGetAsync(
        string bucket,
        string objectKey,
        TimeSpan lifetime,
        string contentDisposition,
        CancellationToken ct
    )
    {
        ct.ThrowIfCancellationRequested();
        var url = await publicClient.PresignedGetObjectAsync(
            new PresignedGetObjectArgs()
                .WithBucket(bucket)
                .WithObject(objectKey)
                .WithExpiry((int)lifetime.TotalSeconds)
                .WithHeaders(new Dictionary<string, string> { ["response-content-disposition"] = contentDisposition })
        );
        return new Uri(url);
    }

    public async Task<long> GetSizeAsync(string bucket, string objectKey, CancellationToken ct)
    {
        var stat = await client.StatObjectAsync(new StatObjectArgs().WithBucket(bucket).WithObject(objectKey), ct);
        return stat.Size;
    }

    public async Task<bool> ExistsAsync(string bucket, string objectKey, CancellationToken ct)
    {
        try
        {
            await client.StatObjectAsync(new StatObjectArgs().WithBucket(bucket).WithObject(objectKey), ct);
            return true;
        }
        catch (ObjectNotFoundException)
        {
            return false;
        }
    }

    public Task DownloadAsync(string bucket, string objectKey, Stream destination, CancellationToken ct) =>
        client.GetObjectAsync(
            new GetObjectArgs()
                .WithBucket(bucket)
                .WithObject(objectKey)
                // OJO: WithCallbackStream tiene 2 overloads — Action<Stream> (sincrono) y
                // Func<Stream, CancellationToken, Task> (async de verdad). Un lambda de UN
                // solo parametro (`source => ...`) matchea el overload Action<Stream>, y el
                // compilador lo compila como `async void`: el SDK lo trata como sincrono, no
                // lo espera, y dispone el stream de la respuesta HTTP antes de que la
                // continuacion async termine de copiar -> ObjectDisposedException en un hilo
                // aparte que ningun try/catch del caller puede atrapar. Pasando el callback de
                // 2 parametros forzamos el overload Task-returning, que el SDK SI espera.
                .WithCallbackStream(async (source, innerCt) => await source.CopyToAsync(destination, innerCt)),
            ct
        );

    public Task CopyAsync(string sourceBucket, string objectKey, string destinationBucket, CancellationToken ct) =>
        client.CopyObjectAsync(
            new CopyObjectArgs()
                .WithBucket(destinationBucket)
                .WithObject(objectKey)
                .WithCopyObjectSource(new CopySourceObjectArgs().WithBucket(sourceBucket).WithObject(objectKey)),
            ct
        );

    public Task CopyAsync(
        string sourceBucket,
        string sourceObjectKey,
        string destinationBucket,
        string destinationObjectKey,
        CancellationToken ct
    ) =>
        client.CopyObjectAsync(
            new CopyObjectArgs()
                .WithBucket(destinationBucket)
                .WithObject(destinationObjectKey)
                .WithCopyObjectSource(new CopySourceObjectArgs().WithBucket(sourceBucket).WithObject(sourceObjectKey)),
            ct
        );

    public Task DeleteAsync(string bucket, string objectKey, CancellationToken ct) =>
        client.RemoveObjectAsync(new RemoveObjectArgs().WithBucket(bucket).WithObject(objectKey), ct);

    public Task SetObjectTagsAsync(
        string bucket,
        string objectKey,
        IReadOnlyDictionary<string, string> tags,
        CancellationToken ct
    ) =>
        client.SetObjectTagsAsync(
            new SetObjectTagsArgs()
                .WithBucket(bucket)
                .WithObject(objectKey)
                .WithTagging(new Tagging(tags.ToDictionary(t => t.Key, t => t.Value), isObjects: true)),
            ct
        );

    public async Task DeleteAllVersionsAsync(string bucket, string objectKey, CancellationToken ct)
    {
        // El listado por prefijo trae también claves que empiezan igual: solo se borra la clave exacta.
        var versions = new List<string>();
        await foreach (var item in s3.ListAllVersionsAsync(bucket, objectKey, ct))
        {
            if (string.Equals(item.Key, objectKey, StringComparison.Ordinal) && !string.IsNullOrEmpty(item.VersionId))
                versions.Add(item.VersionId);
        }

        foreach (var versionId in versions)
            await client.RemoveObjectAsync(
                new RemoveObjectArgs().WithBucket(bucket).WithObject(objectKey).WithVersionId(versionId),
                ct
            );

        // Sin versiones listadas (bucket sin versionado): borrado normal, idempotente.
        if (versions.Count == 0)
            await DeleteAsync(bucket, objectKey, ct);
    }
}

public sealed class MinioBucketBootstrapper(
    IMinioClient client,
    IOptions<CloudStorageOptions> storageOptions,
    IOptions<MinioOptions> minioOptions,
    ILogger<MinioBucketBootstrapper> logger
) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        const int maxAttempts = 10;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                await EnsureBucketsAsync(cancellationToken);
                return;
            }
            catch (Exception) when (attempt < maxAttempts)
            {
                await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
            }
        }
    }

    private async Task EnsureBucketsAsync(CancellationToken cancellationToken)
    {
        var options = storageOptions.Value;
        string[] buckets = [options.MainBucket, options.TempBucket, options.QuarantineBucket, options.HeldBucket];
        foreach (var bucket in buckets)
        {
            var exists = await client.BucketExistsAsync(new BucketExistsArgs().WithBucket(bucket), cancellationToken);
            if (!exists)
                await client.MakeBucketAsync(new MakeBucketArgs().WithBucket(bucket), cancellationToken);
        }

        await client.SetVersioningAsync(
            new SetVersioningArgs().WithBucket(options.MainBucket).WithVersioningEnabled(),
            cancellationToken
        );

        // Fase D0 — defensa en profundidad: SaveFileFromSourceHandler borra el objeto
        // fuente tras copiarlo, pero si ese borrado falla (o un servicio llamador nunca
        // llega a publicar el evento tras el PUT) esta regla lo limpia sola a las 24h en
        // vez de dejar basura indefinida bajo el prefijo de cada servicio.
        var lifecycle = new LifecycleConfiguration([
            new LifecycleRule(
                abortIncompleteMultipartUpload: null,
                id: "taxvision-temp-24h-ttl",
                expiration: new Expiration { Days = 1 },
                transition: null,
                filter: null,
                noncurrentVersionExpiration: null,
                noncurrentVersionTransition: null,
                status: LifecycleRule.LifecycleRuleStatusEnabled
            ),
        ]);
        await client.SetBucketLifecycleAsync(
            new SetBucketLifecycleArgs().WithBucket(options.TempBucket).WithLifecycleConfiguration(lifecycle),
            cancellationToken
        );

        await EnsureMainBucketAvatarRuleAsync(options.MainBucket, cancellationToken);
        await EnsureNoncurrentVersionRuleAsync(
            options.MainBucket,
            options.NoncurrentVersionRetentionDays,
            cancellationToken
        );
        await EnsureQuarantinePurgedRuleAsync(
            options.QuarantineBucket,
            options.QuarantinePurgedRetentionDays,
            cancellationToken
        );

        // D-84 (SP-15): no lanza; sin KMS deja el error en el log y el arranque sigue.
        await MinioBucketEncryption.EnsureAsync(
            client,
            buckets,
            minioOptions.Value.EncryptAtRest,
            logger,
            cancellationToken
        );
    }

    // Se mezcla con las reglas que ya tenga el bucket principal (un Set reemplaza la config entera).
    private async Task EnsureMainBucketAvatarRuleAsync(string mainBucket, CancellationToken cancellationToken)
    {
        var merged = MainBucketLifecycle.MergeAvatarRule(await ReadLifecycleAsync(mainBucket, cancellationToken));
        if (merged is null)
            return;
        await client.SetBucketLifecycleAsync(
            new SetBucketLifecycleArgs().WithBucket(mainBucket).WithLifecycleConfiguration(merged),
            cancellationToken
        );
    }

    // F2-01 (D-71): versiones viejas a los N días; 0 = apagada. Mezcla con las reglas existentes.
    private async Task EnsureNoncurrentVersionRuleAsync(
        string mainBucket,
        int retentionDays,
        CancellationToken cancellationToken
    )
    {
        var merged = MainBucketLifecycle.MergeNoncurrentVersionRule(
            await ReadLifecycleAsync(mainBucket, cancellationToken),
            retentionDays
        );
        if (merged is null)
            return;
        if (merged.Rules.Count == 0)
        {
            await client.RemoveBucketLifecycleAsync(
                new RemoveBucketLifecycleArgs().WithBucket(mainBucket),
                cancellationToken
            );
            return;
        }
        await client.SetBucketLifecycleAsync(
            new SetBucketLifecycleArgs().WithBucket(mainBucket).WithLifecycleConfiguration(merged),
            cancellationToken
        );
    }

    // CST-18: vence purged/ en cuarentena; mezcla con las reglas existentes.
    private async Task EnsureQuarantinePurgedRuleAsync(
        string quarantineBucket,
        int retentionDays,
        CancellationToken cancellationToken
    )
    {
        var merged = QuarantineBucketLifecycle.MergePurgedRule(
            await ReadLifecycleAsync(quarantineBucket, cancellationToken),
            retentionDays
        );
        if (merged is null)
            return;
        await client.SetBucketLifecycleAsync(
            new SetBucketLifecycleArgs().WithBucket(quarantineBucket).WithLifecycleConfiguration(merged),
            cancellationToken
        );
    }

    private async Task<LifecycleConfiguration?> ReadLifecycleAsync(string bucket, CancellationToken cancellationToken)
    {
        try
        {
            return await client.GetBucketLifecycleAsync(
                new GetBucketLifecycleArgs().WithBucket(bucket),
                cancellationToken
            );
        }
        catch (MinioException ex) when (MainBucketLifecycle.IsMissingConfiguration(ex))
        {
            return null;
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Regla de lifecycle del bucket principal (versionado): las versiones NO actuales de objetos con la
/// etiqueta kind=avatar expiran al día. Así una foto de perfil borrada o reemplazada no queda para
/// siempre como versión vieja. Los demás documentos conservan su historial de versiones intacto.
/// </summary>
public static class MainBucketLifecycle
{
    public const string AvatarRuleId = "taxvision-avatars-noncurrent-1d";

    // F2-01 (D-71): versiones viejas de todo el bucket; la versión actual nunca vence.
    public const string NoncurrentVersionRuleId = "taxvision-noncurrent-versions";

    public static LifecycleRule NoncurrentVersionRule(int days) =>
        new(
            abortIncompleteMultipartUpload: null,
            id: NoncurrentVersionRuleId,
            expiration: null,
            transition: null,
            filter: new RuleFilter { Prefix = "" },
            noncurrentVersionExpiration: new NoncurrentVersionExpiration((uint)days, null),
            noncurrentVersionTransition: null,
            status: LifecycleRule.LifecycleRuleStatusEnabled
        );

    /// <summary>
    /// Null si no hay nada que escribir. Con días &gt; 0 agrega o actualiza la regla; con 0 la quita si estaba
    /// (puede quedar una config sin reglas: el que llama borra el lifecycle entero).
    /// </summary>
    public static LifecycleConfiguration? MergeNoncurrentVersionRule(LifecycleConfiguration? current, int days)
    {
        var rules = current?.Rules?.ToList() ?? [];
        var existing = rules.FirstOrDefault(r => r.ID == NoncurrentVersionRuleId);
        if (days <= 0)
        {
            if (existing is null)
                return null;
            rules.Remove(existing);
            return new LifecycleConfiguration(rules);
        }
        if (
            existing is not null
            && existing.Status == LifecycleRule.LifecycleRuleStatusEnabled
            && existing.NoncurrentVersionExpirationObject?.NoncurrentDays == days
        )
            return null;

        rules.RemoveAll(r => r.ID == NoncurrentVersionRuleId);
        rules.Add(NoncurrentVersionRule(days));
        return new LifecycleConfiguration(rules);
    }

    public static LifecycleRule AvatarRule() =>
        new(
            abortIncompleteMultipartUpload: null,
            id: AvatarRuleId,
            expiration: null,
            transition: null,
            filter: new RuleFilter
            {
                // And(prefijo + etiqueta): forma XML estándar de S3 para filtrar por etiqueta.
                TheAndOperator = new AndOperator(
                    "tenants/",
                    new Dictionary<string, string> { [StorageObjectTags.KindKey] = StorageObjectTags.AvatarKind }
                ),
            },
            noncurrentVersionExpiration: new NoncurrentVersionExpiration(1, null),
            noncurrentVersionTransition: null,
            status: LifecycleRule.LifecycleRuleStatusEnabled
        );

    /// <summary>Null si la regla ya está tal cual (no hace falta escribir); si no, la config con la regla agregada o reemplazada.</summary>
    public static LifecycleConfiguration? MergeAvatarRule(LifecycleConfiguration? current)
    {
        var rules = current?.Rules?.ToList() ?? [];
        var existing = rules.FirstOrDefault(r => r.ID == AvatarRuleId);
        if (existing is not null && IsUpToDate(existing))
            return null;

        rules.RemoveAll(r => r.ID == AvatarRuleId);
        rules.Add(AvatarRule());
        return new LifecycleConfiguration(rules);
    }

    /// <summary>
    /// Bucket sin lifecycle. El SDK 7.0.0 no lo reporta como ErrorResponseException sino como
    /// UnexpectedMinioException con este texto (medido contra MinIO local); se aceptan las dos formas.
    /// Cualquier otro error se propaga: tratarlo como "vacío" pisaría las reglas existentes.
    /// </summary>
    public static bool IsMissingConfiguration(MinioException ex) =>
        IsMissingConfiguration((ex as ErrorResponseException)?.Response?.Code)
        || ex.Message.Contains("lifecycle configuration does not exist", StringComparison.OrdinalIgnoreCase)
        || (
            ex.ServerMessage?.Contains("lifecycle configuration does not exist", StringComparison.OrdinalIgnoreCase)
            ?? false
        );

    public static bool IsMissingConfiguration(string? errorCode) =>
        string.Equals(errorCode, "NoSuchLifecycleConfiguration", StringComparison.Ordinal);

    private static bool IsUpToDate(LifecycleRule rule) =>
        rule.Status == LifecycleRule.LifecycleRuleStatusEnabled
        && rule.NoncurrentVersionExpirationObject?.NoncurrentDays == 1
        && rule.Filter?.TheAndOperator?.Tags?.Any(t =>
            t.Key == StorageObjectTags.KindKey && t.Value == StorageObjectTags.AvatarKind
        ) == true;
}

/// <summary>
/// CST-18: la purga copia la evidencia de cuarentena a purged/ (objeto nuevo) y esta regla vence ese prefijo a
/// los N días. S3 cuenta desde la creación del objeto, que es la fecha de la purga.
/// </summary>
public static class QuarantineBucketLifecycle
{
    public const string PurgedRuleId = "taxvision-quarantine-purged";

    public static LifecycleRule PurgedRule(int retentionDays) =>
        new(
            abortIncompleteMultipartUpload: null,
            id: PurgedRuleId,
            expiration: new Expiration { Days = retentionDays },
            transition: null,
            filter: new RuleFilter { Prefix = QuarantinePurgedObjects.Prefix },
            noncurrentVersionExpiration: null,
            noncurrentVersionTransition: null,
            status: LifecycleRule.LifecycleRuleStatusEnabled
        );

    /// <summary>Null si la regla ya está con esos días; si no, la config con la regla agregada o reemplazada.</summary>
    public static LifecycleConfiguration? MergePurgedRule(LifecycleConfiguration? current, int retentionDays)
    {
        var rules = current?.Rules?.ToList() ?? [];
        var existing = rules.FirstOrDefault(r => r.ID == PurgedRuleId);
        if (existing is not null && IsUpToDate(existing, retentionDays))
            return null;

        rules.RemoveAll(r => r.ID == PurgedRuleId);
        rules.Add(PurgedRule(retentionDays));
        return new LifecycleConfiguration(rules);
    }

    private static bool IsUpToDate(LifecycleRule rule, int retentionDays) =>
        rule.Status == LifecycleRule.LifecycleRuleStatusEnabled
        && rule.Expiration?.Days == retentionDays
        && rule.Filter?.Prefix == QuarantinePurgedObjects.Prefix
        && rule.Filter.TheAndOperator is null
        && rule.Filter.Tag is null;
}
