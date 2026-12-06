using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Security;
using TaxVision.FinancialInsights.Api.Controllers;
using TaxVision.FinancialInsights.Application.Platform;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Domain.Platform;
using TaxVision.FinancialInsights.Infrastructure.Platform;
using TaxVision.FinancialInsights.Tests.TestDoubles;

namespace TaxVision.FinancialInsights.Tests.Application;

/// <summary>Precios de los modelos de IA en base: el coste de uso los lee de ahí y el operador los cambia con motivo.</summary>
public sealed class AiModelPricesTests
{
    private static readonly DateTime Now = DateTime.UtcNow;
    private static readonly Guid Operator = Guid.NewGuid();

    [Fact]
    public async Task Ai_usage_cost_uses_the_price_effective_when_the_document_completed()
    {
        var tenant = Guid.NewGuid();
        await using var h = new FinancialTestHarness(tenant);
        h.Db.AiModelPrices.AddRange(
            Price("gpt-a", 1m, 2m, Now.AddDays(-30)),
            // Vigente mañana: no toca lo que se completó hoy.
            Price("gpt-a", 100m, 200m, Now.AddDays(1))
        );
        h.Db.AiProcessingReservations.AddRange(Completed(tenant, "gpt-a", 300, 75), Completed(tenant, "gpt-b", 10, 5));
        await h.Db.SaveChangesAsync();

        var result = await GetAiUsageHandler.Handle(
            new GetAiUsageQuery(Now.AddDays(-1), Now.AddDays(1)),
            new FinancialPlatformOperationsReader(h.Db, new FixedClock(Now)),
            default
        );

        Assert.Equal(0.00045m, result.Value.Models.Single(m => m.Model == "gpt-a").EstimatedCostUsd);
        Assert.Null(result.Value.Models.Single(m => m.Model == "gpt-b").EstimatedCostUsd);
    }

