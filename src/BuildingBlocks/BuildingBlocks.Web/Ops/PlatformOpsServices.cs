using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Results;

namespace BuildingBlocks.Web.Ops;

/// <summary>Sección <c>PlatformOps</c> del servicio que enciende la pieza.</summary>
public sealed class PlatformOpsOptions
{
    public const string SectionName = "PlatformOps";

    /// <summary>Nombre corto del servicio (el mismo que su cluster en el Gateway, p. ej. <c>reminder</c>).</summary>
    public string ServiceName { get; set; } = string.Empty;

    /// <summary>Cuántos mensajes de la cola de errores se listan con su id.</summary>
    public int RecentDeadLettersLimit { get; set; } = 50;
}

/// <summary>Lee el estado de la mensajería del servicio. Solo metadatos.</summary>
public interface IMessagingStatusReader
{
    Task<MessagingStatusResponse> ReadAsync(CancellationToken ct = default);
}

/// <summary>Reintenta o descarta un mensaje de la cola de errores, con motivo y auditoría del operador.</summary>
public interface IDeadLetterOperator
{
    Task<Result<DeadLetterActionResponse>> ReplayAsync(
        Guid id,
        DeadLetterActionRequest request,
        CancellationToken ct = default
    );

    Task<Result<DeadLetterActionResponse>> DiscardAsync(
        Guid id,
        DeadLetterActionRequest request,
        CancellationToken ct = default
    );
}

public static class PlatformOpsErrors
{
    public static readonly Error DeadLetterNotFound = new(
        "Platform.DeadLetterNotFound",
        "The message is not in the error queue."
    );

    public static readonly Error OperatorMissing = new(
        "Platform.AuditOperatorMissing",
        "The operator identity is missing from the request."
    );
}
