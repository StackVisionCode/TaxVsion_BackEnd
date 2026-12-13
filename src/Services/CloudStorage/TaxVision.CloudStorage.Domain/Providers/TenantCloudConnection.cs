using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using BuildingBlocks.Security;

namespace TaxVision.CloudStorage.Domain.Providers;

/// <summary>Conexión OAuth de almacenamiento asociada exclusivamente a un tenant.</summary>
public sealed class TenantCloudConnection : TenantEntity
{
    private TenantCloudConnection() { }

    public const int ReviewReasonMaxLength = 64;

    public string Provider { get; private set; } = "google-drive";
    public string AccountEmail { get; private set; } = string.Empty;
    public string ProtectedRefreshToken { get; private set; } = string.Empty;
    public DateTime ConnectedAtUtc { get; private set; }

    /// <summary>Quién autorizó la conexión (null en las anteriores a guardarlo). Solo informativo: la conexión es de la oficina.</summary>
    [UserReference(
        UserReferenceKind.Credential,
        HandledBy = "CloudConnectionsUserOffboardedConsumer",
        Note = "No se revoca: se marca para revisión y se avisa."
    )]
    public Guid? ConnectedByUserId { get; private set; }

    /// <summary>Desde cuándo la oficina debe revisarla (p. ej. la conectó alguien que ya no está). Reconectar crea otra fila y la limpia.</summary>
    public DateTime? ReviewRequiredAtUtc { get; private set; }

    /// <summary>Motivo de la revisión; ver <see cref="CloudConnectionReviewReasons"/>.</summary>
    public string? ReviewReason { get; private set; }

    public bool NeedsReview => ReviewRequiredAtUtc is not null;

    /// <summary>Gracia entre perder el derecho y revocar (COM-006).</summary>
    public static readonly TimeSpan GracePeriod = TimeSpan.FromDays(30);

    /// <summary>Antelación del aviso previo a la revocación.</summary>
    public static readonly TimeSpan GraceWarningLead = TimeSpan.FromDays(7);

    public CloudConnectionState State { get; private set; } = CloudConnectionState.Active;
    public CloudConnectionStateReason? StateReason { get; private set; }
    public DateTime? SuspendedAtUtc { get; private set; }
    public DateTime? GraceEndsAtUtc { get; private set; }
    public DateTime? GraceWarningSentAtUtc { get; private set; }
    public DateTime? RevokedAtUtc { get; private set; }

    /// <summary>Falta avisar a los administradores (el rechazo se detecta en una copia, sin bus; lo avisa el barrido).</summary>
    public bool AdminNoticePending { get; private set; }

    /// <summary>Solo una conexión Active copia, respalda y refresca su token.</summary>
    public bool IsActive => State == CloudConnectionState.Active;

    /// <summary>Guarda todavía un token cifrado (Active, Suspended o Paused).</summary>
    public bool HoldsToken =>
        State is CloudConnectionState.Active or CloudConnectionState.Suspended or CloudConnectionState.Paused;

    // Una conexión Suspended no refresca: su token queda intacto hasta reactivarla o revocarla.
    public void UpdateProtectedRefreshToken(string protectedRefreshToken)
    {
        if (IsActive)
            ProtectedRefreshToken = protectedRefreshToken;
    }

    /// <summary>La oficina perdió el derecho: deja de copiar, conserva el token y abre la gracia.</summary>
    public Result<CloudConnectionAuditEntry> Suspend(CloudConnectionStateReason reason, string actor, DateTime nowUtc)
    {
        if (
            reason
            is not (CloudConnectionStateReason.EntitlementLost or CloudConnectionStateReason.SubscriptionSuspended)
        )
            return Result.Failure<CloudConnectionAuditEntry>(CloudConnectionErrors.InvalidReason(reason));
        if (State != CloudConnectionState.Active)
            return Invalid(CloudConnectionState.Suspended);
        SuspendedAtUtc = Utc(nowUtc);
        GraceEndsAtUtc = SuspendedAtUtc + GracePeriod;
        GraceWarningSentAtUtc = null;
        return MoveTo(CloudConnectionState.Suspended, reason, reason, actor, nowUtc);
    }

