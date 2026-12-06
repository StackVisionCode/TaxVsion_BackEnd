using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Application.Abstractions;

/// <summary>Versiones del aviso de confidencialidad de los operadores (DV2-22), siempre del tenant de plataforma.</summary>
public interface IOperatorNoticeRepository
{
    Task<OperatorNoticeVersion?> GetAsync(Guid id, CancellationToken ct);

    /// <summary>La versión publicada con el número más alto, o null si todavía no hay ninguna.</summary>
    Task<OperatorNoticeVersion?> GetCurrentAsync(CancellationToken ct);

    /// <summary>El número de la última versión publicada; 0 si no hay.</summary>
    Task<int> GetLatestPublishedVersionAsync(CancellationToken ct);

    Task<IReadOnlyList<OperatorNoticeVersion>> ListAsync(CancellationToken ct);

    Task AddAsync(OperatorNoticeVersion notice, CancellationToken ct);
}
