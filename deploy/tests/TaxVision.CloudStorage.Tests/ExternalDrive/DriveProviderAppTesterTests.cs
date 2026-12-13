using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Platform.Providers;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Storage;
using TaxVision.CloudStorage.Infrastructure.Storage.ProviderApps;
using TaxVision.CloudStorage.Tests.Storage;

namespace TaxVision.CloudStorage.Tests.ExternalDrive;

/// <summary>Cómo se lee la respuesta de cada proveedor al comprobar su app (respuestas reales de los tres).</summary>
public sealed class DriveProviderAppTesterTests
{
    [Theory]
    [InlineData(
        CloudProviderIds.GoogleDrive,
        """{"error":"invalid_grant","error_description":"Malformed auth code."}""",
        DriveProviderConnectionOutcome.Succeeded,
        null
    )]
    [InlineData(
        CloudProviderIds.GoogleDrive,
        """{"error":"invalid_client","error_description":"The OAuth client was not found."}""",
        DriveProviderConnectionOutcome.Rejected,
        DriveProviderAppFields.ClientId
    )]
    [InlineData(
        CloudProviderIds.GoogleDrive,
        """{"error":"invalid_client","error_description":"Unauthorized"}""",
        DriveProviderConnectionOutcome.Rejected,
        DriveProviderAppFields.ClientSecret
    )]
    [InlineData(
        CloudProviderIds.Dropbox,
        """{"error":"invalid_grant","error_description":"code doesn't exist or has expired"}""",
        DriveProviderConnectionOutcome.Succeeded,
        null
    )]
    [InlineData(
        CloudProviderIds.Dropbox,
        """{"error":"invalid_client: Invalid client_id or client_secret"}""",
        DriveProviderConnectionOutcome.Rejected,
        null
    )]
    [InlineData(
        CloudProviderIds.OneDrive,
        """{"error":"unauthorized_client","error_description":"AADSTS700016: Application not found"}""",
        DriveProviderConnectionOutcome.Rejected,
        DriveProviderAppFields.ClientId
    )]
    [InlineData(
        CloudProviderIds.OneDrive,
        """{"error":"invalid_client","error_description":"AADSTS7000215: Invalid client secret provided"}""",
        DriveProviderConnectionOutcome.Rejected,
        DriveProviderAppFields.ClientSecret
    )]
    public async Task The_answer_of_the_provider_tells_whether_the_app_works(
        string provider,
        string answer,
        DriveProviderConnectionOutcome outcome,
        string? field
    )
    {
        var check = await TestAsync(
            provider,
            new ScriptedHttpHandler().OnJson(_ => true, answer, HttpStatusCode.BadRequest)
        );

        Assert.Equal(new DriveProviderConnectionCheck(outcome, field), check);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task A_provider_that_is_down_is_not_a_rejection(HttpStatusCode status)
    {
        var check = await TestAsync(
            CloudProviderIds.Dropbox,
            new ScriptedHttpHandler().OnJson(_ => true, "{}", status)
        );

        Assert.Equal(DriveProviderConnectionOutcome.Unreachable, check.Outcome);
    }

    private static Task<DriveProviderConnectionCheck> TestAsync(string provider, ScriptedHttpHandler http) =>
        new DriveProviderAppTester(
            new Clients(http),
            Options.Create(new GoogleDriveOptions { RedirectUri = "https://api.example.test/callback" }),
            NullLogger<DriveProviderAppTester>.Instance
        ).TestAsync(provider, "client", "secret", CancellationToken.None);

    private sealed class Clients(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
