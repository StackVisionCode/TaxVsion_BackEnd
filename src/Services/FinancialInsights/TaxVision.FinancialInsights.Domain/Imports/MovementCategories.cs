using System.Diagnostics.CodeAnalysis;

namespace TaxVision.FinancialInsights.Domain.Imports;

/// <summary>
/// Catálogo cerrado de categorías. Es una sugerencia contable, no una deducción ni una decisión fiscal.
/// Los textos guardados antes del catálogo no se reescriben: se traducen al leer con la tabla de alias.
/// </summary>
public static class MovementCategories
{
    public const string Uncategorized = "Uncategorized";

    /// <summary>Marca con la que se guarda una categoría propia de la oficina. Al leer se quita.</summary>
    public const string OwnMarker = "#";

    /// <summary>En el orden en que se ofrece al elegir; lo que no encaja va al final.</summary>
    public static readonly IReadOnlyList<string> All =
    [
        "Advertising",
        "Auto & Transport",
        "Bank Fees",
        "Bill Payment",
        "Cash Withdrawal",
        "Deposit",
        "Donations",
        "Education",
        "Entertainment",
        "Fuel",
        "Government & Licenses",
        "Groceries",
        "Income",
        "Insurance",
        "Interest",
        "Loan Payment",
        "Meals",
        "Medical",
        "Office Supplies",
        "Payroll",
        "Personal Care",
        "Professional Services",
        "Refund",
        "Rent",
        "Repairs & Maintenance",
        "Shopping",
        "Software & Subscriptions",
        "Taxes",
        "Transfer",
        "Travel",
        "Utilities",
        Uncategorized,
    ];

    // Texto guardado → categoría con la que se lee.
    private static readonly (string Category, string[] Stored)[] Aliases =
    [
        ("Advertising", ["Advertising & Marketing", "Marketing"]),
        ("Auto & Transport", ["Auto Parts", "Automotive", "Auto", "Transportation", "Transport", "Tolls", "Parking"]),
        ("Bank Fees", ["Bank Fee", "Fees", "Fee", "Loan Fee", "Service Fee", "Service Fees"]),
        ("Bill Payment", ["Bill Payments", "Payments", "Payment", "ACH Payment", "Loan or bill payment"]),
        ("Cash Withdrawal", ["Cash Withdrawals", "ATM", "ATM Withdrawal", "Withdrawal"]),
        ("Deposit", ["Deposits", "Cash Deposit"]),
        ("Donations", ["Donation", "Charity", "Charitable Donations"]),
        ("Entertainment", ["Alcohol", "Alcohol / liquor", "Alcohol and tobacco"]),
        ("Fuel", ["Gas", "Gasoline", "Gas Station"]),
        ("Government & Licenses", ["Government Services", "Fees and licenses", "Licenses"]),
        ("Groceries", ["Grocery", "Convenience store"]),
        ("Income", ["Sales", "Sales/income", "Sales/receipts", "Revenue"]),
        ("Loan Payment", ["Loan Payments", "Loan"]),
        (
            "Meals",
            [
                "Food",
                "Food & Dining",
                "Food & drink",
                "Food and drink",
                "Meals & Entertainment",
                "Restaurants",
                "Restaurant",
                "Dining",
            ]
        ),
        ("Medical", ["Dental services", "Healthcare", "Health"]),
        ("Office Supplies", ["Supplies", "Office/Other"]),
        ("Payroll", ["Salary", "Wages"]),
        ("Professional Services", ["Legal", "Accounting"]),
        ("Refund", ["Refunds", "Bank fee refund", "Bank fees refund"]),
        ("Rent", ["Storage"]),
        ("Repairs & Maintenance", ["Home Improvement", "Repairs", "Maintenance"]),
        ("Shopping", ["General Merchandise"]),
        (
            "Software & Subscriptions",
            [
                "Software",
                "Software & Apps",
                "Software / subscriptions",
                "Software/Subscriptions",
                "Software/technology",
                "Subscriptions",
                "Subscription",
                "Digital content",
            ]
        ),
        ("Taxes", ["Tax"]),
        (
            "Transfer",
            [
                "Transfers",
                "Bank transfer",
                "ACH Transfer",
                "Transfer in",
                "Transfer out",
                "Transfer from own account",
                "Transfer to own account",
                "Transfer to savings",
            ]
        ),
        ("Travel", ["Travel/tolls"]),
        ("Utilities", ["Utility", "Phone", "Internet"]),
    ];