    /// <summary>Recuperó el derecho dentro de la gracia: vuelve a Active sin repetir OAuth.</summary>
    public Result<CloudConnectionAuditEntry> Reactivate(string actor, DateTime nowUtc)
    {
        if (State != CloudConnectionState.Suspended)
            return Invalid(CloudConnectionState.Active);
        if (IsGraceOver(nowUtc))
            return Result.Failure<CloudConnectionAuditEntry>(CloudConnectionErrors.GraceExpired);
        SuspendedAtUtc = null;
        GraceEndsAtUtc = null;
        GraceWarningSentAtUtc = null;
        return MoveTo(CloudConnectionState.Active, null, CloudConnectionStateReason.EntitlementRestored, actor, nowUtc);
    }

    /// <summary>Fin de la gracia (desde Suspended) o token rechazado (desde Active): borra el token.</summary>
    public Result<CloudConnectionAuditEntry> Revoke(CloudConnectionStateReason reason, string actor, DateTime nowUtc)
    {
        switch (reason)
        {
            case CloudConnectionStateReason.GraceExpired when State != CloudConnectionState.Suspended:
            case CloudConnectionStateReason.ProviderRejected when State != CloudConnectionState.Active:
                return Invalid(CloudConnectionState.Revoked);
            case CloudConnectionStateReason.GraceExpired when !IsGraceOver(nowUtc):
                return Result.Failure<CloudConnectionAuditEntry>(CloudConnectionErrors.GraceNotOver);
            case CloudConnectionStateReason.GraceExpired:
            case CloudConnectionStateReason.ProviderRejected:
                ProtectedRefreshToken = string.Empty;
                RevokedAtUtc = Utc(nowUtc);
                AdminNoticePending = reason == CloudConnectionStateReason.ProviderRejected;
                return MoveTo(CloudConnectionState.Revoked, reason, reason, actor, nowUtc);
            default:
                return Result.Failure<CloudConnectionAuditEntry>(CloudConnectionErrors.InvalidReason(reason));
        }
    }

    /// <summary>La oficina la desconecta: siempre posible mientras no esté ya desconectada; borra el token.</summary>
    public Result<CloudConnectionAuditEntry> Disconnect(string actor, DateTime nowUtc)
    {
        if (State == CloudConnectionState.Disconnected)
            return Invalid(CloudConnectionState.Disconnected);
        ProtectedRefreshToken = string.Empty;
        return MoveTo(
            CloudConnectionState.Disconnected,
            CloudConnectionStateReason.UserRequested,
            CloudConnectionStateReason.UserRequested,
            actor,
            nowUtc
        );
    }

    /// <summary>Se volvió a conectar el mismo proveedor: esta fila se va y la nueva ocupa su lugar.</summary>
    public Result<CloudConnectionAuditEntry> Replace(string actor, DateTime nowUtc)
    {
        if (State == CloudConnectionState.Disconnected)
            return Invalid(CloudConnectionState.Disconnected);
        ProtectedRefreshToken = string.Empty;
        return MoveTo(
            CloudConnectionState.Disconnected,
            CloudConnectionStateReason.Replaced,
            CloudConnectionStateReason.Replaced,
            actor,
            nowUtc
        );
    }

    public bool IsGraceOver(DateTime nowUtc) =>
        State == CloudConnectionState.Suspended && GraceEndsAtUtc is { } ends && ends <= nowUtc;

    /// <summary>Faltan 7 días o menos, todavía no venció y no se avisó.</summary>
    public bool NeedsGraceWarning(DateTime nowUtc) =>
        State == CloudConnectionState.Suspended
        && GraceWarningSentAtUtc is null
        && GraceEndsAtUtc is { } ends
        && ends - GraceWarningLead <= nowUtc
        && !IsGraceOver(nowUtc);

