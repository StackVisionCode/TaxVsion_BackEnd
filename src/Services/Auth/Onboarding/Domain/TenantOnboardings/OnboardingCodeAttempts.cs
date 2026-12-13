namespace TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

/// <summary>
/// D-63 (PW-21): códigos que no sirvieron en una sesión del alta. Al décimo, la sesión no prueba más códigos por
/// 15 minutos; al terminar el bloqueo se cuenta desde cero.
/// </summary>
public sealed record OnboardingCodeAttempts(int Failures, DateTime? LockedUntilUtc)
{
    public const int MaxFailures = 10;
    public static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(15);
    public static OnboardingCodeAttempts None { get; } = new(0, null);

    public bool IsLocked(DateTime nowUtc) => LockedUntilUtc is { } until && nowUtc < until;

    public OnboardingCodeAttempts AfterFailure(DateTime nowUtc)
    {
        if (IsLocked(nowUtc))
            return this;
        var failures = (LockedUntilUtc is null ? Failures : 0) + 1;
        return failures >= MaxFailures ? new(0, nowUtc.Add(LockDuration)) : new(failures, null);
    }
}
