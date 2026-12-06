using System.Reflection;
using System.Text.RegularExpressions;

namespace TaxVision.Customer.Tests.Application;

/// <summary>Revisa por reflexión que un DTO de plataforma no tenga campos de nombre, correo, teléfono ni identificador.</summary>
internal static partial class PersonalDataFreeContract
{
    private static readonly HashSet<string> ForbiddenWords =
    [
        "Name",
        "Names",
        "Email",
        "Phone",
        "Identifier",
        "Ssn",
        "Itin",
        "Ein",
        "Tin",
        "Last4",
        "Address",
        "Ip",
        "Agent",
        "Details",
        "Value",
        "Cipher",
    ];

    public static void AssertHasNoPersonalFields(Type type) =>
        Assert.True(
            Violations(type, []).Count == 0,
            $"{type.Name} expone campos personales: " + string.Join(", ", Violations(type, []))
        );

    private static List<string> Violations(Type type, HashSet<Type> visited)
    {
        var found = new List<string>();
        if (!visited.Add(type) || type.IsPrimitive || type.IsEnum || type.Namespace?.StartsWith("System") == true)
            return found;

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (Words().Split(property.Name).Any(word => ForbiddenWords.Contains(word)))
                found.Add($"{type.Name}.{property.Name}");
            var inner = property.PropertyType.IsGenericType
                ? property.PropertyType.GetGenericArguments()
                : [property.PropertyType];
            foreach (var nested in inner)
                found.AddRange(Violations(nested, visited));
        }
        return found;
    }

    // Parte un nombre PascalCase en palabras: "TaxIdentifierLast4" → Tax, Identifier, Last4.
    [GeneratedRegex(@"(?<=[a-z0-9])(?=[A-Z])")]
    private static partial Regex Words();
}
