using TaxVision.Tasks.Application.Reminders;
using TaxVision.Tasks.Domain.Tasks;
using TaxVision.Tasks.Domain.ValueObjects;

namespace TaxVision.Tasks.Tests.Tasks;

// Reminder ignora una clave existente en cualquier estado: cada ciclo de vida lleva la suya.
public sealed class TaskReminderContractsTests
{
    [Fact]
    public void RequestKey_FirstLifecycle_KeepsLegacyFormat()
    {
        var taskId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        Assert.Equal($"task-created:{taskId:N}:{userId:N}", TaskReminderContracts.RequestKey(taskId, userId, 0));
        Assert.Equal($"task-created:{taskId:N}:{userId:N}:r2", TaskReminderContracts.RequestKey(taskId, userId, 2));
    }

    // F1-11 (PB-12): el recordatorio sale por correo; la descripción libre de la tarea no va en él.
    [Fact]
    public void Requested_does_not_carry_the_task_description()
    {
        var now = new DateTime(2026, 4, 1, 12, 0, 0, DateTimeKind.Utc);
        var task = TaskItem
            .Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                TaskTitle.Create("Prepare 1040").Value,
                TaskDescription.Create("Client SSN 123-45-6789, call before filing").Value,
                TaskPriority.Normal,
                TaskReference.None,
                DueDate.Create(now.AddDays(3), "America/New_York", false).Value,
                null,
                null,
                now
            )
            .Value;

        var evt = TaskReminderContracts.Requested(task, Guid.NewGuid(), 60, "corr");

        Assert.Equal("Prepare 1040", evt.Title);
        Assert.Null(evt.Body);
    }

    // PB-07: Reminder borra los avisos del cliente por su CustomerId.
    [Fact]
    public void Requested_and_client_response_carry_the_customer_of_the_task()
    {
        var now = new DateTime(2026, 4, 1, 12, 0, 0, DateTimeKind.Utc);
        var customer = Guid.NewGuid();
        var task = TaskItem
            .Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                TaskTitle.Create("Prepare 1040").Value,
                null,
                TaskPriority.Normal,
                TaskReference.Create(customer, 2025).Value,
                DueDate.Create(now.AddDays(3), "America/New_York", false).Value,
                null,
                null,
                now
            )
            .Value;

        var requested = TaskReminderContracts.Requested(task, Guid.NewGuid(), 60, "corr");
        var clientResponse = TaskReminderContracts.ClientResponseExpected(
            task,
            Guid.NewGuid(),
            now.AddDays(2),
            "America/New_York",
            "corr"
        );

        Assert.Equal(customer, requested.CustomerId);
        Assert.Equal(customer, clientResponse.CustomerId);
    }
}
