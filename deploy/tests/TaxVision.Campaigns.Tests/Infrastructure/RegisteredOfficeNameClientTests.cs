using System.Net;
using System.Text;
using BuildingBlocks.Infrastructure.Security;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Campaigns.Infrastructure.Offices;

namespace TaxVision.Campaigns.Tests.Infrastructure;

/// <summary>El nombre de registro sale de Auth; si Auth no responde, la campaña sale igual, sin nombre.</summary>
public sealed class RegisteredOfficeNameClientTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    [Fact]
    public async Task Reads_the_office_name_auth_returns_for_that_office()
    {
        var auth = new Auth(HttpStatusCode.OK, """{"host":"lopez.taxoffix.io","officeName":" Lopez Tax LLC "}""");

        Assert.Equal("Lopez Tax LLC", await Client(auth).GetAsync(Tenant, CancellationToken.None));
        Assert.Equal($"/internal/tenants/{Tenant:D}/primary-host", auth.Path);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "")]
    [InlineData(HttpStatusCode.OK, "not json")]
    [InlineData(HttpStatusCode.OK, """{"host":"lopez.taxoffix.io"}""")]
    public async Task Returns_nothing_when_auth_has_no_usable_answer(HttpStatusCode status, string body) =>
        Assert.Null(await Client(new Auth(status, body)).GetAsync(Tenant, CancellationToken.None));

    private static RegisteredOfficeNameClient Client(Auth auth) =>
        new(
            new HttpClient(auth) { BaseAddress = new Uri("http://auth/") },
            new Token(),
            NullLogger<RegisteredOfficeNameClient>.Instance
        );

    private sealed class Auth(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public string? Path { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Path = request.RequestUri!.AbsolutePath;
            return Task.FromResult(
                new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") }
            );
        }
    }

    private sealed class Token : IServiceTokenAcquirer
    {
        public Task<string?> GetTokenAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<string?>("token");
    }
}
