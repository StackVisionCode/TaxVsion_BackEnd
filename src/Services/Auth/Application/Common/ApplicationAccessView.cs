namespace TaxVision.Auth.Application.Common;

/// <summary>
/// <c>applicationAccess</c> de la sesión actual (respuesta móvil y <c>/auth/me</c>): la app pinta el aviso de gracia
/// sin esperar a un 403. <see cref="State"/>: <c>Allowed</c>, <c>Grace</c> o <c>NotIncluded</c>.
/// </summary>
public sealed record ApplicationAccessView(
    string Application,
    string State,
    DateTime? GraceEndsAtUtc,
    string? AlternativeApplication
);
