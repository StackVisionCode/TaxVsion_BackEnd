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
using TaxVision.Auth.Api.Idempotency;
using TaxVision.Auth.Infrastructure.Persistence.Idempotency;

namespace TaxVision.Auth.Tests.Api;

/// <summary>
/// V2-F3-L05: <c>Idempotency-Key</c> opcional al cancelar un onboarding con reembolso: misma clave y mismo cuerpo
/// devuelven el resultado anterior sin repetir el efecto; misma clave con otro cuerpo, 409 <c>Idempotency.Conflict</c>.
/// La clave es por operador, ruta y hash del cuerpo y vive 24 h.
/// </summary>
public sealed class OnboardingAdminIdempotencyTests
{
    private const string Route = "/auth/onboarding/admin/0f8fad5b-d9cb-469f-a165-70867728950e/cancel-and-refund";
    private static readonly Guid OperatorId = Guid.NewGuid();

    private readonly InMemoryStore _store = new();
    private readonly MutableClock _time = new();
    private int _effects;

    [Fact]
    public async Task Same_key_same_body_returns_previous_result()
    {
        var first = await RunAsync("k-1", new CancelBody("Duplicate signup", "I understand this is irreversible"));
        var second = await RunAsync("k-1", new CancelBody("Duplicate signup", "I understand this is irreversible"));

        Assert.Equal(1, _effects);
        Assert.Equal(200, Status(first));
        var replay = Assert.IsType<ContentResult>(second);
        Assert.Equal(200, replay.StatusCode);
        Assert.Equal("{\"refunded\":true}", replay.Content);
    }

    [Fact]
    public async Task Same_key_other_body_conflicts()
    {
        await RunAsync("k-1", new CancelBody("Duplicate signup", "I understand this is irreversible"));
        var second = await RunAsync("k-1", new CancelBody("Other reason", "I understand this is irreversible"));

        Assert.Equal(1, _effects);
        var conflict = Assert.IsType<ObjectResult>(second);
        Assert.Equal(StatusCodes.Status409Conflict, conflict.StatusCode);
        Assert.Equal("Idempotency.Conflict", Assert.IsType<BuildingBlocks.Results.Error>(conflict.Value).Code);
    }

    [Fact]
    public async Task Without_key_the_call_runs_as_today()
    {
        await RunAsync(null, new CancelBody("Duplicate signup", "I understand this is irreversible"));
        await RunAsync(null, new CancelBody("Duplicate signup", "I understand this is irreversible"));

        Assert.Equal(2, _effects);
        Assert.Empty(_store.Keys);
    }

    [Fact]
    public async Task Failed_call_releases_the_key()
    {
        await RunAsync("k-1", new CancelBody("Duplicate signup", "I understand this is irreversible"), fail: true);
        await RunAsync("k-1", new CancelBody("Duplicate signup", "I understand this is irreversible"));

        Assert.Equal(2, _effects);
        Assert.True(Assert.Single(_store.Keys.Values).IsCompleted);
    }

    [Fact]
    public async Task Key_expires_after_24_hours()
    {
        await RunAsync("k-1", new CancelBody("Duplicate signup", "I understand this is irreversible"));
        _time.Advance(TimeSpan.FromHours(24));
        await RunAsync("k-1", new CancelBody("Other reason", "I understand this is irreversible"));

        Assert.Equal(2, _effects);
    }

    private async Task<IActionResult?> RunAsync(string? key, CancelBody body, bool fail = false)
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
                    ParameterType = typeof(CancelBody),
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
                    ? new ObjectResult(new BuildingBlocks.Results.Error("Onboarding.NoPayment", "x"))
                    {
                        StatusCode = 400,
                    }
                    : new OkObjectResult(new { Refunded = true });
                return Task.FromResult(new ActionExecutedContext(action, filters, new object()) { Result = produced });
            }
        );
        return executing.Result ?? produced;
    }

    private static int? Status(IActionResult? result) => (result as ObjectResult)?.StatusCode;

    private sealed record CancelBody(string Reason, string Confirmation);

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
