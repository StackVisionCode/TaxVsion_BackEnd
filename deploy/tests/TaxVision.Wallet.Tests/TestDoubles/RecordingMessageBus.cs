using System.Reflection;
using Wolverine;

namespace TaxVision.Wallet.Tests.TestDoubles;

/// <summary>Bus que solo anota lo publicado; cualquier otra llamada falla.</summary>
internal class RecordingMessageBus : DispatchProxy
{
    public List<object> Published { get; private set; } = [];

    public static (IMessageBus Bus, List<object> Published) Create()
    {
        var bus = DispatchProxy.Create<IMessageBus, RecordingMessageBus>();
        var proxy = (RecordingMessageBus)(object)bus;
        return (bus, proxy.Published);
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod?.Name != nameof(IMessageBus.PublishAsync))
            throw new NotSupportedException(targetMethod?.Name);

        Published.Add(args![0]!);
        return ValueTask.CompletedTask;
    }
}
