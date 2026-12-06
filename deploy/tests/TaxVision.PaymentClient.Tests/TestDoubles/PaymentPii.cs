using System.Reflection;
using System.Text.RegularExpressions;

namespace TaxVision.PaymentClient.Tests.TestDoubles;

/// <summary>
/// Regla de PII de pago de F6: ningún DTO de plataforma expone referencias de método, tokens, PAN, TaxpayerId
/// ni el motivo de fallo crudo del proveedor. Recorre las propiedades y los tipos anidados (listas incluidas).
/// </summary>
internal static partial class PaymentPii
{
    [GeneratedRegex(@"MethodReference|Token|(^|[a-z])Pan([A-Z]|$)|TaxpayerId|FailureReason|FailureMessage")]
    private static partial Regex Forbidden();

    public static IReadOnlyList<string> ForbiddenProperties(Type root, params string[] extra)
    {
        var found = new List<string>();
        Walk(root, extra, found, []);
        return found;
    }

    private static void Walk(Type type, string[] extra, List<string> found, HashSet<Type> seen)
    {
        if (!seen.Add(type))
            return;

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (Forbidden().IsMatch(property.Name) || extra.Contains(property.Name))
                found.Add($"{type.Name}.{property.Name}");

            var nested = Unwrap(property.PropertyType);
            if (nested is not null)
                Walk(nested, extra, found, seen);
        }
    }

    // Solo se recorren los records propios del servicio.
    private static Type? Unwrap(Type type)
    {
        var element =
            type.IsArray ? type.GetElementType()!
            : type.IsGenericType && type.GetGenericArguments().Length == 1 ? type.GetGenericArguments()[0]
            : type;
        return element.Namespace?.StartsWith("TaxVision.", StringComparison.Ordinal) == true ? element : null;
    }
}
