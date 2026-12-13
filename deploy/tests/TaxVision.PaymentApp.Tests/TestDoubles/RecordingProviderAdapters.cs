using System.Reflection;
using BuildingBlocks.Results;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Domain.ValueObjects;

namespace TaxVision.PaymentApp.Tests.TestDoubles;

/// <summary>Proveedor falso que guarda customers: anota lo que se desvincula y se borra, y puede fallar.</summary>
public sealed class RecordingProviderAdapters : IPaymentAdapterFactory
{
    public List<string> DetachedMethods { get; } = [];
    public List<string> DeletedCustomers { get; } = [];
    public bool Fails { get; set; }

    public IPaymentProvider Resolve(PaymentProviderCode code)
    {
        var proxy = DispatchProxy.Create<ICustomerKeepingProvider, Proxy>();
        ((Proxy)(object)proxy).Owner = this;
        return proxy;
    }

    public interface ICustomerKeepingProvider : IPaymentProvider, IProviderCustomerDeletion;

    public class Proxy : DispatchProxy
    {
        public RecordingProviderAdapters Owner { get; set; } = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method?.Name)
            {
                case nameof(IPaymentProvider.DetachPaymentMethodAsync):
                    Owner.DetachedMethods.Add((string)args![0]!);
                    return Task.FromResult(Result.Success());
                case nameof(IProviderCustomerDeletion.DeleteCustomerAsync) when Owner.Fails:
                    return Task.FromResult(Result.Failure(new Error("Stripe.Customer.DeleteFailed", "Outage.")));
                case nameof(IProviderCustomerDeletion.DeleteCustomerAsync):
                    Owner.DeletedCustomers.Add((string)args![0]!);
                    return Task.FromResult(Result.Success());
                default:
                    throw new NotSupportedException(method?.Name);
            }
        }
    }
}
