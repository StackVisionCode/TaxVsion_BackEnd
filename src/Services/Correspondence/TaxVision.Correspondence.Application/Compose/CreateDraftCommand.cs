namespace TaxVision.Correspondence.Application.Compose;

/// <summary>
/// Fase 11 — <c>POST /correspondence/drafts</c>: correspondencia nueva desde cero (a diferencia
/// de <see cref="StartReplyCommand"/>, que arranca desde un <see cref="Domain.Inbox.IncomingEmail"/>
/// existente).
/// </summary>
/// <param name="CustomerId">Cliente en cuya ficha se archiva el correo. Null = correo a alguien que no es cliente.</param>
/// <param name="VisibleAccountIds">
/// Buzones que el caller puede usar para redactar. <c>null</c> = todos los de la oficina. Ver
/// <see cref="SendingAccountGuard"/>.
/// </param>
/// <param name="RestrictToUserId">
/// CN-03: <c>null</c> = ve todos los clientes (<c>customers.view_all</c>); si no, el cliente tiene que estar
/// asignado a este usuario.
/// </param>
public sealed record CreateDraftCommand(
    Guid TenantId,
    Guid? CustomerId,
    Guid AccountId,
    Guid ActorId,
    IReadOnlyCollection<Guid>? VisibleAccountIds = null,
    Guid? RestrictToUserId = null
);
