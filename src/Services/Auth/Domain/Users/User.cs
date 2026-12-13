using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using BuildingBlocks.TimeZones;
using TaxVision.Auth.Domain.Common;
using TaxVision.Auth.Domain.Credentials;
using TaxVision.Auth.Domain.Users.Events;

namespace TaxVision.Auth.Domain.Users;

public sealed partial class User : AggregateRoot
{
    private readonly List<string> _roles = [];

    private User() { }

    public string Name { get; private set; } = default!;
    public string LastName { get; private set; } = default!;
    public EmailAddress Email { get; private set; } = default!;
    public string PasswordHash { get; private set; } = default!;
    public UserActorType ActorType { get; private set; }

    /// <summary>Staff o Portal: el email es único por oficina dentro de cada tipo de cuenta.</summary>
    public UserAccountKind AccountKind => UserAccountKinds.Of(ActorType);
    public Guid? CustomerId { get; private set; }
    public bool IsActive { get; private set; }
    public DateTime? SlotPriorityAt { get; private set; }
    public bool IsOwner => ActorType == UserActorType.TenantAdmin && SlotPriorityAt == DateTime.MinValue;

    /// <summary>Estado del ciclo de vida. IsActive sigue siendo la compuerta de runtime; esto solo
    /// añade la distinción terminal Offboarded (retirado, no reversible). Invariante: Offboarded ⇒ !IsActive.</summary>
    public UserStatus Status { get; private set; }

    /// <summary>Cuándo se retiró (offboard) al usuario del tenant. Null salvo estado Offboarded.</summary>
    public DateTime? RemovedAtUtc { get; private set; }
    public IReadOnlyCollection<string> Roles => _roles.AsReadOnly();

    // Perfil y credenciales
    public string? TimeZoneId { get; private set; }

    /// <summary>Idioma de los avisos ("en" o "es"); null = sin preferencia.</summary>
    public string? Language { get; private set; }
    public string? PhoneNumber { get; private set; }
    public bool EmailVerified { get; private set; }
    public bool PhoneVerified { get; private set; }
    public DateTime? PasswordChangedAtUtc { get; private set; }

    /// <summary>Último cambio del correo de login pedido por la oficina y confirmado (D-08: pausa el reset administrativo).</summary>
    public DateTime? EmailChangedByOfficeAtUtc { get; private set; }

    // Estado de la credencial puesto por la oficina (03 §4.3, §16); la nota nunca va a la auditoría.
    public CredentialStatus CredentialStatus { get; private set; }
    public CredentialAdministrationReasonCode? CredentialStateReasonCode { get; private set; }
    public string? CredentialStateReasonNote { get; private set; }
    public DateTime? CredentialStateChangedAtUtc { get; private set; }

    [UserReference(
        UserReferenceKind.Provenance,
        Note = "Quién de la oficina puso el estado de la credencial: historia."
    )]
    public Guid? CredentialStateChangedByUserId { get; private set; }

    public CredentialState CredentialState =>
        new(
            CredentialStatus,
            CredentialStateReasonCode is { } code
                ? new CredentialAdministrationReason(code, CredentialStateReasonNote)
                : null,
            CredentialStateChangedAtUtc,
            CredentialStateChangedByUserId
        );

    // Foto de perfil (solo staff): la confirmada y la que espera el antivirus de CloudStorage.
    public Guid? AvatarFileId { get; private set; }
    public Guid? PendingAvatarFileId { get; private set; }
    public DateTime? PendingAvatarRequestedAtUtc { get; private set; }

    // Moderación de contenido (T-20) de la última foto subida: en revisión o bloqueada.
    public Guid? AvatarModerationFileId { get; private set; }
    public AvatarModerationState? AvatarModerationState { get; private set; }

    /// <summary>Pasado este tiempo sin resultado del antivirus, la foto pendiente se da por fallida.</summary>
    public static readonly TimeSpan AvatarPendingTimeout = TimeSpan.FromMinutes(10);

    // MFA
    public bool MfaEnabled { get; private set; }

    // Protección contra fuerza bruta
    public int FailedLoginCount { get; private set; }
    public DateTime? LockoutEndUtc { get; private set; }

