using System.Security.Claims;
using BuildingBlocks.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using TaxVision.CloudStorage.Api.Common;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Quotas;

namespace TaxVision.CloudStorage.Tests.Api;

public sealed class ClientQuotaErrorFilterTests
{
    public static TheoryData<string?, string> ClientCases()
    {
        var cases = new TheoryData<string?, string>();
        foreach (var actor in new[] { "CustomerPortal", "Guest", null })
        foreach (var error in new[] { QuotaErrors.Exceeded, QuotaErrors.Suspended, QuotaErrors.NotProvisioned })
            cases.Add(actor, error.Code);
        return cases;
    }

    [Theory]
    [MemberData(nameof(ClientCases))]
    public void A_client_never_sees_the_quota_reason(string? actorType, string code)
    {
        Assert.Equal((QuotaErrors.TemporarilyUnavailable, 409), Respond(actorType, new Error(code, "internal"), 403));
        Assert.Equal(
            (QuotaErrors.TemporarilyUnavailable, 409),
            Throw(actorType, new ConflictException(code, "internal"))
        );
    }

    [Theory]
    [InlineData("TenantEmployee")]
    [InlineData("TenantAdmin")]
    [InlineData("PlatformAdmin")]
    [InlineData("Service")]
    public void The_office_and_services_still_see_it(string actorType)
    {
        Assert.Equal((QuotaErrors.Exceeded, 409), Respond(actorType, QuotaErrors.Exceeded, 409));
        Assert.Null(Throw(actorType, new ConflictException(QuotaErrors.ConcurrentExceededCode, "internal")));
    }

    [Fact]
    public void Other_errors_reach_the_client_untouched()
    {
        Assert.Equal((FileErrors.UnsupportedType, 400), Respond("CustomerPortal", FileErrors.UnsupportedType, 400));
        Assert.Null(Throw("CustomerPortal", new ConflictException("Persistence.ConcurrencyConflict", "x")));
        Assert.Null(Throw("CustomerPortal", new InvalidOperationException()));
    }

    private static (Error, int)? Respond(string? actorType, Error error, int status)
    {
        var context = new ResultExecutingContext(
            Action(actorType),
            [],
            new ObjectResult(error) { StatusCode = status },
            new object()
        );
        new ClientQuotaErrorFilter().OnResultExecuting(context);
        return Read(context.Result);
    }

    private static (Error, int)? Throw(string? actorType, Exception exception)
    {
        var context = new ExceptionContext(Action(actorType), []) { Exception = exception };
        new ClientQuotaErrorFilter().OnException(context);
        Assert.Equal(context.Result is not null, context.ExceptionHandled);
        return Read(context.Result);
    }

    private static (Error, int)? Read(IActionResult? result) =>
        result is ObjectResult { Value: Error error, StatusCode: { } status } ? (error, status) : null;

    private static ActionContext Action(string? actorType) =>
        new(
            new DefaultHttpContext
            {
                User = new ClaimsPrincipal(
                    new ClaimsIdentity(actorType is null ? [] : [new Claim("actor_type", actorType)], "test")
                ),
            },
            new RouteData(),
            new ActionDescriptor()
        );
}
