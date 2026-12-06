using System.Security.Claims;
using System.Text;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Subscription.Api.Idempotency;
using TaxVision.Subscription.Application.Admin.Idempotency;
using TaxVision.Subscription.Infrastructure.Persistence;
using TaxVision.Subscription.Infrastructure.Persistence.Repositories;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Api;

/// <summary>Idempotency-Key en los POST de dinero del panel: por operador y ruta, con hash del cuerpo y 24 h.</summary>
public sealed class AdminIdempotencyTests : IDisposable
{
    private const string DiscountPath = "/admin/subscription/tenants/7d0b1f8e-0000-0000-0000-000000000001/discount";
    private static readonly Guid Operator = Guid.Parse("a1000000-0000-0000-0000-000000000001");

    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
    private readonly ServiceProvider _services;
    private readonly List<string> _boundBodies = [];
    private int _effects;

    public AdminIdempotencyTests()
    {
        var databaseName = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddDbContext<SubscriptionDbContext>(o => o.UseInMemoryDatabase(databaseName));
        services.AddScoped<ITenantContext, SettableTenantContext>();
        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<SubscriptionDbContext>());
        services.AddScoped<IAdminIdempotencyKeyRepository, AdminIdempotencyKeyRepository>();
        services.AddScoped<AdminIdempotencyGuard>();
        services.AddSingleton<TimeProvider>(_clock);
        services.AddOptions();
        _services = services.BuildServiceProvider();
    }

    public void Dispose() => _services.Dispose();

    [Fact]
    public async Task Same_key_same_body_returns_previous_result()
    {
        var first = await Send("key-1", """{"percent":1000}""");
        var second = await Send("key-1", """{"percent":1000}""");

        Assert.Null(first);
        Assert.Equal(1, _effects);
        var replay = Assert.IsType<ContentResult>(second);
        Assert.Equal(StatusCodes.Status200OK, replay.StatusCode);
        Assert.Equal("""{"effect":1}""", replay.Content);
    }

    [Fact]
    public async Task Same_key_other_body_conflicts()
    {
        await Send("key-1", """{"percent":1000}""");
        var second = await Send("key-1", """{"percent":2000}""");

        Assert.Equal(1, _effects);
        var conflict = Assert.IsType<ObjectResult>(second);
        Assert.Equal(StatusCodes.Status409Conflict, conflict.StatusCode);
        Assert.Equal("Idempotency.Conflict", Assert.IsType<Error>(conflict.Value).Code);
    }

    [Fact]
    public async Task Without_key_every_call_runs_as_today()
    {
        await Send(null, """{"percent":1000}""");
        await Send(null, """{"percent":1000}""");

        Assert.Equal(2, _effects);
    }

    [Fact]
    public async Task Key_belongs_to_the_operator_and_the_route()
    {
        await Send("key-1", "{}");
        await Send("key-1", "{}", operatorId: Guid.NewGuid());
        await Send("key-1", "{}", path: "/admin/subscription/tenants/7d0b1f8e-0000-0000-0000-000000000002/discount");

        Assert.Equal(3, _effects);
    }

    [Fact]
    public async Task Expired_key_runs_again()
    {
        await Send("key-1", "{}");
        _clock.Advance(TimeSpan.FromHours(25));
        var again = await Send("key-1", """{"other":true}""");

        Assert.Null(again);
        Assert.Equal(2, _effects);
    }

    [Fact]
    public async Task Failed_result_frees_the_key_for_a_retry()
    {
        await Send("key-1", "{}", status: StatusCodes.Status400BadRequest);
        var retry = await Send("key-1", "{}");

        Assert.Null(retry);
        Assert.Equal(2, _effects);
    }

    [Fact]
    public async Task No_content_result_replays_its_status()
    {
        await Send("key-1", "{}", status: StatusCodes.Status204NoContent);
        var replay = await Send("key-1", "{}");

        Assert.Equal(1, _effects);
        Assert.Equal(StatusCodes.Status204NoContent, Assert.IsType<StatusCodeResult>(replay).StatusCode);
    }

    [Fact]
    public async Task Body_stays_readable_for_model_binding()
    {
        await Send("key-1", """{"percent":1000}""");

        Assert.Equal(["""{"percent":1000}"""], _boundBodies);
    }

    private async Task<IActionResult?> Send(
        string? key,
        string body,
        Guid? operatorId = null,
        string path = DiscountPath,
        int status = StatusCodes.Status200OK
    )
    {
        var http = new DefaultHttpContext { RequestServices = _services };
        http.Request.Method = HttpMethods.Post;
        http.Request.Path = path;
        http.Request.ContentType = "application/json";
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        if (key is not null)
            http.Request.Headers[AdminIdempotentAttribute.HeaderName] = key;
        http.User = new ClaimsPrincipal(
            new ClaimsIdentity([new Claim("sub", (operatorId ?? Operator).ToString())], "test")
        );

        var actionContext = new ActionContext(http, new RouteData(), new ActionDescriptor());
        var executing = new ResourceExecutingContext(actionContext, [], new List<IValueProviderFactory>());

        await new AdminIdempotentAttribute().OnResourceExecutionAsync(
            executing,
            async () =>
            {
                using var reader = new StreamReader(http.Request.Body, leaveOpen: true);
                _boundBodies.Add(await reader.ReadToEndAsync());
                _effects++;
                IActionResult result = status switch
                {
                    StatusCodes.Status204NoContent => new NoContentResult(),
                    StatusCodes.Status400BadRequest => new BadRequestObjectResult(new Error("X.Invalid", "x")),
                    _ => new ObjectResult(new { effect = _effects }) { StatusCode = status },
                };
                return new ResourceExecutedContext(actionContext, []) { Result = result };
            }
        );

        return executing.Result;
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
