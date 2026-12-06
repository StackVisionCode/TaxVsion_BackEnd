namespace TaxVision.Auth.Application.Abstractions;

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string password, string hash);

    /// <summary>El hash es de un formato o costo viejo: conviene rehacerlo cuando la contraseña es correcta.</summary>
    bool NeedsRehash(string hash);
}
