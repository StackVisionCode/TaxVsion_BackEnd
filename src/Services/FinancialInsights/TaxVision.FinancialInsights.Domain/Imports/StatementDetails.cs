namespace TaxVision.FinancialInsights.Domain.Imports;

/// <summary>
/// Lo que el estado de cuenta dice de sí mismo: banco, cuenta, tipo y periodo. Todo es opcional: lo que no se
/// lee o no es fiable queda vacío. De la cuenta solo se conservan los últimos 4 dígitos, nunca el número.
/// </summary>
public sealed record StatementDetails
{
    public const int MaxInstitutionNameLength = 120;
    public const int MaxAccountTypeLength = 32;
    public const int AccountDigitsKept = 4;

    public static readonly IReadOnlyList<string> AccountTypes = ["checking", "savings", "credit_card", "loan", "other"];

    private StatementDetails() { }

    public string? InstitutionName { get; private init; }
    public string? AccountLast4 { get; private init; }
    public string? AccountType { get; private init; }
    public DateOnly? StatementStart { get; private init; }
    public DateOnly? StatementEnd { get; private init; }

    public static StatementDetails Create(
        string? institutionName,
        string? accountNumber,
        string? accountType,
        DateOnly? statementStart,
        DateOnly? statementEnd
    )
    {
        var start = statementStart is { Year: >= FinancialMovement.MinTransactionYear } ? statementStart : null;
        var end = statementEnd is { Year: >= FinancialMovement.MinTransactionYear } ? statementEnd : null;
        // Un periodo al revés no se corrige adivinando: se descarta.
        if (start > end)
            (start, end) = (null, null);

        var name = string.Join(
            ' ',
            (institutionName ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        );
        var digits = string.Concat((accountNumber ?? "").Where(char.IsAsciiDigit));
        var type = accountType?.Trim().ToLowerInvariant();
        return new StatementDetails
        {
            InstitutionName =
                name.Length == 0 ? null
                : name.Length > MaxInstitutionNameLength ? name[..MaxInstitutionNameLength]
                : name,
            AccountLast4 = digits.Length >= AccountDigitsKept ? digits[^AccountDigitsKept..] : null,
            AccountType = type is not null && AccountTypes.Contains(type) ? type : null,
            StatementStart = start,
            StatementEnd = end,
        };
    }
}
