using System.Reflection;
using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Security;

/// <summary>
/// [AllowApplications]: el modo lo da el servicio; sin fuente registrada es Off y nada cambia.
/// </summary>
public sealed class ApplicationAuthorizationFilterTests
{
    [Fact]
    public async Task Without_a_mode_source_the_filter_does_nothing()
    {
        var context = BuildContext(nameof(TripsController.List), AccessApplication.ClientPortal, mode: null);

        await new ApplicationAuthorizationFilter().OnAuthorizationAsync(context);

        Assert.Null(context.Result);
    }

    [Fact]
    public async Task Off_lets_any_application_through()
    {
        var context = BuildContext(
            nameof(TripsController.List),
            AccessApplication.ClientPortal,
            ApplicationAccessMode.Off
        );

        await new ApplicationAuthorizationFilter().OnAuthorizationAsync(context);

        Assert.Null(context.Result);
    }

    [Fact]
    public async Task Measure_logs_and_lets_another_application_through()
    {
        var logs = new CapturingLoggerProvider();
        var context = BuildContext(
            nameof(TripsController.List),
            AccessApplication.ClientPortal,
            ApplicationAccessMode.Measure,
            logs
        );

        await new ApplicationAuthorizationFilter().OnAuthorizationAsync(context);

        Assert.Null(context.Result);
        Assert.Contains(logs.Messages, m => m.Contains("would deny", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Enforce_denies_another_application_with_its_code()
    {
        var context = BuildContext(
            nameof(TripsController.List),
            AccessApplication.ClientPortal,
            ApplicationAccessMode.Enforce
        );

        await new ApplicationAuthorizationFilter().OnAuthorizationAsync(context);

        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
        var problem = Assert.IsType<ProblemDetails>(result.Value);
        Assert.Equal("Authz.ApplicationNotAllowed", problem.Extensions["code"]);
        Assert.Equal(AuthorizationDenialReasons.Application, problem.Extensions["reason"]);
    }

    [Fact]
    public async Task Enforce_lets_the_declared_application_through()
    {
        var context = BuildContext(
            nameof(TripsController.List),
            AccessApplication.ClientMobile,
            ApplicationAccessMode.Enforce
        );

        await new ApplicationAuthorizationFilter().OnAuthorizationAsync(context);

        Assert.Null(context.Result);
    }

    [Fact]
    public async Task A_token_without_app_passes_and_is_logged()
    {
        var logs = new CapturingLoggerProvider();
        var context = BuildContext(nameof(TripsController.List), app: null, ApplicationAccessMode.Enforce, logs);

        await new ApplicationAuthorizationFilter().OnAuthorizationAsync(context);

        Assert.Null(context.Result);
        Assert.Contains(logs.Messages, m => m.Contains("without the app claim", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Actions_without_the_attribute_are_not_affected()
    {
        var context = BuildContext(
            nameof(StaffController.Read),
            AccessApplication.ClientPortal,
            ApplicationAccessMode.Enforce,
            controller: typeof(StaffController)
        );

        await new ApplicationAuthorizationFilter().OnAuthorizationAsync(context);

        Assert.Null(context.Result);
    }

    [Fact]
    public async Task The_method_attribute_wins_over_the_controller()
    {
        var context = BuildContext(
            nameof(TripsController.Shared),
            AccessApplication.ClientPortal,
            ApplicationAccessMode.Enforce
        );

        await new ApplicationAuthorizationFilter().OnAuthorizationAsync(context);

        Assert.Null(context.Result);
    }

    [Fact]
    public async Task Anonymous_actions_are_skipped()
    {
        var context = BuildContext(
            nameof(TripsController.Public),
            AccessApplication.ClientPortal,
            ApplicationAccessMode.Enforce
        );

        await new ApplicationAuthorizationFilter().OnAuthorizationAsync(context);

        Assert.Null(context.Result);
    }

    private static AuthorizationFilterContext BuildContext(
        string methodName,
        string? app,
        ApplicationAccessMode? mode,
        CapturingLoggerProvider? logs = null,
        Type? controller = null
    )
    {
        var controllerType = controller ?? typeof(TripsController);
        var descriptor = new ControllerActionDescriptor
        {
            MethodInfo = controllerType.GetMethod(methodName)!,
            ControllerTypeInfo = controllerType.GetTypeInfo(),
        };

        List<Claim> claims = [new(ClaimNames.ActorType, ActorType.CustomerPortal.ToString())];
        if (app is not null)
            claims.Add(new Claim(AccessApplication.ClaimName, app));

        var services = new ServiceCollection();
        services.AddLogging(builder =>
        {
            if (logs is not null)
                builder.AddProvider(logs);
        });
        if (mode is not null)
            services.AddSingleton<IApplicationAccessModeSource>(new FixedMode(mode.Value));

        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: "Test")),
            RequestServices = services.BuildServiceProvider(),
        };
        return new AuthorizationFilterContext(new ActionContext(httpContext, new RouteData(), descriptor), []);
    }

    private sealed class FixedMode(ApplicationAccessMode mode) : IApplicationAccessModeSource
    {
        public Task<ApplicationAccessMode> GetModeAsync(CancellationToken ct) => Task.FromResult(mode);
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public List<string> Messages { get; } = [];

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(Messages);

        public void Dispose() { }

        private sealed class CapturingLogger(List<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter
            ) => messages.Add(formatter(state, exception));
        }
    }

    [AllowApplications(AccessApplication.ClientMobile)]
    private sealed class TripsController
    {
        public void List() { }

        [AllowApplications(AccessApplication.ClientMobile, AccessApplication.ClientPortal)]
        public void Shared() { }

        [AllowAnonymous]
        public void Public() { }
    }

    private sealed class StaffController
    {
        public void Read() { }
    }
}
