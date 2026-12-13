using System.Reflection;
using BuildingBlocks.Domain;
using TaxVision.Tasks.Infrastructure.Persistence;
using Wolverine.EntityFrameworkCore;
using Wolverine.Runtime;

namespace TaxVision.Tasks.Tests;

/// <summary>
/// Outbox de EF en memoria con la misma promesa que el de Wolverine: lo publicado queda pendiente y solo
/// sale si el <c>SaveChanges</c> del contexto confirma. Como el de Wolverine, saca los eventos de dominio de
/// los agregados rastreados (<see cref="DomainEvents"/>) y confirma la transacción abierta, si hay una. Lo que
/// no usa el código bajo prueba, lanza.
/// </summary>
public class RecordingDbContextOutbox : DispatchProxy
{
    internal TasksDbContext? Context { get; private set; }
    internal List<object> Pending { get; } = [];
    internal List<object> Flushed { get; } = [];
    internal List<IDomainEvent> DomainEvents { get; } = [];
    internal int Saves { get; private set; }

    internal static (IDbContextOutbox<TasksDbContext> Outbox, RecordingDbContextOutbox Recorder) Create(
        TasksDbContext? context = null
    )
    {
        var outbox = Create<IDbContextOutbox<TasksDbContext>, RecordingDbContextOutbox>();
        var recorder = (RecordingDbContextOutbox)(object)outbox;
        recorder.Context = context;
        return (outbox, recorder);
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        targetMethod?.Name switch
        {
            "get_DbContext" => Context,
            "PublishAsync" => Enqueue(args![0]!),
            "SaveChangesAndFlushMessagesAsync" => SaveAndFlushAsync(
                args!.OfType<MultiFlushMode>().FirstOrDefault(),
                args!.OfType<CancellationToken>().FirstOrDefault()
            ),
            _ => throw new NotSupportedException($"El doble de outbox no implementa {targetMethod?.Name}."),
        };

    private ValueTask Enqueue(object message)
    {
        Pending.Add(message);
        return ValueTask.CompletedTask;
    }

    private async Task SaveAndFlushAsync(MultiFlushMode mode, CancellationToken ct)
    {
        if (Context is not null)
        {
            var raised = Context.ChangeTracker.Entries<AggregateRoot>().SelectMany(e => e.Entity.DomainEvents).ToList();
            await Context.SaveChangesAsync(ct);
            if (Context.Database.CurrentTransaction is { } transaction)
                await transaction.CommitAsync(ct);
            DomainEvents.AddRange(raised);
        }
        Saves++;
        // Como Wolverine: por defecto solo envía la primera vez; las demás veces guarda sin enviar.
        if (Saves > 1 && mode != MultiFlushMode.AllowMultiples)
            return;
        Flushed.AddRange(Pending);
        Pending.Clear();
    }
}
