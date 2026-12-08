namespace TaxVision.Mobile.Application.Trips.Queries;

public sealed record MileageConfigurationQuery(Guid TenantId, string Purpose, DateOnly? Date = null);
