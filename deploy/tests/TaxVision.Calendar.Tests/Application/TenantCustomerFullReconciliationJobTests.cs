using System.Reflection;
using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Web.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Calendar.Application.Customers.Abstractions;
using TaxVision.Calendar.Application.Projections.Abstractions;
using TaxVision.Calendar.Infrastructure.Customers;
using TaxVision.Calendar.Infrastructure.Jobs;
using Xunit;

namespace TaxVision.Calendar.Tests.Application;

/// <summary>
/// La reconciliación de clientes deja su corrida en el registro de jobs: si Customer no responde, la vuelta no terminó
/// y cuenta como fallo (antes quedaba como éxito).
/// </summary>
public sealed class TenantCustomerFullReconciliationJobTests
{
    [Fact]
    public async Task A_pass_without_Customer_is_recorded_as_failed()
    {
        var recorder = new CapturingRecorder();
        var services = new ServiceCollection()
            .AddSingleton<IOptions<CustomerClientOptions>>(
                Options.Create(
                    new CustomerClientOptions { ReconciliationPageSize = 2, ReconciliationIntervalHours = 1 }
                )
            )
            .AddSingleton<IHostApplicationLifetime>(new StartedLifetime())
            .AddSingleton<ICalendarCustomerClient>(Unreachable.Create<ICalendarCustomerClient>())
            .AddScoped(_ => Unreachable.Create<ICustomerDirectoryRepository>())
            .AddScoped(_ => Unreachable.Create<IUnitOfWork>())
            .AddScoped<ICorrelationContext, CorrelationContext>()
            .BuildServiceProvider();
        var job = new TenantCustomerFullReconciliationJob(
            services,
            NullLogger<TenantCustomerFullReconciliationJob>.Instance,
            recorder
        );

        await job.StartAsync(CancellationToken.None);
        var run = await recorder.First.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await job.StopAsync(CancellationToken.None);

        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(JobRunPassExtensions.IncompleteErrorCode, run.ErrorCode);
    }

    private sealed class CapturingRecorder : IJobRunRecorder
    {
        public TaskCompletionSource<(JobRunOutcome Outcome, string? ErrorCode)> First { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task RecordAsync(
            string job,
            DateTimeOffset startedAtUtc,
            JobRunOutcome outcome,
            string? errorCode,
            CancellationToken ct = default
        )
        {
            First.TrySetResult((outcome, errorCode));
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Doble que responde null a todo (Customer caído para el cliente); cualquier otro uso lo hace fallar.
    /// </summary>
    private class Unreachable : DispatchProxy
    {
        public static T Create<T>()
            where T : class => Create<T, Unreachable>();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "ListAllForReconciliationAsync")
                return Task.FromResult<RemoteCustomerReconciliationPage?>(null);
            throw new NotSupportedException(targetMethod?.Name);
        }
    }

    private sealed class StartedLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted { get; } = new(canceled: true);
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() { }
    }
}