    public void MarkGraceWarningSent(DateTime nowUtc) => GraceWarningSentAtUtc = Utc(nowUtc);

    public void MarkAdminNoticeSent() => AdminNoticePending = false;

    public const int GrantedScopesMaxLength = 512;

    /// <summary>D-93: permisos que se pidieron al conectar. Null = conexión anterior a guardarlos.</summary>
    public string? GrantedScopes { get; private set; }

    /// <summary>App de la plataforma con la que se autorizó: su permiso solo se renueva con ella. Null = de antes de guardarla.</summary>
    public string? ClientId { get; private set; }

    /// <summary>Cuándo se avisó a los administradores que hay que reconectar con menos permisos.</summary>
    public DateTime? ReconnectNoticeSentAtUtc { get; private set; }

    /// <summary>D-93: guarda un permiso más amplio que el de hoy (OneDrive completo). Sigue copiando hasta reconectar.</summary>
    public bool RequiresReconnect => HoldsToken && CloudProviderScopes.IsBroaderThanNeeded(Provider, GrantedScopes);

    public bool NeedsReconnectNotice => RequiresReconnect && ReconnectNoticeSentAtUtc is null;

    /// <summary>Permisos para refrescar: los que se concedieron (pedir otros obliga a consentir de nuevo).</summary>
    public string? RefreshScopes => CloudProviderScopes.ForRefresh(Provider, GrantedScopes);

    public void MarkReconnectNoticeSent(DateTime nowUtc) => ReconnectNoticeSentAtUtc = Utc(nowUtc);

    /// <summary>D-93: quien la conectó dejó la oficina. Deja de copiar, conserva el token y queda para revisión.</summary>
    public Result<CloudConnectionAuditEntry> Pause(string reviewReason, string actor, DateTime nowUtc)
    {
        if (State != CloudConnectionState.Active)
            return Invalid(CloudConnectionState.Paused);
        RequireReview(reviewReason, nowUtc);
        return MoveTo(
            CloudConnectionState.Paused,
            CloudConnectionStateReason.ConnectorLeft,
            CloudConnectionStateReason.ConnectorLeft,
            actor,
            nowUtc
        );
    }

    /// <summary>En pausa y no es la cuenta personal de quien se fue (esa hay que reconectarla).</summary>
    public bool CanResume =>
        State == CloudConnectionState.Paused
        && ReviewReason
            is not (
                CloudConnectionReviewReasons.AccountOfOffboardedUser
                or CloudConnectionReviewReasons.AccountOfDeactivatedUser
            );

    /// <summary>Un administrador la reanuda. La cuenta personal de quien se fue no: hay que reconectar.</summary>
    public Result<CloudConnectionAuditEntry> Resume(string actor, DateTime nowUtc)
    {
        if (State != CloudConnectionState.Paused)
            return Invalid(CloudConnectionState.Active);
        if (!CanResume)
            return Result.Failure<CloudConnectionAuditEntry>(CloudConnectionErrors.PersonalAccountMustReconnect);
        ReviewRequiredAtUtc = null;
        ReviewReason = null;
        return MoveTo(CloudConnectionState.Active, null, CloudConnectionStateReason.ResumedByOffice, actor, nowUtc);
    }

    private Result<CloudConnectionAuditEntry> MoveTo(
        CloudConnectionState to,
        CloudConnectionStateReason? stateReason,
        CloudConnectionStateReason auditReason,
        string actor,
        DateTime nowUtc
    )
    {
        var from = State;
        State = to;
        StateReason = stateReason;
        return Result.Success(CloudConnectionAuditEntry.Record(this, from, auditReason, actor, nowUtc));
    }

