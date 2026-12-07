using BuildingBlocks.Results;

namespace TaxVision.Postmaster.Application.Feedback;

public enum ActivityApiKeyCheck
{
    Accepted,
    Rejected,

    /// <summary>La llave existe pero no puede leer la actividad: para esta consulta no sirve.</summary>
    MissingPermission,
    Unreachable,
}

/// <summary>Comprueba la llave con una consulta de solo lectura antes de guardarla.</summary>
public interface IActivityApiKeyTester
{
    Task<ActivityApiKeyCheck> TestAsync(string apiKey, CancellationToken ct);
}

/// <summary>Llave de consulta de SMTP2GO: formato, prueba y pista. Los errores nunca repiten el valor.</summary>
public static class ActivityApiKey
{
    public const int MinLength = 10;
    public const int MaxLength = 200;

    public static readonly Error Invalid = new(
        "SystemEmailProvider.ActivityApiKeyInvalid",
        "The SMTP2GO API key doesn't have the expected format."
    );

    public static readonly Error Rejected = new(
        "SystemEmailProvider.ActivityApiKeyRejected",
        "SMTP2GO rejected this API key. Nothing was saved."
    );

    public static readonly Error MissingPermission = new(
        "SystemEmailProvider.ActivityApiKeyPermission",
        "This API key can't read activity. Turn on that permission in SMTP2GO. Nothing was saved."
    );

    public static readonly Error Unreachable = new(
        "SystemEmailProvider.ActivityApiKeyUnreachable",
        "SMTP2GO couldn't be reached to check the API key. Nothing was saved; try again."
    );

    // Viaja en una cabecera HTTP: solo ASCII visible.
    public static bool IsValid(string value) =>
        value.Length is >= MinLength and <= MaxLength && value.All(c => c is > ' ' and <= '~');

    public static string Hint(string value) => value[^4..];

    public static async Task<Result> VerifyAsync(string value, IActivityApiKeyTester tester, CancellationToken ct)
    {
        if (!IsValid(value))
            return Result.Failure(Invalid);

        return await tester.TestAsync(value, ct) switch
        {
            ActivityApiKeyCheck.Accepted => Result.Success(),
            ActivityApiKeyCheck.Rejected => Result.Failure(Rejected),
            ActivityApiKeyCheck.MissingPermission => Result.Failure(MissingPermission),
            _ => Result.Failure(Unreachable),
        };
    }
}
