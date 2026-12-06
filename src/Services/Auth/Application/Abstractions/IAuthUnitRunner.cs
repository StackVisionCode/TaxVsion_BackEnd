using Wolverine;

namespace TaxVision.Auth.Application.Abstractions;

/// <summary>
/// Una unidad con scope, transacción y outbox propios (<c>TransactionalJobUnit</c>), aparte de la transacción de la
/// petición: lo que confirma una unidad no depende de las demás. Para un comando HTTP que cambia muchos agregados uno
/// por uno.
/// </summary>
public interface IAuthUnitRunner
{
    /// <param name="tenantId">Tenant que ve la unidad.</param>
    /// <param name="work">Recibe los servicios de la unidad (mismo DbContext) y el bus de su outbox; devuelve
    /// <c>false</c> si no había nada que hacer (no se guarda).</param>
    Task<AuthUnitOutcome> RunAsync(
        Guid tenantId,
        Func<IServiceProvider, IMessageBus, CancellationToken, Task<bool>> work,
        CancellationToken ct
    );
}

/// <summary>Un conflicto de concurrencia cuenta como fallo: no quedó nada.</summary>
public enum AuthUnitOutcome
{
    Committed,
    Skipped,
    Failed,
}
