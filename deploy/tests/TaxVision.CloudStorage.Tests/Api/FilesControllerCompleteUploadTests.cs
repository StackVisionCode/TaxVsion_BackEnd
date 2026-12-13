using System.Reflection;
using System.Security.Claims;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging;
using BuildingBlocks.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TaxVision.CloudStorage.Api.Controllers;
using TaxVision.CloudStorage.Application.Files;
using TaxVision.CloudStorage.Application.Files.Commands;
using TaxVision.CloudStorage.Domain.Files;
using Wolverine;

namespace TaxVision.CloudStorage.Tests.Api;

/// <summary>El aviso del origen del archivo puede guardar a la vez: terminar la subida se reintenta, no da 409.</summary>
public sealed class FilesControllerCompleteUploadTests
{
    [Fact]
    public async Task CompleteUpload_LosesTheRaceOnce_IsRetried()
    {
        var (controller, sent) = Build(conflicts: 1);

        var result = await controller.CompleteUpload(Guid.NewGuid(), default);

        Assert.IsType<AcceptedAtActionResult>(result);
        Assert.Equal(2, sent.Count);
    }

    [Fact]
    public async Task CompleteMultipartUpload_LosesTheRace_RetriesWithoutAssemblingAgain()
    {
        var (controller, sent) = Build(conflicts: 1);

        var result = await controller.CompleteMultipartUpload(
            Guid.NewGuid(),
            new CompleteMultipartUploadRequest("upload", []),
            default
        );

        Assert.IsType<AcceptedAtActionResult>(result);
        Assert.IsType<CompleteMultipartUploadCommand>(sent[0]);
        Assert.IsType<CompleteUploadCommand>(sent[1]);
    }

    [Fact]
    public async Task CompleteUpload_KeepsLosing_LetsTheConflictOut()
    {
        var (controller, _) = Build(conflicts: 10);

        await Assert.ThrowsAsync<ConflictException>(() => controller.CompleteUpload(Guid.NewGuid(), default));
    }

    private static (FilesController Controller, List<object> Sent) Build(int conflicts)
    {
        var bus = DispatchProxy.Create<IMessageBus, RivalBus>();
        var rival = (RivalBus)(object)bus;
        rival.Conflicts = conflicts;
        var correlation = DispatchProxy.Create<ICorrelationContext, EmptyProxy>();
        var controller = new FilesController(bus, correlation, null!, null!, null!)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(
                        new ClaimsIdentity(
                            [
                                new Claim("tenant_id", Guid.NewGuid().ToString()),
                                new Claim("sub", Guid.NewGuid().ToString()),
                            ],
                            "test"
                        )
                    ),
                },
            },
        };
        return (controller, rival.Sent);
    }

    public class RivalBus : DispatchProxy
    {
        public int Conflicts { get; set; }
        public List<object> Sent { get; } = [];

        protected override object Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Sent.Add(args![0]!);
            return Sent.Count <= Conflicts
                ? Task.FromException<Result>(
                    new ConflictException(WolverineConflictPolicy.ConcurrencyConflictCode, "Rival.")
                )
                : Task.FromResult(Result.Success());
        }
    }

    public class EmptyProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => null;
    }
}