    // Invalidación de permisos en JWT emitidos
    public int PermissionsVersion { get; private set; }

    /// <summary>Fase 3 del plan de notificaciones dinámicas — se llena cuando el job de
    /// auto-reparación (<c>PermissionsBackfillService</c>) re-publica <c>UserRolesChangedIntegrationEvent</c>
    /// para este usuario. Null = todavía no se reparó (o nunca tuvo un cambio de rol,
    /// ver <see cref="PermissionsVersion"/>). Mismo patrón que <c>TenantDomainBackfillService</c>: la
    /// condición de "qué falta" se recalcula con esta columna, sin flag global separado.</summary>
    public DateTime? PermissionsBackfilledAt { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? DeactivatedAtUtc { get; private set; }

    /// <summary>Motivo de la última desactivación. Null en las filas anteriores a CUS-10 (se tratan como de la oficina).</summary>
    public UserDeactivationReason? DeactivationReason { get; private set; }

    /// <summary>Fecha del último archivado o restauración del cliente aplicado: descarta los avisos viejos.</summary>
    public DateTime? CustomerStatusChangedAtUtc { get; private set; }

    /// <summary>PayFlow (Fase 16) — presente solo para el TenantAdmin creado por la Saga de
    /// onboarding (<c>CreateTenantOwnerFromOnboardingCommand</c>). Único índice filtrado: protege
    /// contra que un reintento del mismo comando cree un segundo TenantAdmin.</summary>
    public Guid? OnboardingId { get; private set; }

    /// <summary>Token de concurrencia: dos ediciones del mismo usuario no se pisan en silencio.</summary>
    public byte[] RowVersion { get; private set; } = [];

    public static Result<User> Register(
        Guid tenantId,
        string name,
        string lastName,
        string email,
        string passwordHash,
        UserActorType actorType,
        Guid? customerId = null,
        Guid? onboardingId = null
    )
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<User>(new Error("User.Tenant", "Tenant is required."));

        if (string.IsNullOrWhiteSpace(name))
            return Result.Failure<User>(new Error("User.Name", "Name is required."));

        if (string.IsNullOrWhiteSpace(lastName))
            return Result.Failure<User>(new Error("User.LastName", "Last name is required."));

        var address = EmailAddress.Create(email);
        if (address.IsFailure)
            return Result.Failure<User>(new Error("User.Email", "Email is invalid."));

        if (string.IsNullOrWhiteSpace(passwordHash))
            return Result.Failure<User>(new Error("User.Password", "Password hash is required."));

        var isPlatformTenant = tenantId == PlatformTenant.Id;
        if (actorType == UserActorType.PlatformAdmin && !isPlatformTenant)
        {
            return Result.Failure<User>(
                new Error("User.PlatformScope", "Platform administrators must belong to the reserved platform tenant.")
            );
        }

        if (actorType != UserActorType.PlatformAdmin && isPlatformTenant)
        {
            return Result.Failure<User>(
                new Error(
                    "User.PlatformScope",
                    "Only platform administrators can belong to the reserved platform tenant."
                )
            );
        }

        if (actorType == UserActorType.CustomerPortal && (!customerId.HasValue || customerId.Value == Guid.Empty))
        {
            return Result.Failure<User>(
                new Error("User.Customer", "CustomerId is required for customer portal users.")
            );
        }

        if (actorType != UserActorType.CustomerPortal && customerId.HasValue)
        {
            return Result.Failure<User>(
                new Error("User.Customer", "CustomerId is only valid for customer portal users.")
            );
        }

        var nowUtc = DateTime.UtcNow;
        var user = new User
        {
            Id = Guid.NewGuid(),
            Name = name.Trim(),
            LastName = lastName.Trim(),
            Email = address.Value,
            PasswordHash = passwordHash,
            ActorType = actorType,
            CustomerId = customerId,
            IsActive = true,
            SlotPriorityAt = ResolveInitialSlotPriority(actorType, onboardingId, nowUtc),
            CreatedAtUtc = nowUtc,
            OnboardingId = onboardingId,
        };

        user.SetTenant(tenantId);
        user._roles.Add(UserActorRoles.For(actorType));
        return Result.Success(user);
    }

