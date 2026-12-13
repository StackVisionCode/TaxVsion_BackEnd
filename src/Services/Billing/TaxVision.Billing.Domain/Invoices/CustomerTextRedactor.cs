using System.Text.RegularExpressions;
using TaxVision.Billing.Domain.ValueObjects;

namespace TaxVision.Billing.Domain.Invoices;

/// <summary>
/// PB-07: quita de un texto el nombre (completo o por partes), el correo y el teléfono del cliente borrado. El nombre
/// se cambia por el de reemplazo; el contacto se borra.
/// </summary>
internal sealed class CustomerTextRedactor
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);
    private readonly Regex? _pattern;
    private readonly Regex _repeated;
    private readonly string _erasedName;

    private CustomerTextRedactor(Regex? pattern, string erasedName)
    {
        _pattern = pattern;
        _erasedName = erasedName;
        var erased = Regex.Escape(erasedName);
        _repeated = new Regex($"{erased}(?:\\s+{erased})+", RegexOptions.IgnoreCase, Timeout);
    }

    public static CustomerTextRedactor For(CustomerSnapshot customer, string erasedName)
    {
        var names = new List<string>();
        if (!string.IsNullOrWhiteSpace(customer.Name))
        {
            names.Add(customer.Name.Trim());
            names.AddRange(
                customer
                    .Name.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(part => part.Length >= 2)
            );
        }

        var alternatives = names
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(n => n.Length)
            .Select(n => $"(?<name>\\b{Regex.Escape(n)}\\b)")
            .ToList();
        foreach (var contact in new[] { customer.Email, customer.Phone })
            if (!string.IsNullOrWhiteSpace(contact))
                alternatives.Insert(0, $"(?<contact>{Regex.Escape(contact.Trim())})");

        var pattern =
            alternatives.Count == 0
                ? null
                : new Regex(string.Join('|', alternatives), RegexOptions.IgnoreCase, Timeout);
        return new CustomerTextRedactor(pattern, erasedName);
    }

    public string Redact(string text)
    {
        if (_pattern is null || string.IsNullOrEmpty(text))
            return text;
        var redacted = _pattern.Replace(text, m => m.Groups["name"].Success ? _erasedName : string.Empty);
        return redacted == text ? text : _repeated.Replace(redacted, _erasedName);
    }
}
