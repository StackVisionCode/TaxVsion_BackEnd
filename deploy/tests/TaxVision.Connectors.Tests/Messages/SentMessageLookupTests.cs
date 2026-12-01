using System.Net;
using BuildingBlocks.Infrastructure.Resilience;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Connectors.Application.Messages;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Infrastructure.Providers.Gmail;
using TaxVision.Connectors.Tests.OAuth;
using TaxVision.Connectors.Tests.Providers;

namespace TaxVision.Connectors.Tests.Messages;

/// <summary>
/// SCR-PC: Postmaster pregunta si un envío con resultado desconocido salió, por su Message-ID. Gmail se busca en
/// enviados; un SMTP manual no se puede buscar y lo dice.
/// </summary>
public sealed class SentMessageLookupTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Gmail_lookup_uses_the_message_id()
    {
        var handler = new FakeHttpMessageHandler();
        handler.Enqueue(HttpStatusCode.OK, """{ "messages": [ { "id": "m1" } ] }""");
        var gmail = new GmailApiClient(
            new HttpClient(handler),
            new FakeOAuthTokenManager(),
            new NoWaitProviderRateLimiter(),
            new HttpResiliencePipelineRegistry(),
            NullLogger<GmailApiClient>.Instance
        );

        var found = await gmail.SentMessageExistsAsync(Guid.NewGuid(), TenantId, "<pm.abc@office.example>");

        Assert.True(found);
        var uri = Uri.UnescapeDataString(handler.Requests[0].RequestUri!.ToString());
        Assert.Contains("rfc822msgid:pm.abc@office.example", uri);
    }

    [Fact]
    public async Task Gmail_lookup_without_results_is_not_found()
    {
        var handler = new FakeHttpMessageHandler();
        handler.Enqueue(HttpStatusCode.OK, """{ "resultSizeEstimate": 0 }""");
        var gmail = new GmailApiClient(
            new HttpClient(handler),
            new FakeOAuthTokenManager(),
            new NoWaitProviderRateLimiter(),
            new HttpResiliencePipelineRegistry(),
            NullLogger<GmailApiClient>.Instance
        );

        Assert.False(await gmail.SentMessageExistsAsync(Guid.NewGuid(), TenantId, "pm.abc@office.example"));
    }

    [Fact]
    public async Task Manual_smtp_reports_unsupported()
    {
        var account = TenantEmailAccount
            .Create(TenantId, "office@smtp.example", ProviderCode.Imap, Guid.NewGuid(), Now)
            .Value;
        var repository = new FakeTenantEmailAccountRepository();
        repository.Accounts.Add(account);

        var result = await LookupSentMessageHandler.Handle(
            new LookupSentMessageQuery(TenantId, account.Id, "pm.abc@office.example"),
            repository,
            new FakeOutboundEmailProviderClientFactory(new FakeOutboundEmailProviderClient(ProviderCode.Imap)),
            CancellationToken.None
        );

        Assert.Equal(SentMessageLookupOutcome.Unsupported, result.Value.Outcome);
    }

    [Fact]
    public async Task Another_offices_account_is_not_found()
    {
        var account = TenantEmailAccount
            .Create(Guid.NewGuid(), "office@gmail.com", ProviderCode.Gmail, Guid.NewGuid(), Now)
            .Value;
        var repository = new FakeTenantEmailAccountRepository();
        repository.Accounts.Add(account);

        var result = await LookupSentMessageHandler.Handle(
            new LookupSentMessageQuery(TenantId, account.Id, "pm.abc@office.example"),
            repository,
            new FakeOutboundEmailProviderClientFactory(new FakeOutboundEmailProviderClient(ProviderCode.Gmail)),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
    }
}