    [Fact]
    public async Task Setting_a_price_adds_a_version_and_records_the_operator_audit_after_saving()
    {
        await using var h = new FinancialTestHarness(Guid.NewGuid());
        h.Db.AiModelPrices.Add(Price("gpt-a", 1m, 2m, Now.AddDays(-30)));
        await h.Db.SaveChangesAsync();

        var result = await SetAsync(
            h,
            new("gpt-a", 0.75m, 4.5m, "usd", null, "Provider raised prices", Operator, OperatorStamps.Operator)
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(
            (0.75m, 4.5m, "USD", Now),
            (
                result.Value.InputPerMillion,
                result.Value.OutputPerMillion,
                result.Value.Currency,
                result.Value.EffectiveFromUtc
            )
        );
        Assert.Equal(2, h.Db.AiModelPrices.Count(p => p.Model == "gpt-a"));
        var audit = OperatorStamps.SingleAudit(h.Published.Published);
        Assert.Equal(
            ("financialinsights.ai_model_price_changed", "AiModelPrice", "gpt-a", "Provider raised prices"),
            (audit.Action, audit.ResourceType, audit.ResourceId, audit.Reason)
        );
        Assert.Contains("4.5", audit.AfterJson);
    }

    [Fact]
    public async Task Repeating_the_current_price_is_a_no_op_without_audit()
    {
        await using var h = new FinancialTestHarness(Guid.NewGuid());
        h.Db.AiModelPrices.Add(Price("gpt-a", 1m, 2m, Now.AddDays(-30)));
        await h.Db.SaveChangesAsync();

        var result = await SetAsync(
            h,
            new("gpt-a", 1m, 2m, "USD", null, "Replay of the same change", Operator, OperatorStamps.Operator)
        );

        Assert.True(result.IsSuccess);
        Assert.Single(h.Db.AiModelPrices);
        OperatorStamps.NoAudit(h.Published.Published);
    }

    [Theory]
    [InlineData("gpt-a", -1, 1, "USD", "Valid reason text", "AiModelPrice.InvalidPrice")]
    [InlineData("gpt-a", 1, 1, "EUR", "Valid reason text", "AiModelPrice.UnsupportedCurrency")]
    [InlineData(" ", 1, 1, "USD", "Valid reason text", "AiModelPrice.InvalidModel")]
    [InlineData("gpt-a", 1, 1, "USD", "short", "Platform.ReasonInvalid")]
    public async Task Invalid_changes_are_rejected_before_touching_prices(
        string model,
        decimal input,
        decimal output,
        string currency,
        string reason,
        string code
    )
    {
        await using var h = new FinancialTestHarness(Guid.NewGuid());

        var result = await SetAsync(
            h,
            new(model, input, output, currency, null, reason, Operator, OperatorStamps.Operator)
        );

        Assert.Equal(code, result.Error.Code);
        Assert.Empty(h.Db.AiModelPrices);
        OperatorStamps.NoAudit(h.Published.Published);
    }

    [Fact]
    public async Task The_list_marks_the_version_in_force_per_model()
    {
        await using var h = new FinancialTestHarness(Guid.NewGuid());
        h.Db.AiModelPrices.AddRange(
            Price("gpt-a", 1m, 2m, Now.AddDays(-30)),
            Price("gpt-a", 3m, 4m, Now.AddDays(-1)),
            Price("gpt-a", 5m, 6m, Now.AddDays(5))
        );
        await h.Db.SaveChangesAsync();

        var list = await ListAiModelPricesHandler.Handle(
            new(),
            new AiModelPriceRepository(h.Db),
            new FixedClock(Now),
            default
        );

        Assert.Equal([5m, 3m, 1m], list.Prices.Select(p => p.InputPerMillion));
        Assert.Equal([false, true, false], list.Prices.Select(p => p.IsCurrent));
    }

    [Fact]
    public void Reading_needs_config_read_and_changing_needs_its_own_permission_and_a_recent_sign_in()
    {
        Assert.Equal([PlatformPermissions.ConfigRead], Permissions(nameof(FinancialAdminController.AiModelPrices)));
        Assert.Equal(
            [PlatformPermissions.CostRatesManage],
            Permissions(nameof(FinancialAdminController.SetAiModelPrice))
        );
        Assert.NotNull(
            typeof(FinancialAdminController)
                .GetMethod(nameof(FinancialAdminController.SetAiModelPrice))!
                .GetCustomAttribute<RequireRecentAuthenticationAttribute>()
        );
    }

    [Fact]
    public void Prices_no_longer_live_in_appsettings()
    {
        var appsettings = File.ReadAllText(
            Path.Combine(
                RepoRoot(),
                "src",
                "Services",
                "FinancialInsights",
                "TaxVision.FinancialInsights.Api",
                "appsettings.json"
            )
        );

        Assert.DoesNotContain("AiModelPricing", appsettings, StringComparison.Ordinal);
    }

    [Fact]
    public void The_price_item_is_metadata_only()
    {
        string[] forbidden = ["file", "customer", "client", "tenant", "email", "phone", "token"];
        Assert.All(
            typeof(AiModelPriceItem).GetProperties(),
            p => Assert.DoesNotContain(forbidden, f => p.Name.Contains(f, StringComparison.OrdinalIgnoreCase))
        );
    }

    private static Task<BuildingBlocks.Results.Result<AiModelPriceItem>> SetAsync(
        FinancialTestHarness h,
        SetAiModelPriceCommand command
    ) =>
        SetAiModelPriceHandler.Handle(
            command,
            new AiModelPriceRepository(h.Db),
            h.Db,
            h.Bus,
            new FixedClock(Now),
            default
        );

    private static AiModelPrice Price(string model, decimal input, decimal output, DateTime effectiveFromUtc) =>
        AiModelPrice.Create(model, input, output, "USD", effectiveFromUtc, null, effectiveFromUtc).Value;

    private static AiProcessingReservation Completed(Guid tenant, string model, int input, int output)
    {
        var reservation = AiProcessingReservation.Create(tenant, Guid.NewGuid(), model, Now).Value;
        reservation.RecordUsage(input, output);
        return reservation;
    }

    private static string[] Permissions(string action) =>
        typeof(FinancialAdminController)
            .GetMethod(action)!
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repo root not found.");
    }

    private sealed class FixedClock(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc, TimeSpan.Zero);
    }
}
