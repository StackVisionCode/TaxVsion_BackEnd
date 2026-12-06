using TaxVision.Auth.Application.Abstractions;

namespace TaxVision.Auth.Application.Users.Login;

/// <summary>Verifica contra un hash de relleno cuando no hay cuenta, para que tarde lo mismo que una real.</summary>
public static class PasswordTiming
{
    private static string? _dummyHash;

    public static void Equalize(IPasswordHasher hasher, string? password)
    {
        var dummy = _dummyHash ??= hasher.Hash(Guid.NewGuid().ToString("N"));
        _ = hasher.Verify(string.IsNullOrEmpty(password) ? "-" : password, dummy);
    }
}
