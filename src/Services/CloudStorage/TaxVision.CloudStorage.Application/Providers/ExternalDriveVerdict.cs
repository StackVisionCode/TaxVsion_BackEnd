using TaxVision.CloudStorage.Domain.Providers;

namespace TaxVision.CloudStorage.Application.Providers;

/// <summary>Si la oficina tiene External Drive y, si no, por qué.</summary>
public sealed record ExternalDriveVerdict(bool Entitled, CloudConnectionStateReason? DenialReason);
