using System.Reflection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Minio;
using Minio.DataModel.Encryption;
using Minio.Exceptions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Infrastructure.Storage;

namespace TaxVision.CloudStorage.Tests.Storage;

/// <summary>
/// D-84 (SP-15): con <c>Minio:EncryptAtRest</c> cada bucket queda con cifrado por defecto SSE-S3 al arrancar. Es
/// idempotente y, si MinIO no tiene KMS, deja un error claro en el log sin tumbar el arranque. Apagado no toca nada.
/// </summary>
public sealed class MinioBucketEncryptionTests
{
    private static readonly string[] Buckets =
    [
        "taxvision-storage",
        "taxvision-temp",
        "taxvision-quarantine",
        "taxvision-held",
    ];

    [Fact]
    public async Task Switched_off_it_does_not_touch_the_buckets()
    {
        var fake = FakeMinio.Create();

        var failed = await MinioBucketEncryption.EnsureAsync(
            fake.Client,
            Buckets,
            enabled: false,
            NullLogger.Instance,
            CancellationToken.None
        );

        Assert.Empty(failed);
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public async Task Switched_on_every_bucket_gets_SSE_S3_by_default()
    {
        var fake = FakeMinio.Create();

        var failed = await MinioBucketEncryption.EnsureAsync(
            fake.Client,
            Buckets,
            enabled: true,
            NullLogger.Instance,
            CancellationToken.None
        );

        Assert.Empty(failed);
        Assert.Equal(Buckets, fake.EncryptionWrites.Select(w => w.Bucket).ToArray());
        Assert.All(fake.EncryptionWrites, w => Assert.Equal("AES256", w.Config?.Rule?.Apply?.SSEAlgorithm));
    }

    [Fact]
    public async Task Buckets_already_encrypted_are_left_as_they_are()
    {
        var fake = FakeMinio.Create();
        fake.Encrypted.Add("taxvision-storage");
        fake.Encrypted.Add("taxvision-held");

        await MinioBucketEncryption.EnsureAsync(
            fake.Client,
            Buckets,
            enabled: true,
            NullLogger.Instance,
            CancellationToken.None
        );

        Assert.Equal(["taxvision-temp", "taxvision-quarantine"], fake.EncryptionWrites.Select(w => w.Bucket).ToArray());
    }

    [Fact]
    public async Task Without_KMS_it_logs_a_clear_error_and_does_not_throw()
    {
        var fake = FakeMinio.Create();
        fake.EncryptionWriteFailure = new UnexpectedMinioException(
            "Server side encryption specified but KMS is not configured"
        );
        var logger = new ListLogger<MinioBucketEncryptionTests>();

        var failed = await MinioBucketEncryption.EnsureAsync(
            fake.Client,
            Buckets,
            enabled: true,
            logger,
            CancellationToken.None
        );

        Assert.Equal(Buckets, failed.ToArray());
        var errors = logger.Entries.Where(e => e.Level == LogLevel.Error).ToList();
        Assert.Equal(Buckets.Length, errors.Count);
        Assert.All(errors, e => Assert.Contains("MINIO_KMS_SECRET_KEY", e.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_bootstrapper_keeps_starting_when_MinIO_has_no_KMS()
    {
        var fake = FakeMinio.Create();
        fake.EncryptionWriteFailure = new UnexpectedMinioException(
            "Server side encryption specified but KMS is not configured"
        );
        var logger = new ListLogger<MinioBucketBootstrapper>();
        var bootstrapper = new MinioBucketBootstrapper(
            fake.Client,
            Options.Create(new CloudStorageOptions()),
            Options.Create(new MinioOptions { EncryptAtRest = true }),
            logger
        );
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        await bootstrapper.StartAsync(timeout.Token);

        // Un intento por bucket: el error no dispara los reintentos del arranque.
        Assert.Equal(4, fake.Calls.Count(c => c == nameof(IMinioClient.SetBucketEncryptionAsync)));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task The_bootstrapper_leaves_encryption_alone_when_switched_off()
    {
        var fake = FakeMinio.Create();
        var bootstrapper = new MinioBucketBootstrapper(
            fake.Client,
            Options.Create(new CloudStorageOptions()),
            Options.Create(new MinioOptions()),
            NullLogger<MinioBucketBootstrapper>.Instance
        );

        await bootstrapper.StartAsync(CancellationToken.None);

        Assert.DoesNotContain(fake.Calls, c => c.Contains("BucketEncryption", StringComparison.Ordinal));
    }

    /// <summary>Cliente de MinIO en memoria: solo el cifrado del bucket tiene lógica; lo demás responde vacío.</summary>
    public class FakeMinio : DispatchProxy
    {
        public IMinioClient Client { get; private set; } = null!;
        public List<string> Calls { get; } = [];
        public HashSet<string> Encrypted { get; } = new(StringComparer.Ordinal);
        public List<(string Bucket, ServerSideEncryptionConfiguration? Config)> EncryptionWrites { get; } = [];
        public Exception? EncryptionWriteFailure { get; set; }

        public static FakeMinio Create()
        {
            var client = Create<IMinioClient, FakeMinio>();
            var fake = (FakeMinio)(object)client;
            fake.Client = client;
            return fake;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var name = targetMethod!.Name;
            var request = args is { Length: > 0 } ? args[0] : null;
            lock (Calls)
                Calls.Add(name);

            switch (name)
            {
                case nameof(IMinioClient.GetBucketEncryptionAsync):
                    return Encrypted.Contains(BucketOf(request))
                        ? Task.FromResult(ServerSideEncryptionConfiguration.GetSSEConfigurationWithS3Rule())
                        : Task.FromException<ServerSideEncryptionConfiguration>(
                            new UnexpectedMinioException("The server side encryption configuration was not found")
                        );
                case nameof(IMinioClient.SetBucketEncryptionAsync):
                    if (EncryptionWriteFailure is not null)
                        return Task.FromException(EncryptionWriteFailure);
                    EncryptionWrites.Add((BucketOf(request), ConfigOf(request)));
                    return Task.CompletedTask;
            }
            return DefaultFor(targetMethod.ReturnType);
        }

        private static string BucketOf(object? request) =>
            (string)
                request!
                    .GetType()
                    .GetProperty("BucketName", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                    .GetValue(request)!;

        private static ServerSideEncryptionConfiguration? ConfigOf(object? request) =>
            request!
                .GetType()
                .GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Single(p => p.PropertyType == typeof(ServerSideEncryptionConfiguration))
                .GetValue(request) as ServerSideEncryptionConfiguration;

        private static object? DefaultFor(Type type)
        {
            if (type == typeof(Task))
                return Task.CompletedTask;
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var result = type.GetGenericArguments()[0];
                return typeof(Task)
                    .GetMethod(nameof(Task.FromResult))!
                    .MakeGenericMethod(result)
                    .Invoke(null, [result.IsValueType ? Activator.CreateInstance(result) : null]);
            }
            return type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
        }
    }
}

/// <summary>Logger que guarda nivel y texto de cada entrada.</summary>
public sealed class ListLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, string Message)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter
    )
    {
        lock (Entries)
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
