using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using TaxVision.Growth.Api.Controllers;
using TaxVision.Growth.Api.Idempotency;
using TaxVision.Growth.Infrastructure.Persistence.Idempotency;

namespace TaxVision.Growth.Tests.Api;

/// <summary>
/// <c>Idempotency-Key</c> opcional al decidir premios de referidos: misma clave y mismo cuerpo devuelven el
/// resultado anterior sin repetir el efecto; misma clave con otro cuerpo, 409 <c>Idempotency.Conflict</c>.
/// </summary>
public sealed class GrowthAdminIdempotencyTests
{
    private static readonly string Route = $"/growth/referrals/admin/rewards/{Guid.NewGuid()}/release";
    private static readonly Guid OperatorId = Guid.NewGuid();

    private readonly InMemoryStore _store = new();
    private readonly MutableClock _time = new();
    private int _effects;

    [Theory]
    [InlineData(nameof(ReferralRewardsAdminController.Flag))]
    [InlineData(nameof(ReferralRewardsAdminController.Release))]
    [InlineData(nameof(ReferralRewardsAdminController.Reject))]
    [InlineData(nameof(ReferralRewardsAdminController.RetryReversal))]
    [InlineData(nameof(ReferralRewardsAdminController.WriteOffReversal))]
    public void Reward_decisions_honor_the_idempotency_key(string action)
    {
        Assert.NotNull(
            typeof(ReferralRewardsAdminController).GetMethod(action)!.GetCustomAttribute<AdminIdempotentAttribute>()
        );
    }

    [Theory]
    [InlineData(typeof(CodesController), nameof(CodesController.Send))]
    [InlineData(typeof(CodesController), nameof(CodesController.ForceCommitLateReservation))]
    [InlineData(typeof(ReferralCodesAdminController), nameof(ReferralCodesAdminController.Revoke))]
    [InlineData(typeof(ReferralFraudReviewsAdminController), nameof(ReferralFraudReviewsAdminController.Approve))]
    [InlineData(typeof(ReferralFraudReviewsAdminController), nameof(ReferralFraudReviewsAdminController.Reject))]
    public void Platform_writes_without_a_business_key_honor_the_idempotency_key(Type controller, string action)
    {
        Assert.NotNull(controller.GetMethod(action)!.GetCustomAttribute<AdminIdempotentAttribute>());
    }

    [Fact]
    public async Task Same_key_same_body_returns_previous_result()
    {
        var first = await RunAsync("k-1", new Review("held for review"));
        var second = await RunAsync("k-1", new Review("held for review"));

        Assert.Equal(1, _effects);
        Assert.Equal(200, Status(first));
        var replay = Assert.IsType<ContentResult>(second);
        Assert.Equal(200, replay.StatusCode);
        Assert.Equal("{\"version\":1}", replay.Content);
    }

    [Fact]
    public async Task Same_key_other_body_conflicts()
    {
        await RunAsync("k-1", new Review("held for review"));
        var second = await RunAsync("k-1", new Review("another reason"));

        Assert.Equal(1, _effects);
        var conflict = Assert.IsType<ObjectResult>(second);
        Assert.Equal(StatusCodes.Status409Conflict, conflict.StatusCode);
        Assert.Equal("Idempotency.Conflict", Assert.IsType<BuildingBlocks.Results.Error>(conflict.Value).Code);
    }

    [Fact]
    public async Task Without_key_the_call_runs_as_today()
    {
        await RunAsync(null, new Review("held for review"));
        await RunAsync(null, new Review("held for review"));

        Assert.Equal(2, _effects);
        Assert.Empty(_store.Keys);
    }

    [Fact]
    public async Task Failed_call_releases_the_key()
    {
        await RunAsync("k-1", new Review("held for review"), fail: true);
        await RunAsync("k-1", new Review("held for review"));

        Assert.Equal(2, _effects);
        Assert.True(Assert.Single(_store.Keys.Values).IsCompleted);
    }

    [Fact]
    public async Task Key_expires_after_24_hours()
    {
        await RunAsync("k-1", new Review("held for review"));
        _time.Advance(TimeSpan.FromHours(24));
        await RunAsync("k-1", new Review("another reason"));

        Assert.Equal(2, _effects);
    }

    private async Task<IActionResult?> RunAsync(string? key, Review body, bool fail = false)
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", OperatorId.ToString())], "test")),
        };
        http.Request.Method = "POST";
        http.Request.Path = Route;
        if (key is not null)
            http.Request.Headers["Idempotency-Key"] = key;

        var descriptor = new ControllerActionDescriptor
        {
            Parameters =
            [
                new ParameterDescriptor
                {
                    Name = "request",
                    ParameterType = typeof(Review),
                    BindingInfo = new BindingInfo { BindingSource = BindingSource.Body },
                },
            ],
        };
        var action = new ActionContext(http, new RouteData(), descriptor);
        var filters = new List<IFilterMetadata>();
        var executing = new ActionExecutingContext(
            action,
            filters,
            new Dictionary<string, object?> { ["request"] = body },
            controller: new object()
        );

        var filter = new AdminIdempotencyFilter(_store, _time, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        IActionResult? produced = null;
        await filter.OnActionExecutionAsync(
            executing,
            () =>
            {
                _effects++;
                produced = fail
                    ? new ObjectResult(new BuildingBlocks.Results.Error("ReferralReward.Invalid", "x"))
                    {
                        StatusCode = 400,
                    }
                    : new OkObjectResult(new { Version = 1 });
                return Task.FromResult(new ActionExecutedContext(action, filters, new object()) { Result = produced });
            }
        );
        return executing.Result ?? produced;
    }

    private static int? Status(IActionResult? result) => (result as ObjectResult)?.StatusCode;

    private sealed record Review(string Reason);

    private sealed class MutableClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class InMemoryStore : IAdminIdempotencyStore
    {
        public Dictionary<(Guid, string), AdminIdempotencyKey> Keys { get; } = [];

        public Task<AdminIdempotencyKey?> FindAsync(Guid operatorUserId, string key, CancellationToken ct) =>
            Task.FromResult(Keys.GetValueOrDefault((operatorUserId, key)));

        public Task<bool> TryClaimAsync(AdminIdempotencyKey claim, CancellationToken ct) =>
            Task.FromResult(Keys.TryAdd((claim.OperatorUserId, claim.Key), claim));

        public Task CompleteAsync(Guid id, int statusCode, string? json, DateTime nowUtc, CancellationToken ct)
        {
            Keys.Values.Single(k => k.Id == id).Complete(statusCode, json, nowUtc);
            return Task.CompletedTask;
        }

        public Task ReleaseAsync(Guid id, CancellationToken ct)
        {
            foreach (var entry in Keys.Where(k => k.Value.Id == id).ToList())
                Keys.Remove(entry.Key);
            return Task.CompletedTask;
        }
    }
}
