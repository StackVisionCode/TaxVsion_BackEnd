using System.Reflection;
using BuildingBlocks.RateLimiting;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Campaigns.Api.Controllers;
using TaxVision.Campaigns.Application.Runs.Audience;
using TaxVision.Campaigns.Application.Unsubscribes;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Domain.Unsubscribes;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>
/// MAIL-02 (SCR-PE): baja de un clic por token; Campaigns la respeta al armar la audiencia (excluido con motivo). El
/// endpoint público es anónimo, por token, idempotente y con límite de frecuencia.
/// </summary>
public sealed class EmailUnsubscribeFlowTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    [Fact]
    public async Task Known_token_unsubscribes_once()
    {
        var repository = new InMemoryUnsubscribes();
        var row = EmailUnsubscribe.Issue(TenantId, "client@example.com", null, DateTime.UtcNow).Value;
        var token = row.IssueToken(DateTime.UtcNow);
        repository.Rows.Add(row);
        var unitOfWork = new FakeUnitOfWork();

        var first = await UnsubscribeEmailHandler.Handle(
            new UnsubscribeEmailCommand(token, EmailUnsubscribeSource.OneClick),
            repository,
            unitOfWork,
            TimeProvider.System,
            CancellationToken.None
        );
        var second = await UnsubscribeEmailHandler.Handle(
            new UnsubscribeEmailCommand(token, EmailUnsubscribeSource.Link),
            repository,
            unitOfWork,
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.True(row.IsUnsubscribed);
        Assert.Equal(EmailUnsubscribeSource.OneClick, row.Source);
    }

    [Fact]
    public async Task Unknown_token_is_not_found()
    {
        var result = await UnsubscribeEmailHandler.Handle(
            new UnsubscribeEmailCommand("no-such-token", EmailUnsubscribeSource.Link),
            new InMemoryUnsubscribes(),
            new FakeUnitOfWork(),
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.Equal("EmailUnsubscribe.NotFound", result.Error.Code);
    }

    [Fact]
    public void Unsubscribed_email_is_excluded_from_the_audience_with_a_reason()
    {
        RunRecipientDraft[] units =
        [
            new("c1", CampaignChannel.Email, "out@example.com", null),
            new("c2", CampaignChannel.Email, "in@example.com", null),
            new("c1", CampaignChannel.Sms, "out@example.com", "+15550100"),
        ];

        var result = UnsubscribedAudience.Apply(units, new HashSet<string> { "out@example.com" });

        Assert.Equal("unsubscribed", result[0].SkipReason);
        Assert.Null(result[1].SkipReason);
        // La baja es del correo de campañas: el SMS no cambia.
        Assert.Null(result[2].SkipReason);
    }

    [Fact]
    public void The_public_endpoint_is_anonymous_rate_limited_and_keyed_by_token()
    {
        var controller = typeof(PublicUnsubscribeController);
        var post = controller.GetMethod(nameof(PublicUnsubscribeController.OneClick))!;

        Assert.NotNull(controller.GetCustomAttribute<AllowAnonymousAttribute>());
        Assert.Equal("campaigns/public/unsubscribe/{token}", controller.GetCustomAttribute<RouteAttribute>()!.Template);
        var policy = post.GetCustomAttribute<RateLimitAttribute>()!.PolicyName;
        Assert.Equal(RateLimitPartitionDimension.Token, RateLimitPolicyCatalog.GetByName(policy).PrimaryPartition);
    }

    private sealed class InMemoryUnsubscribes : IEmailUnsubscribeRepository
    {
        public List<EmailUnsubscribe> Rows { get; } = [];

        public Task<EmailUnsubscribe?> FindByTokenAsync(string token, CancellationToken ct) =>
            Task.FromResult(Rows.Find(r => r.Tokens.Any(t => t.TokenHash == EmailUnsubscribe.HashToken(token))));

        public Task<IReadOnlyList<EmailUnsubscribe>> ListByEmailsAsync(
            Guid tenantId,
            IReadOnlyCollection<string> emails,
            CancellationToken ct
        ) =>
            Task.FromResult<IReadOnlyList<EmailUnsubscribe>>([
                .. Rows.Where(r => r.TenantId == tenantId && emails.Contains(r.Email)),
            ]);

        public Task AddAsync(EmailUnsubscribe row, CancellationToken ct)
        {
            Rows.Add(row);
            return Task.CompletedTask;
        }
    }
}
