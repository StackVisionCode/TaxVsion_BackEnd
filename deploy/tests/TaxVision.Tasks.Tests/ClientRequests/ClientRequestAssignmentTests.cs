using BuildingBlocks.Common;
using TaxVision.Tasks.Application.ClientRequests.Commands;
using TaxVision.Tasks.Application.ClientRequests.Queries;
using TaxVision.Tasks.Domain.ClientRequests;
using TaxVision.Tasks.Domain.Projections;
using TaxVision.Tasks.Domain.Tasks;
using TaxVision.Tasks.Domain.ValueObjects;
using TaxVision.Tasks.Tests.Dependencies;

namespace TaxVision.Tasks.Tests.ClientRequests;

/// <summary>
/// SP-02: las solicitudes de documentos siguen la misma asignación de clientes que el resto de Tasks.
/// Un empleado sin el cliente asignado no la ve, no la crea y no la cierra; y el cliente y la tarea
/// tienen que ser de la oficina.
/// </summary>
public sealed class ClientRequestAssignmentTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid Mine = Guid.NewGuid();
    private static readonly Guid NotMine = Guid.NewGuid();
    private static readonly Guid Employee = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Listing_by_customer_hides_a_customer_that_is_not_assigned()
    {
        var repository = new InMemoryClientRequestRepository(NewRequest(NotMine));

        var result = await ListCustomerClientRequestsHandler.Handle(
            new ListCustomerClientRequestsQuery(TenantId, NotMine, false, Employee, CanViewAll: false),
            repository,
            new OnlyTheseCustomers(Mine),
            CancellationToken.None
        );

        Assert.Empty(result.Value);
    }

    [Fact]
    public async Task Listing_by_task_returns_only_requests_of_assigned_customers()
    {
        var taskId = Guid.NewGuid();
        var mine = NewRequest(Mine, taskId);
        var repository = new InMemoryClientRequestRepository(mine, NewRequest(NotMine, taskId));

        var result = await ListTaskClientRequestsHandler.Handle(
            new ListTaskClientRequestsQuery(TenantId, taskId, Employee, CanViewAll: false),
            repository,
            new OnlyTheseCustomers(Mine),
            CancellationToken.None
        );

        Assert.Equal(mine.Id, Assert.Single(result.Value).Id);
    }

    [Fact]
    public async Task Resolving_a_request_of_an_unassigned_customer_is_not_found()
    {
        var request = NewRequest(NotMine);

        var result = await ResolveClientRequestHandler.Handle(
            new ResolveClientRequestCommand(
                TenantId,
                Employee,
                request.Id,
                ClientRequestResolution.Cancel,
                "x",
                CanViewAll: false
            ),
            new InMemoryClientRequestRepository(request),
            new RecordingUnitOfWork(),
            new OnlyTheseCustomers(Mine),
            CancellationToken.None
        );

        Assert.Equal(ClientRequestErrors.NotFound.Code, result.Error.Code);
        Assert.Equal(ClientRequestStatus.Pending, request.Status);
    }

    [Theory]
    [InlineData(true, false, "ClientRequest.CustomerNotVisible")] // cliente de la oficina pero no asignado
    [InlineData(false, true, "ClientRequest.CustomerNotVisible")] // cliente que no es de la oficina
    public async Task Creating_for_a_customer_the_employee_cannot_see_is_rejected(
        bool inOffice,
        bool canViewAll,
        string expected
    )
    {
        var customer = inOffice ? NotMine : Guid.NewGuid();
        var requests = new InMemoryClientRequestRepository();

        var result = await CreateAsync(
            new CreateClientRequestCommand(
                TenantId,
                Employee,
                customer,
                null,
                "W-2",
                null,
                null,
                CanViewAll: canViewAll
            ),
            requests
        );

        Assert.Equal(expected, result.Error.Code);
    }

    [Fact]
    public async Task Creating_for_a_task_of_another_customer_is_rejected()
    {
        var otherCustomersTask = NewTask(NotMine);

        var result = await CreateAsync(
            new CreateClientRequestCommand(TenantId, Employee, Mine, otherCustomersTask.Id, "W-2", null, null),
            new InMemoryClientRequestRepository(),
            otherCustomersTask
        );

        Assert.Equal("ClientRequest.TaskNotFound", result.Error.Code);
    }

    [Fact]
    public async Task Creating_for_an_assigned_customer_works()
    {
        var task = NewTask(Mine);

        var result = await CreateAsync(
            new CreateClientRequestCommand(TenantId, Employee, Mine, task.Id, "W-2", null, null),
            new InMemoryClientRequestRepository(),
            task
        );

        Assert.True(result.IsSuccess);
    }

    private static Task<BuildingBlocks.Results.Result<TaxVision.Tasks.Application.ClientRequests.ClientRequestResponse>> CreateAsync(
        CreateClientRequestCommand command,
        InMemoryClientRequestRepository requests,
        params TaskItem[] tasks
    ) =>
        CreateClientRequestHandler.Handle(
            command,
            requests,
            new RecordingUnitOfWork(),
            new FakeMessageBus(),
            new NoOpCorrelationContext(),
            new FixedOfficeZone("Etc/UTC"),
            new OnlyTheseCustomers(Mine),
            new InMemoryCustomerDirectoryRepository(Directory(Mine), Directory(NotMine)),
            new InMemoryTaskRepository(tasks),
            CancellationToken.None
        );

    private static CustomerDirectoryEntry Directory(Guid customerId) =>
        CustomerDirectoryEntry.Create(TenantId, customerId, "Client", CustomerDirectoryStatus.Active, Now, null);

    private static ClientRequest NewRequest(Guid customerId, Guid? taskId = null) =>
        ClientRequest.Create(TenantId, customerId, Guid.NewGuid(), taskId, "W-2 2025", null, null, Now).Value;

    private static TaskItem NewTask(Guid customerId) =>
        TaskItem
            .Create(
                TenantId,
                Employee,
                TaskTitle.Create("Prepare return").Value,
                null,
                TaskPriority.Normal,
                TaskReference.Create(customerId, 2025).Value,
                DueDate.Create(Now.AddDays(5), "America/New_York", false).Value,
                null,
                Employee,
                Now
            )
            .Value;
}
