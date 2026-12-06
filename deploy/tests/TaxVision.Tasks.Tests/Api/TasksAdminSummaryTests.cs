using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using BuildingBlocks.Authorization;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaxVision.Tasks.Api.Controllers;
using TaxVision.Tasks.Application.Platform;
using TaxVision.Tasks.ClientForms.Application.Requests.Commands;
using TaxVision.Tasks.ClientForms.Domain.Audit;
using TaxVision.Tasks.Domain.Tasks;
using TaxVision.Tasks.Domain.ValueObjects;
using TaxVision.Tasks.Infrastructure.Persistence;
using TaxVision.Tasks.Tests.Dependencies;
using TaxVision.Tasks.Tests.TestDoubles;
using Xunit;
using static TaxVision.Tasks.Tests.ClientForms.FormRequestFixtures;

namespace TaxVision.Tasks.Tests.Api;

/// <summary>
/// Consola: conteos de tareas y formularios de una oficina, y la auditoría de revelados de respuestas sensibles como
/// metadatos (quién, cuándo, sobre qué formulario). Nada de nombres, correos, teléfonos ni identificadores.
/// </summary>
public sealed partial class TasksAdminSummaryTests
{
    private const string LeakedIdentifier = "123456789";
    private static readonly Guid Owner = Guid.NewGuid();

    [Fact]
    public async Task Returns_counts_only()
    {
        AssertHasNoPersonalFields(typeof(TasksTenantSummaryResponse));
        Assert.All(
            typeof(TasksTenantSummaryResponse).GetProperties(),
            property => Assert.Equal(typeof(int), property.PropertyType)
        );
        await using var db = NewContext();
        var completed = NewTask(TenantId);
        Assert.True(completed.Complete(Owner, Now).IsSuccess);
        var cancelled = NewTask(TenantId);
        Assert.True(cancelled.Cancel("Client left", Owner, Now).IsSuccess);
        var trashed = NewTask(TenantId);
        Assert.True(trashed.Delete(Owner, Now, trashed.Id).IsSuccess);
        db.Tasks.AddRange(NewTask(TenantId), completed, cancelled, trashed, NewTask(Guid.NewGuid()));
        var submitted = CustomerRequest();
        Submit(submitted);
        db.FormRequests.AddRange(CustomerRequest(), submitted, CustomerRequest(tenantId: Guid.NewGuid()));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var summary = await GetTasksTenantSummaryHandler.Handle(
            new GetTasksTenantSummaryQuery(TenantId),
            new TasksPlatformReadService(db),
            CancellationToken.None
        );

        Assert.Equal(new TasksTenantSummaryResponse(3, 1, 1, 1, 1, 2, 1, 1, 0, 0, 0), summary);
    }

    [Fact]
    public async Task Reveal_audit_never_returns_identifier_values()
    {
        AssertHasNoPersonalFields(typeof(FormRevealAuditEntryResponse));
        await using var db = NewContext();
        var requestId = Guid.NewGuid();
        db.FormAuditEntries.AddRange(
            Entry(TenantId, requestId, RevealFormSensitiveAnswerHandler.Action, Now),
            Entry(TenantId, requestId, "request.created", Now),
            Entry(Guid.NewGuid(), requestId, RevealFormSensitiveAnswerHandler.Action, Now)
        );
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var page = await new TasksPlatformReadService(db).ListRevealAuditAsync(TenantId, 1, 50, default);

        var json = JsonSerializer.Serialize(page);
        Assert.DoesNotContain(LeakedIdentifier, json);
        Assert.DoesNotContain("203.0.113.7", json);
        Assert.DoesNotContain("Mozilla", json);
        Assert.Equal(new FormRevealAuditEntryResponse(requestId, UserId, "granted", Now), Assert.Single(page.Items));
    }

    [Fact]
    public async Task Reading_the_reveal_audit_is_a_sensitive_read()
    {
        await using var db = NewContext();
        var bus = new FakeMessageBus();

        var result = await ListFormRevealAuditHandler.Handle(
            new ListFormRevealAuditQuery(TenantId, 1, 50, OperatorStamps.Operator),
            new TasksPlatformReadService(db),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var record = OperatorStamps.SingleAudit(bus.Published);
        Assert.True(record.IsSensitiveRead);
        Assert.Equal(TenantId, record.TargetTenantId);
        Assert.Equal(TasksOperatorAudit.RevealAuditRead, record.Action);
    }

    [Theory]
    [InlineData(nameof(TasksAdminController.GetTenantSummary), PlatformPermissions.TenantsUsageRead)]
    [InlineData(nameof(TasksAdminController.ListRevealAudit), PlatformPermissions.TenantsAuditRead)]
    public void Each_read_requires_its_platform_permission(string action, string permission)
    {
        var method = typeof(TasksAdminController).GetMethod(action)!;

        Assert.Equal(
            [permission],
            method
                .GetCustomAttributes<HasPermissionAttribute>()
                .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
        );
        Assert.StartsWith(
            "tasks/admin/tenants/{tenantId:guid}/",
            method.GetCustomAttribute<HttpGetAttribute>()!.Template
        );
    }

    private static TasksDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<TasksDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new OperatorTenant()
        );

    private static TaskItem NewTask(Guid tenantId) =>
        TaskItem
            .Create(
                tenantId,
                Owner,
                TaskTitle.Create("Prepare return").Value,
                null,
                TaskPriority.Normal,
                TaskReference.Create(CustomerId, 2025).Value,
                null,
                null,
                Owner,
                Now
            )
            .Value;

    private static FormAuditEntry Entry(Guid tenantId, Guid requestId, string action, DateTime at) =>
        FormAuditEntry.Create(
            tenantId,
            Guid.NewGuid(),
            requestId,
            action,
            "granted",
            UserId,
            "staff",
            null,
            null,
            "203.0.113.7",
            "Mozilla/5.0",
            "corr",
            $"{{\"value\":\"{LeakedIdentifier}\"}}",
            at
        );

    private static readonly HashSet<string> ForbiddenWords =
    [
        "Name",
        "Email",
        "Phone",
        "Identifier",
        "Ssn",
        "Itin",
        "Ein",
        "Last4",
        "Address",
        "Ip",
        "Agent",
        "Details",
        "Value",
        "Cipher",
    ];

    // Revisa los nombres de las propiedades por palabras PascalCase.
    private static void AssertHasNoPersonalFields(Type type)
    {
        var violations = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => Words().Split(p.Name).Any(ForbiddenWords.Contains))
            .Select(p => p.Name)
            .ToList();
        Assert.True(violations.Count == 0, $"{type.Name} expone: {string.Join(", ", violations)}");
    }

    [GeneratedRegex(@"(?<=[a-z0-9])(?=[A-Z])")]
    private static partial Regex Words();

    // Tenant del operador (Platform), nunca el de la oficina consultada.
    private sealed class OperatorTenant : ITenantContext
    {
        public Guid TenantId => PlatformTenant.Id;
        public bool HasTenant => true;

        public void SetTenant(Guid tenantId) { }
    }
}