    private Result<CloudConnectionAuditEntry> Invalid(CloudConnectionState to) =>
        Result.Failure<CloudConnectionAuditEntry>(CloudConnectionErrors.InvalidTransition(State, to));

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    public static TenantCloudConnection Connect(Guid tenantId, string email, string protectedRefreshToken) =>
        Connect(tenantId, "google-drive", email, protectedRefreshToken);

    public static TenantCloudConnection Connect(
        Guid tenantId,
        string provider,
        string email,
        string protectedRefreshToken,
        Guid? connectedByUserId = null,
        string? grantedScopes = null,
        string? clientId = null
    )
    {
        var connection = new TenantCloudConnection
        {
            // A tenant can connect more than one cloud provider. The tenant/provider
            // pair is enforced by the unique index; each connection needs its own PK.
            Id = Guid.NewGuid(),
            Provider = provider,
            AccountEmail = email,
            ProtectedRefreshToken = protectedRefreshToken,
            ConnectedAtUtc = DateTime.UtcNow,
            ConnectedByUserId = connectedByUserId is { } userId && userId != Guid.Empty ? userId : null,
            GrantedScopes = grantedScopes is { Length: > 0 and <= GrantedScopesMaxLength } ? grantedScopes : null,
            ClientId = clientId,
        };
        connection.SetTenant(tenantId);
        return connection;
    }

    /// <summary>
    /// Por qué esta conexión queda ligada a una persona que se retira: la cuenta es la suya (mismo email,
    /// sin distinguir mayúsculas) o fue quien la autorizó. Null = no está ligada.
    /// </summary>
    public string? LinkedReasonFor(Guid userId, string? email, bool deactivated = false)
    {
        if (
            !string.IsNullOrWhiteSpace(email)
            && string.Equals(AccountEmail, email.Trim(), StringComparison.OrdinalIgnoreCase)
        )
            return deactivated
                ? CloudConnectionReviewReasons.AccountOfDeactivatedUser
                : CloudConnectionReviewReasons.AccountOfOffboardedUser;
        if (userId == Guid.Empty || ConnectedByUserId != userId)
            return null;
        return deactivated
            ? CloudConnectionReviewReasons.ConnectedByDeactivatedUser
            : CloudConnectionReviewReasons.ConnectedByOffboardedUser;
    }

    /// <summary>Marca la conexión para revisión. Idempotente: si ya estaba marcada no cambia nada y devuelve false.</summary>
    public bool RequireReview(string reason, DateTime nowUtc)
    {
        if (ReviewRequiredAtUtc is not null)
            return false;
        ReviewRequiredAtUtc = nowUtc;
        ReviewReason = reason.Length > ReviewReasonMaxLength ? reason[..ReviewReasonMaxLength] : reason;
        return true;
    }
}

/// <summary>Motivos de <see cref="TenantCloudConnection.ReviewReason"/>.</summary>
public static class CloudConnectionReviewReasons
{
    /// <summary>La cuenta conectada es la de un empleado retirado (mismo email).</summary>
    public const string AccountOfOffboardedUser = "AccountOfOffboardedUser";

    /// <summary>La autorizó un empleado retirado con una cuenta distinta a la suya.</summary>
    public const string ConnectedByOffboardedUser = "ConnectedByOffboardedUser";

    /// <summary>La cuenta conectada es la de un usuario desactivado (mismo email).</summary>
    public const string AccountOfDeactivatedUser = "AccountOfDeactivatedUser";

    /// <summary>La autorizó un usuario hoy desactivado.</summary>
    public const string ConnectedByDeactivatedUser = "ConnectedByDeactivatedUser";

    /// <summary>D-93: la conexión tiene más permisos de los que TaxOffix necesita hoy; hay que reconectar.</summary>
    public const string BroaderPermissions = "BroaderPermissions";
}

/// <summary>Nonce OAuth de un solo uso; tenant/usuario nunca se aceptan desde el callback.</summary>
public sealed class CloudProviderOAuthState : TenantEntity
{
    private CloudProviderOAuthState() { }