    public bool IsLockedOut(DateTime utcNow) => LockoutEndUtc is { } end && end > utcNow;

    /// <summary>Hay fallos o bloqueo por limpiar: un login correcto va a escribir la fila.</summary>
    public bool HasLoginFailures => FailedLoginCount > 0 || LockoutEndUtc is not null;

    public void RegisterFailedLogin(DateTime utcNow, int maxAttempts, TimeSpan lockoutDuration)
    {
        FailedLoginCount++;
        if (FailedLoginCount >= maxAttempts)
        {
            LockoutEndUtc = utcNow.Add(lockoutDuration);
            FailedLoginCount = 0;
        }
    }

    /// <summary>Misma contraseña con un hash más fuerte: no cuenta como cambio ni toca el estado de la credencial.</summary>
    public void UpgradePasswordHash(string strongerHash) => PasswordHash = strongerHash;

    public void RegisterSuccessfulLogin()
    {
        FailedLoginCount = 0;
        LockoutEndUtc = null;
    }

    /// <summary>Cambio autenticado: limpia <c>ChangeRequired</c>; con <c>ResetRequired</c> solo sirve un link (I-3).</summary>
    public Result ChangePassword(string newPasswordHash, DateTime utcNow)
    {
        if (CredentialStatus == CredentialStatus.ResetRequired)
            return Result.Failure(CredentialAdministrationErrors.CredentialResetRequired);

        return SetPassword(newPasswordHash, utcNow);
    }

    /// <summary>Reset por link (cualquier origen): limpia cualquier estado de la credencial.</summary>
    public Result CompletePasswordReset(string newPasswordHash, DateTime utcNow) =>
        SetPassword(newPasswordHash, utcNow);

    private Result SetPassword(string newPasswordHash, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(newPasswordHash))
            return Result.Failure(new Error("User.Password", "Password hash is required."));

