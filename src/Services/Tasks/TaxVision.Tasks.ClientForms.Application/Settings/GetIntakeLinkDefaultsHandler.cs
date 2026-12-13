using TaxVision.Tasks.ClientForms.Application.Participants.Abstractions;
using TaxVision.Tasks.ClientForms.Domain.Participants;

namespace TaxVision.Tasks.ClientForms.Application.Settings;

/// <summary>D-54: vencimiento y tope de plataforma para los enlaces de captación.</summary>
public sealed record IntakeLinkDefaultsResponse(int LifetimeDays, int MaxSubmissions, DateTime? UpdatedAtUtc)
{
    public static IntakeLinkDefaultsResponse From(IntakeLinkDefaults defaults) =>
        new(defaults.LifetimeDays, defaults.MaxSubmissions, defaults.UpdatedAtUtc);
}

public sealed record GetIntakeLinkDefaultsQuery;

public static class GetIntakeLinkDefaultsHandler
{
    public static async Task<IntakeLinkDefaultsResponse> Handle(
        GetIntakeLinkDefaultsQuery query,
        IIntakeLinkDefaultsRepository repository,
        CancellationToken ct
    ) => IntakeLinkDefaultsResponse.From(await repository.GetAsync(ct) ?? IntakeLinkDefaults.Initial());
}
