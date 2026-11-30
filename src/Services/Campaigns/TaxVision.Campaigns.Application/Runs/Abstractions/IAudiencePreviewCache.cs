using BuildingBlocks.Results;
using TaxVision.Campaigns.Application.Runs.Queries;

namespace TaxVision.Campaigns.Application.Runs.Abstractions;

/// <summary>Vista previa por campaña y audiencia durante 60 s. Solo se guarda un resultado correcto.</summary>
public interface IAudiencePreviewCache
{
    Task<Result<AudiencePreviewResponse>> GetOrComputeAsync(
        string key,
        Func<Task<Result<AudiencePreviewResponse>>> compute
    );
}