    private static readonly Dictionary<string, string> ByName = All.ToDictionary(
        name => name,
        StringComparer.OrdinalIgnoreCase
    );

    private static readonly Dictionary<string, string> ByStored = Aliases
        .SelectMany(a => a.Stored.Select(stored => (Stored: stored, a.Category)))
        .Concat(All.Select(name => (Stored: name, Category: name)))
        .ToDictionary(p => p.Stored, p => p.Category, StringComparer.OrdinalIgnoreCase);

    /// <summary>En minúsculas, todo texto guardado que se lee como una categoría con nombre.</summary>
    public static readonly IReadOnlyList<string> Recognized = ByStored
        .Where(p => p.Value != Uncategorized)
        .Select(p => p.Key.ToLowerInvariant())
        .ToArray();

    /// <summary>Texto con el que se guarda una categoría propia de la oficina.</summary>
    public static string Own(string name) => OwnMarker + name.Trim();

    public static bool IsOwn([NotNullWhen(true)] string? stored) =>
        stored is not null
        && stored.Length > OwnMarker.Length
        && stored.StartsWith(OwnMarker, StringComparison.Ordinal);

    /// <summary>El texto guardado tal como se muestra: una categoría propia va sin su marca.</summary>
    public static string Shown(string stored) => IsOwn(stored) ? stored[OwnMarker.Length..] : stored;

    /// <summary>¿Es un nombre del catálogo o un texto que se lee como uno?</summary>
    public static bool IsKnown(string? text) => text is not null && ByStored.ContainsKey(text.Trim());

    /// <summary>
    /// La categoría con la que se lee un texto guardado: la propia de la oficina por su nombre, la del catálogo por
    /// su alias. Lo que no se reconoce queda sin categoría.
    /// </summary>
    public static string Normalize(string? stored) =>
        stored?.Trim() is { } text && IsOwn(text) ? Shown(text) : FromCatalog(stored);

    /// <summary>Solo el catálogo y sus alias: lo que sugiere la IA nunca entra como categoría propia.</summary>
    public static string FromCatalog(string? stored) =>
        stored is not null && ByStored.TryGetValue(stored.Trim(), out var category) ? category : Uncategorized;

    /// <summary>Elegir una categoría: solo vale un nombre del catálogo, no un alias.</summary>
    public static bool TryGet(string? value, [NotNullWhen(true)] out string? category)
    {
        category = null;
        return value is not null && ByName.TryGetValue(value.Trim(), out category);
    }

    /// <summary>
    /// En minúsculas, los textos guardados que se leen como esta categoría con nombre. Un nombre fuera del
    /// catálogo es una categoría propia: se guarda con su marca.
    /// </summary>
    public static IReadOnlyList<string> StoredAs(string category) =>
        !ByName.ContainsKey(category.Trim())
            ? [Own(category).ToLowerInvariant()]
            : ByStored
                .Where(p =>
                    p.Value != Uncategorized && string.Equals(p.Value, category, StringComparison.OrdinalIgnoreCase)
                )
                .Select(p => p.Key.ToLowerInvariant())
                .ToArray();

    /// <summary>En minúsculas, los textos guardados cuya categoría leída contiene el texto buscado.</summary>
    public static IReadOnlyList<string> StoredMatching(string search) =>
        ByStored
            .Where(p => p.Value != Uncategorized && p.Value.Contains(search, StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Key.ToLowerInvariant())
            .ToArray();
}
