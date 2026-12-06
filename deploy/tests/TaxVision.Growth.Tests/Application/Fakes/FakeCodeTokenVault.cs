using System.Text;
using BuildingBlocks.Results;
using TaxVision.Codes.Application.Abstractions;

namespace TaxVision.Growth.Tests.Application.Fakes;

/// <summary>Cofre reversible de prueba: guarda el código normalizado en base64 con un prefijo.</summary>
internal sealed class FakeCodeTokenVault : ICodeTokenVault
{
    private const string Prefix = "sealed:";

    public string Protect(string codeToken) =>
        Prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(codeToken.Trim().ToUpperInvariant()));

    public Result<string> Reveal(string protectedToken)
    {
        if (string.IsNullOrWhiteSpace(protectedToken))
            return Result.Failure<string>(new Error("Codes.TokenVault.NotStored", "No code is stored."));

        if (!protectedToken.StartsWith(Prefix, StringComparison.Ordinal))
            return Result.Failure<string>(new Error("Codes.TokenVault.Unreadable", "The stored code is unreadable."));

        return Result.Success(Encoding.UTF8.GetString(Convert.FromBase64String(protectedToken[Prefix.Length..])));
    }
}
