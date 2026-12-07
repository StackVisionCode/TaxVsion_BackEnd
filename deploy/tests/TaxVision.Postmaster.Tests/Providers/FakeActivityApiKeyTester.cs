using TaxVision.Postmaster.Application.Feedback;

namespace TaxVision.Postmaster.Tests.Providers;

internal sealed class FakeActivityApiKeyTester(ActivityApiKeyCheck answer = ActivityApiKeyCheck.Accepted)
    : IActivityApiKeyTester
{
    public Task<ActivityApiKeyCheck> TestAsync(string apiKey, CancellationToken ct) => Task.FromResult(answer);
}