    public const int ReturnOriginMaxLength = 255;
    public const int CodeVerifierMaxLength = 128;

    [UserReference(
        UserReferenceKind.Credential,
        HandledBy = "CloudConnectionsUserOffboardedConsumer",
        Note = "Los intentos de conexión pendientes se descartan."
    )]
    public Guid InitiatedByUserId { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }

    /// <summary>Proveedor que lo emitió: un state de Drive no sirve para completar Dropbox.</summary>
    public string Provider { get; private set; } = string.Empty;

    /// <summary>Origen del CRM que inició (subdominio del tenant). Se valida al volver, nunca se usa crudo.</summary>
    public string? ReturnOrigin { get; private set; }

    /// <summary>CN-10: verificador PKCE. Null en un intento iniciado antes de tenerlo.</summary>
    public string? CodeVerifier { get; private set; }

    /// <summary>App con la que se abrió el consentimiento: el código solo lo puede canjear ella.</summary>
    public string? ClientId { get; private set; }

    // El Id viaja como `state` en la URL del proveedor: aleatorio, nunca el TenantId (predecible y
    // único por tenant, que además bloqueaba un segundo intento mientras el primero no venciera).
    public static CloudProviderOAuthState Create(
        Guid tenantId,
        Guid userId,
        string provider,
        string? returnOrigin,
        string? clientId = null
    )
    {
        var state = new CloudProviderOAuthState
        {
            Id = Guid.NewGuid(),
            InitiatedByUserId = userId,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(10),
            Provider = provider,
            ReturnOrigin = returnOrigin is { Length: > 0 and <= ReturnOriginMaxLength } ? returnOrigin : null,
            CodeVerifier = Pkce.CreateVerifier(),
            ClientId = clientId,
        };
        state.SetTenant(tenantId);
        return state;
    }

    public bool CanComplete(string provider, DateTime nowUtc) => Provider == provider && ExpiresAtUtc > nowUtc;
}

public sealed class TenantCloudFileCopy : TenantEntity
{
    private TenantCloudFileCopy() { }

    public const int RemotePathMaxLength = 1024;

    public Guid FileId { get; private set; }
    public string Provider { get; private set; } = "google-drive";
    public string RemoteFileId { get; private set; } = string.Empty;
    public string ChecksumSha256 { get; private set; } = string.Empty;

    /// <summary>Ruta real en el proveedor (con el sufijo que puso al renombrar). Null en copias viejas o si el proveedor no la da.</summary>
    public string? RemotePath { get; private set; }

    /// <summary>CN-08: intentos fallidos de borrar la copia en el proveedor; se reintenta en el siguiente barrido.</summary>
    public int DeleteAttempts { get; private set; }

    public DateTime? LastDeleteAttemptAtUtc { get; private set; }

    public string? LastDeleteError { get; private set; }

    public const int LastDeleteErrorMaxLength = 256;

    public void RecordDeleteFailure(string error, DateTime nowUtc)
    {
        DeleteAttempts++;
        LastDeleteAttemptAtUtc = nowUtc;
        LastDeleteError = error.Length <= LastDeleteErrorMaxLength ? error : error[..LastDeleteErrorMaxLength];
    }

    public static TenantCloudFileCopy Create(Guid tenantId, Guid fileId, string remoteFileId, string checksum) =>
        Create(tenantId, fileId, "google-drive", remoteFileId, checksum);

    public static TenantCloudFileCopy Create(
        Guid tenantId,
        Guid fileId,
        string provider,
        string remoteFileId,
        string checksum,
        string? remotePath = null
    )
    {
        var copy = new TenantCloudFileCopy
        {
            FileId = fileId,
            Provider = provider,
            RemoteFileId = remoteFileId,
            ChecksumSha256 = checksum,
            RemotePath = remotePath is { Length: > 0 and <= RemotePathMaxLength } ? remotePath : null,
        };
        copy.SetTenant(tenantId);
        return copy;
    }
}