        PasswordHash = newPasswordHash;
        PasswordChangedAtUtc = utcNow;
        ClearCredentialState();
        return Result.Success();
    }

    /// <summary>I-2: con <c>ResetRequired</c> la contraseña no sirve para entrar ni para reautenticarse.</summary>
    public Result EnsurePasswordSignInAllowed() =>
        CredentialStatus == CredentialStatus.ResetRequired
            ? Result.Failure(CredentialAdministrationErrors.CredentialResetRequired)
            : Result.Success();

    /// <summary>Cambio obligatorio en el próximo login (03 §4.6). No acepta sospecha de compromiso: para eso, asegurar.</summary>
    public Result<CredentialTransition> RequirePasswordChange(
        CredentialAdministrationReason reason,
        Guid byUserId,
        DateTime utcNow
    )
    {
        if (!IsActive || Status != UserStatus.Active)
            return Result.Failure<CredentialTransition>(CredentialAdministrationErrors.TargetInactive);
        if (reason.Code == CredentialAdministrationReasonCode.SuspectedCompromise)
            return Result.Failure<CredentialTransition>(CredentialAdministrationErrors.InvalidReason);

        switch (CredentialStatus)
        {
            case CredentialStatus.ChangeRequired:
                return Result.Success(CredentialTransition.AlreadyInState);
            case CredentialStatus.ResetRequired:
                return Result.Failure<CredentialTransition>(CredentialAdministrationErrors.InvalidTransition);
        }

        SetCredentialState(CredentialStatus.ChangeRequired, reason, byUserId, utcNow);
        return Result.Success(CredentialTransition.Changed);
    }

    /// <summary>
    /// Cuenta asegurada (03 §4.6): la contraseña deja de servir. Solo con sospecha u <c>Other</c>. Repetido sobre una
    /// cuenta ya asegurada es idempotente; el motivo nuevo reemplaza al guardado (reenvío del link seguro).
    /// </summary>
    public Result<CredentialTransition> MarkResetRequired(
        CredentialAdministrationReason reason,
        Guid byUserId,
        DateTime utcNow
    )
    {
        var allowed = CanMarkResetRequired(reason);
        if (allowed.IsFailure)
            return Result.Failure<CredentialTransition>(allowed.Error);

        if (CredentialStatus == CredentialStatus.ResetRequired)
        {
            CredentialStateReasonCode = reason.Code;
            CredentialStateReasonNote = reason.Note;
            return Result.Success(CredentialTransition.AlreadyInState);
        }

        SetCredentialState(CredentialStatus.ResetRequired, reason, byUserId, utcNow);
        return Result.Success(CredentialTransition.Changed);
    }

    /// <summary>Lo que <see cref="MarkResetRequired"/> exige, sin cambiar nada: el handler lo consulta antes de emitir el link.</summary>
    public Result CanMarkResetRequired(CredentialAdministrationReason reason)
    {
        if (!IsActive || Status != UserStatus.Active)
            return Result.Failure(CredentialAdministrationErrors.TargetInactive);
        return
            reason.Code
                is CredentialAdministrationReasonCode.SuspectedCompromise
                    or CredentialAdministrationReasonCode.Other
            ? Result.Success()
            : Result.Failure(CredentialAdministrationErrors.InvalidReason);
    }

    private void SetCredentialState(
        CredentialStatus status,
        CredentialAdministrationReason reason,
        Guid byUserId,
        DateTime utcNow
    )
    {
        CredentialStatus = status;
        CredentialStateReasonCode = reason.Code;
        CredentialStateReasonNote = reason.Note;
        CredentialStateChangedAtUtc = utcNow;
        CredentialStateChangedByUserId = byUserId;
    }

    private void ClearCredentialState()
    {
        CredentialStatus = CredentialStatus.Active;
        CredentialStateReasonCode = null;
        CredentialStateReasonNote = null;
        CredentialStateChangedAtUtc = null;
        CredentialStateChangedByUserId = null;
    }

    public Result UpdateProfile(string name, string lastName)
    {
        if (string.IsNullOrWhiteSpace(name))
            return Result.Failure(new Error("User.Name", "Name is required."));

        if (string.IsNullOrWhiteSpace(lastName))
            return Result.Failure(new Error("User.LastName", "Last name is required."));

        Name = name.Trim();
        LastName = lastName.Trim();
        return Result.Success();
    }

    public Result SetTimeZone(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId))
        {
            TimeZoneId = null;
            return Result.Success();
        }

        if (!IanaTimeZone.TryNormalize(timeZoneId, out var normalized))
        {
            return Result.Failure(new Error("User.TimeZone", "Time zone must be a valid IANA identifier."));
        }

        TimeZoneId = normalized;
        return Result.Success();
    }

    /// <summary>Idiomas admitidos para los avisos (D-N39).</summary>
    public static readonly IReadOnlyList<string> SupportedLanguages = ["en", "es"];

    /// <summary>Null quita la preferencia; cualquier otro valor fuera de la lista se rechaza.</summary>
    public Result SetLanguage(string? language)
    {
        if (language is null)
        {
            Language = null;
            return Result.Success();
        }

        var normalized = language.Trim().ToLowerInvariant();
        if (!SupportedLanguages.Contains(normalized))
            return Result.Failure(new Error("User.Language", "Language must be 'en' or 'es'."));

        Language = normalized;
        return Result.Success();
    }

    public void MarkEmailChangedByOffice(DateTime utcNow) => EmailChangedByOfficeAtUtc = utcNow;

    public Result ChangeEmail(string newEmail)
    {
        var address = EmailAddress.Create(newEmail);
        if (address.IsFailure)
            return Result.Failure(new Error("User.Email", "Email is invalid."));

        Email = address.Value;
        EmailVerified = true;
        return Result.Success();
    }

    public void SetPhoneNumber(string phoneNumber)
    {
        PhoneNumber = phoneNumber.Trim();
        PhoneVerified = true;
    }

    /// <summary>
    /// Teléfono de contacto puesto por el propio usuario, sin OTP: vacío lo quita. No se marca verificado;
    /// la MFA por SMS usa su propio destino confirmado (MfaMethod), no este campo.
    /// </summary>
    public Result UpdatePhoneNumber(string? phoneNumber)
    {
        if (string.IsNullOrWhiteSpace(phoneNumber))
        {
            PhoneNumber = null;
            PhoneVerified = false;
            return Result.Success();
        }

        var phone = Common.PhoneNumber.Create(phoneNumber);
        if (phone.IsFailure)
            return Result.Failure(phone.Error);

        PhoneNumber = phone.Value.Value;
        PhoneVerified = false;
        return Result.Success();
    }

    /// <summary>
    /// Deja la foto nueva pendiente del antivirus. Reemplaza a otra pendiente (la última subida gana);
    /// la confirmada sigue visible hasta que llegue el resultado.
    /// </summary>
    public Result BeginAvatarChange(Guid fileId, DateTime nowUtc)
    {
        if (fileId == Guid.Empty)
            return Result.Failure(new Error("User.AvatarFile", "Avatar file is required."));

        if (ActorType == UserActorType.CustomerPortal)
            return Result.Failure(
                new Error("User.AvatarNotAllowed", "Portal clients manage their photo from their client profile.")
            );

        PendingAvatarFileId = fileId;
        PendingAvatarRequestedAtUtc = nowUtc;
        ClearAvatarModeration();
        return Result.Success();
    }

    /// <summary>Hay una foto pendiente y todavía no venció (en revisión de contenido no vence).</summary>
    public bool HasLivePendingAvatar(DateTime nowUtc) =>
        IsPendingAvatarUnderReview
        || (
            PendingAvatarFileId.HasValue
            && PendingAvatarRequestedAtUtc is { } requestedAt
            && nowUtc - requestedAt <= AvatarPendingTimeout
        );

    public bool IsPendingAvatarUnderReview =>
        PendingAvatarFileId is { } pending
        && AvatarModerationFileId == pending
        && AvatarModerationState == Users.AvatarModerationState.UnderReview;

    /// <summary>La moderación dejó la pendiente en revisión humana; true si era esa foto.</summary>
    public bool HoldPendingAvatarForReview(Guid fileId)
    {
        if (PendingAvatarFileId != fileId)
            return false;
        AvatarModerationFileId = fileId;
        AvatarModerationState = Users.AvatarModerationState.UnderReview;
        return true;
    }

    /// <summary>La foto pendiente viola la política de contenido: se descarta y queda constancia.</summary>
    public bool RejectPendingAvatarForPolicy(Guid fileId)
    {
        if (!DiscardPendingAvatar(fileId))
            return false;
        AvatarModerationFileId = fileId;
        AvatarModerationState = Users.AvatarModerationState.Blocked;
        return true;
    }

    /// <summary>
    /// Confirma la pendiente si es esa foto. Devuelve la foto anterior (para borrarla), o null si no
    /// había o si el evento no corresponde a la pendiente (viejo o repetido): en ese caso no cambia nada.
    /// </summary>
    public Guid? ConfirmAvatar(Guid fileId)
    {
        if (PendingAvatarFileId != fileId)
            return null;

        var previous = AvatarFileId;
        AvatarFileId = fileId;
        PendingAvatarFileId = null;
        PendingAvatarRequestedAtUtc = null;
        ClearAvatarModeration();
        return previous == fileId ? null : previous;
    }

    /// <summary>Descarta la pendiente solo si es esa foto; true si la descartó.</summary>
    public bool DiscardPendingAvatar(Guid fileId)
    {
        if (PendingAvatarFileId != fileId)
            return false;

        PendingAvatarFileId = null;
        PendingAvatarRequestedAtUtc = null;
        return true;
    }

    /// <summary>Quita la foto confirmada y la pendiente. Devuelve las que había, para pedir su borrado.</summary>
    public IReadOnlyList<Guid> RemoveAvatar()
    {
        var removed = new List<Guid>(2);
        if (AvatarFileId is { } current)
            removed.Add(current);
        if (PendingAvatarFileId is { } pending && pending != AvatarFileId)
            removed.Add(pending);

        AvatarFileId = null;
        PendingAvatarFileId = null;
        PendingAvatarRequestedAtUtc = null;
        ClearAvatarModeration();
        return removed;
    }

    private void ClearAvatarModeration()
    {
        AvatarModerationFileId = null;
        AvatarModerationState = null;
    }

    public void VerifyEmail() => EmailVerified = true;

    public void EnableMfa() => MfaEnabled = true;

    public void DisableMfa() => MfaEnabled = false;

    public void BumpPermissionsVersion() => PermissionsVersion++;

    public void MarkPermissionsBackfilled(DateTime nowUtc) => PermissionsBackfilledAt = nowUtc;

    /// <summary>Nadie se da de baja a sí mismo. El handler la consulta antes que las reglas del tenant.</summary>
    public Result EnsureCanBeDeactivatedBy(Guid byUserId) =>
        byUserId == Id
            ? Result.Failure(new Error("User.SelfAction", "You cannot deactivate your own account."))
            : Result.Success();

    public Result Deactivate(Guid byUserId, DateTime utcNow)
    {
        var allowed = EnsureCanBeDeactivatedBy(byUserId);
        if (allowed.IsFailure)
            return allowed;

        var released = ReleaseSlotPriority();
        if (released.IsFailure)
            return released;

        MarkDeactivated(utcNow, UserDeactivationReason.Admin);
        return Result.Success();
    }

    /// <summary>Compensación del onboarding cancelado: apaga también al dueño; su oficina no llegó a existir.</summary>
    public void DeactivateForCancelledOnboarding(DateTime utcNow) =>
        MarkDeactivated(utcNow, UserDeactivationReason.OnboardingCancelled);

    /// <summary>D-POR-1: el cliente archivado pierde el portal. Idempotente; un aviso más viejo que el último aplicado
    /// no cambia nada, y una cuenta ya desactivada conserva su motivo.</summary>
    public Result ApplyCustomerArchived(DateTime archivedAtUtc, DateTime utcNow)
    {
        if (ActorType != UserActorType.CustomerPortal)
            return Result.Failure(NotPortal);
        if (IsStaleCustomerStatus(archivedAtUtc))
            return Result.Success();

        CustomerStatusChangedAtUtc = archivedAtUtc;
        if (IsActive)
            MarkDeactivated(utcNow, UserDeactivationReason.CustomerArchived);
        return Result.Success();
    }

    /// <summary>D-POR-1: restaurar el cliente devuelve el portal solo si lo cortó el archivado.</summary>
    public Result ApplyCustomerRestored(DateTime restoredAtUtc, DateTime utcNow)
    {
        if (ActorType != UserActorType.CustomerPortal)
            return Result.Failure(NotPortal);
        if (IsStaleCustomerStatus(restoredAtUtc))
            return Result.Success();

        CustomerStatusChangedAtUtc = restoredAtUtc;
        if (IsActive || DeactivationReason != UserDeactivationReason.CustomerArchived)
            return Result.Success();
        return Reactivate(utcNow);
    }

    /// <summary>Hash que ninguna contraseña cumple: la cuenta borrada no vuelve a entrar.</summary>
    public const string ErasedPasswordHash = "erased";

    /// <summary>
    /// PB-07: se borró el cliente. La cuenta de portal queda sin nombre, correo, teléfono ni MFA, retirada (terminal) y
    /// sin contraseña válida. Devuelve false si ya estaba borrada (idempotente).
    /// </summary>
    public Result<bool> EraseForDeletedCustomer(DateTime utcNow)
    {
        if (ActorType != UserActorType.CustomerPortal)
            return Result.Failure<bool>(NotPortal);
        if (DeactivationReason == UserDeactivationReason.CustomerErased && Status == UserStatus.Offboarded)
            return Result.Success(false);

        Name = "Deleted";
        LastName = "client";
        // Único por cuenta: el índice de correo del portal es único por oficina.
        Email = EmailAddress.FromTrusted($"erased-{Id:N}@erased.invalid");
        PasswordHash = ErasedPasswordHash;
        EmailVerified = false;
        PhoneNumber = null;
        PhoneVerified = false;
        MfaEnabled = false;
        CredentialStateReasonNote = null;
        AvatarFileId = null;
        PendingAvatarFileId = null;
        PendingAvatarRequestedAtUtc = null;
        AvatarModerationFileId = null;
        AvatarModerationState = null;
        FailedLoginCount = 0;
        LockoutEndUtc = null;

        IsActive = false;
        Status = UserStatus.Offboarded;
        DeactivatedAtUtc ??= utcNow;
        RemovedAtUtc ??= utcNow;
        DeactivationReason = UserDeactivationReason.CustomerErased;
        return Result.Success(true);
    }

    private static readonly Error NotPortal = new(
        "User.NotPortal",
        "Only customer portal accounts follow the customer."
    );

    private bool IsStaleCustomerStatus(DateTime occurredAtUtc) =>
        CustomerStatusChangedAtUtc is { } last && occurredAtUtc <= last;

    private void MarkDeactivated(DateTime utcNow, UserDeactivationReason reason)
    {
        IsActive = false;
        DeactivatedAtUtc = utcNow;
        DeactivationReason = reason;
        // No degradar un retiro terminal a "desactivado" (Offboarded ya implica inactivo).
        if (Status != UserStatus.Offboarded)
            Status = UserStatus.Deactivated;
    }

    /// <summary>Offboard es terminal. El handler la consulta antes de gastar un asiento.</summary>
    public Result EnsureCanBeReactivated() =>
        Status == UserStatus.Offboarded
            ? Result.Failure(new Error("User.Offboarded", "This user was offboarded and can't be reactivated."))
            : Result.Success();

    public Result Reactivate(DateTime nowUtc)
    {
        var allowed = EnsureCanBeReactivated();
        if (allowed.IsFailure)
            return allowed;

        IsActive = true;
        AssignSlotPriorityIfMissing(nowUtc);
        DeactivatedAtUtc = null;
        DeactivationReason = null;
        Status = UserStatus.Active;
        return Result.Success();
    }

    /// <summary>Nadie se retira a sí mismo. El handler la consulta antes que las reglas del tenant.</summary>
    public Result EnsureCanBeOffboardedBy(Guid byUserId) =>
        byUserId == Id
            ? Result.Failure(new Error("User.SelfAction", "You cannot remove your own account."))
            : Result.Success();

    /// <summary>Retira al usuario del tenant: estado TERMINAL, no reversible. Idempotente.</summary>
    public Result Offboard(Guid byUserId, DateTime utcNow)
    {
        var allowed = EnsureCanBeOffboardedBy(byUserId);
        if (allowed.IsFailure)
            return allowed;

        if (Status == UserStatus.Offboarded)
            return Result.Success();

        var released = ReleaseSlotPriority();
        if (released.IsFailure)
            return released;

        Status = UserStatus.Offboarded;
        IsActive = false;
        RemovedAtUtc = utcNow;
        DeactivatedAtUtc ??= utcNow;
        return Result.Success();
    }

    public Result AssignSlotPriorityIfMissing(DateTime nowUtc)
    {
        if (ActorType == UserActorType.CustomerPortal)
        {
            SlotPriorityAt = null;
            return Result.Success();
        }

        if (ActorType is not (UserActorType.TenantAdmin or UserActorType.TenantEmployee))
            return Result.Success();

        if (SlotPriorityAt.HasValue)
            return Result.Success();

        SlotPriorityAt = nowUtc;
        AddDomainEvent(new UserSlotPriorityAssigned(TenantId, Id, nowUtc));
        return Result.Success();
    }

    /// <summary>SP-16: nadie cambia los roles ni los permisos del dueño de la oficina.</summary>
    public Result EnsureAccessCanBeChanged() =>
        IsOwner
            ? Result.Failure(
                new Error("User.OwnerProtected", "The account owner's roles and permissions cannot be changed.")
            )
            : Result.Success();

    /// <summary>
    /// El rol de administrador y el tipo de actor van juntos. Aquí se decide qué tipo toca con los roles
    /// nuevos, sin cambiar nada: fuera del equipo de la oficina (portal, plataforma) queda el que hay.
    /// </summary>
    public UserActorType OfficeActorTypeFor(bool isAdministrator) =>
        ActorType is not (UserActorType.TenantAdmin or UserActorType.TenantEmployee) ? ActorType
        : isAdministrator ? UserActorType.TenantAdmin
        : UserActorType.TenantEmployee;

    /// <summary>Da o quita el cargo de administrador de la oficina; nunca al dueño.</summary>
    public Result ChangeOfficeActorType(UserActorType next)
    {
        if (next == ActorType)
            return Result.Success();

        if (OfficeActorTypeFor(next == UserActorType.TenantAdmin) != next)
            return Result.Failure(
                new Error("User.ActorTypeNotStaff", "Only office staff can become or stop being administrators.")
            );

        var allowed = EnsureAccessCanBeChanged();
        if (allowed.IsFailure)
            return allowed;

        ActorType = next;
        _roles.Clear();
        _roles.Add(UserActorRoles.For(ActorType));
        return Result.Success();
    }

    public Result ReleaseSlotPriority()
    {
        if (!SlotPriorityAt.HasValue)
            return Result.Success();

        if (IsOwner)
            return Result.Failure(new Error("User.OwnerSlot", "The account owner cannot be suspended or removed."));

        SlotPriorityAt = null;
        AddDomainEvent(new UserSlotPriorityReleased(TenantId, Id));
        return Result.Success();
    }

    public Result OverrideSlotPriority(DateTime? value, Guid actorAdminId, string reason)
    {
        if (ActorType == UserActorType.CustomerPortal)
            return Result.Failure(new Error("User.PortalSlot", "Portal users do not occupy staff slots."));

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(new Error("User.SlotOverrideReason", "A reason is required."));

        if (actorAdminId == Guid.Empty)
            return Result.Failure(new Error("User.SlotOverrideActor", "The acting administrator is required."));

        if (IsOwner && value != DateTime.MinValue)
            return Result.Failure(new Error("User.OwnerSlot", "The account owner must remain in the first slot."));

        // SP-16: el puesto del dueño no se gana reordenando asientos.
        if (!IsOwner && value == DateTime.MinValue)
            return Result.Failure(new Error("User.OwnerSlot", "Only the account owner holds the first slot."));

        var previous = SlotPriorityAt;
        if (previous == value)
            return Result.Success();

        SlotPriorityAt = value;
        AddDomainEvent(new UserSlotPriorityOverridden(TenantId, Id, previous, value, actorAdminId, reason.Trim()));
        return Result.Success();
    }

    /// <summary>
    /// Repara una cuenta que quedó como PlatformAdmin dentro de una oficina: un estado que
    /// <see cref="Register"/> nunca permite (solo aparece si se cambió a mano en la base). Vuelve a
    /// TenantAdmin; si nació por onboarding, como dueña (primer asiento). Solo cubre ese caso: no es
    /// un cambio de tipo de actor general.
    /// </summary>
    public Result RestoreAsTenantAdmin(Guid restoredByUserId, DateTime nowUtc)
    {
        if (ActorType != UserActorType.PlatformAdmin || TenantId == PlatformTenant.Id)
            return Result.Failure(
                new Error(
                    "User.NotMisplacedPlatformAdmin",
                    "Only a platform administrator outside the platform tenant can be restored as tenant administrator."
                )
            );

        if (restoredByUserId == Guid.Empty)
            return Result.Failure(new Error("User.SlotOverrideActor", "The acting administrator is required."));

        ActorType = UserActorType.TenantAdmin;
        _roles.Clear();
        _roles.Add(UserActorRoles.For(ActorType));

        // El evento de override dispara el recálculo de asientos del tenant.
        var previous = SlotPriorityAt;
        SlotPriorityAt = OnboardingId.HasValue ? DateTime.MinValue : nowUtc;
        AddDomainEvent(
            new UserSlotPriorityOverridden(
                TenantId,
                Id,
                previous,
                SlotPriorityAt,
                restoredByUserId,
                "Restored as tenant administrator"
            )
        );
        return Result.Success();
    }

    private static DateTime? ResolveInitialSlotPriority(UserActorType actorType, Guid? onboardingId, DateTime nowUtc) =>
        actorType switch
        {
            UserActorType.CustomerPortal or UserActorType.PlatformAdmin => null,
            UserActorType.TenantAdmin when onboardingId.HasValue => DateTime.MinValue,
            UserActorType.TenantAdmin or UserActorType.TenantEmployee => nowUtc,
            _ => null,
        };
}
