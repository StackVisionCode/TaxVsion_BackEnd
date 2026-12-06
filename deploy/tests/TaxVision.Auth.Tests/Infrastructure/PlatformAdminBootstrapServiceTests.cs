using System.Reflection;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Api.Bootstrap;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;
using TaxVision.Auth.Infrastructure.Security;

namespace TaxVision.Auth.Tests.Infrastructure;

/// <summary>SEC-04: la invitación de arranque deja el correo enmascarado en el log.</summary>
public sealed class PlatformAdminBootstrapServiceTests
{
    private const string Email = "founder@taxoffix.test";

    [Fact]
    public async Task Logs_masked_email()
    {
        await using var host = await BreakGlassTestHost.CreateAsync(services =>
        {
            services.AddScoped<IInvitationRepository, InvitationRepository>();
            services.AddSingleton<IInvitationTokenService, InvitationTokenService>();
            services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<AuthDbContext>());
        });
        var logger = new CapturingLogger<PlatformAdminBootstrapService>();
        var service = new PlatformAdminBootstrapService(
            host.ScopeFactory,
            Options.Create(
                new PlatformBootstrapOptions
                {
                    Enabled = true,
                    Email = Email,
                    InvitationToken = new string('k', 40),
                }
            ),
            new BreakGlassTestHost.NoopLifetime(),
            logger
        );

        var execute = typeof(PlatformAdminBootstrapService).GetMethod(
            "ExecuteAsync",
            BindingFlags.NonPublic | BindingFlags.Instance
        )!;
        await (Task)execute.Invoke(service, [CancellationToken.None])!;

        Assert.NotEmpty(logger.Messages);
        Assert.DoesNotContain(logger.Messages, message => message.Contains(Email));
        Assert.Contains(logger.Messages, message => message.Contains("f***@taxoffix.test"));
    }
}
