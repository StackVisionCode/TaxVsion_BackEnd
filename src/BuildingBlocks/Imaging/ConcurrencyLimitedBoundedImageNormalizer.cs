using BuildingBlocks.Results;

namespace BuildingBlocks.Imaging;

/// <summary>
/// Limita cuántas normalizaciones sin recorte decodifican a la vez (<see cref="BoundedImageOptions.MaxConcurrency"/>).
/// La lectura del stream va fuera del límite: solo espera turno la decodificación, que es la que reserva memoria.
/// </summary>
public sealed class ConcurrencyLimitedBoundedImageNormalizer : IBoundedImageNormalizer
{
    private readonly IBoundedImageNormalizer _inner;
    private readonly long _maxInputBytes;
    private readonly SemaphoreSlim _gate;

    public ConcurrencyLimitedBoundedImageNormalizer(IBoundedImageNormalizer inner, BoundedImageOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        var resolved = options ?? new BoundedImageOptions();
        resolved.Validate();

        _inner = inner;
        _maxInputBytes = resolved.MaxInputBytes;
        _gate = new SemaphoreSlim(resolved.MaxConcurrency, resolved.MaxConcurrency);
    }

    public async Task<Result<NormalizedImage>> NormalizeAsync(
        Stream input,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(input);

        var buffer = await AvatarImageNormalizer.ReadBoundedAsync(input, _maxInputBytes, cancellationToken);
        if (buffer is null)
            return Result.Failure<NormalizedImage>(BoundedImageErrors.TooLarge(_maxInputBytes));

        await _gate.WaitAsync(cancellationToken);
        try
        {
            return _inner.Normalize(buffer);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Result<NormalizedImage> Normalize(ReadOnlySpan<byte> input)
    {
        _gate.Wait();
        try
        {
            return _inner.Normalize(input);
        }
        finally
        {
            _gate.Release();
        }
    }
}
