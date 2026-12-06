using System.Buffers.Binary;
using System.Text.Json;
using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using BuildingBlocks.TimeZones;
using TaxVision.Calendar.Domain.Booking;
using TaxVision.Calendar.Domain.PublicBookings.Events;
using TaxVision.Calendar.Domain.Types;
using TaxVision.Calendar.Domain.ValueObjects;

namespace TaxVision.Calendar.Domain.PublicBookings;

/// <summary>
/// Página pública de reservas de la plataforma (p. ej. "Book a live demo"). Define el tipo de cita, las reglas
/// de horario, los anfitriones que atienden, las respuestas de "How did you hear about us?" y el consentimiento.
/// Nace apagada: solo se activa con al menos un anfitrión y una respuesta activos y el consentimiento cargado.
/// </summary>
public sealed class BookingPage : AggregateRoot
{
    public const int MaxTitleLength = 120;
    public const int MaxDescriptionLength = 1000;
    public const int MaxConsentTextLength = 1000;
    public const int MaxHosts = 20;
    public const int MaxOptions = 30;
    public const int MaxAlarms = 3;
    public const int MaxConsentVersionLength = 40;
    public const string DefaultConsentVersion = "2026-11-demo-v1";
    public const int MinReasonLength = 10;
    public const int DefaultLoadWindowDays = 7;
    public const int DefaultRescheduleDeadlineHours = 72;
    public const int MaxReasonLength = 500;

    private const int MaxNoticeMinutes = 14 * 1440;
    private const int MaxBufferMinutes = 240;
    private const int MaxReminderHours = 168;
    private const int MaxAlarmMinutes = 7 * 1440;

    private readonly List<BookingPageHost> _hosts = [];
    private readonly List<BookingPageHeardAboutOption> _heardAboutOptions = [];

    private BookingPage() { }

    public BookingPageSlug Slug { get; private set; } = null!;
    public LocalizedText Title { get; private set; } = null!;
    public LocalizedText Description { get; private set; } = null!;
    public Guid AppointmentTypeId { get; private set; }
    public bool IsActive { get; private set; }

    /// <summary>
    /// La página se apagó porque se pausó al último anfitrión activo (no la apagó un operador): al reanudar a uno
    /// vuelve a encenderse sola.
    /// </summary>
    public bool SwitchedOffByHostPause { get; private set; }

    public int MinNoticeMinutes { get; private set; } = 240;
    public int MaxDaysAhead { get; private set; } = 30;
    public int BufferMinutes { get; private set; } = 15;
    public int SlotStepMinutes { get; private set; } = 30;
    public bool RequireEmailVerification { get; private set; } = true;
    public int? ReminderHoursBefore { get; private set; } = 24;
    public string IcsAlarmMinutesJson { get; private set; } = "[1440,60]";

    /// <summary>DV2-06: cuántos días hacia adelante cuentan para la carga de cada anfitrión (menor carga primero).</summary>
    public int LoadWindowDays { get; private set; } = DefaultLoadWindowDays;

    /// <summary>DV2-07: horas que tiene el prospecto para elegir otra hora antes de que la demo se cancele sola.</summary>
    public int RescheduleDeadlineHours { get; private set; } = DefaultRescheduleDeadlineHours;

    public BookingFieldMode PhoneField { get; private set; } = BookingFieldMode.Optional;
    public BookingFieldMode OfficeSizeField { get; private set; } = BookingFieldMode.Optional;
    public BookingFieldMode InterestField { get; private set; } = BookingFieldMode.Optional;

    /// <summary>Aviso junto al botón de reservar. Se muestra tal cual y su versión queda en cada reserva.</summary>
    public LocalizedText? PrivacyNotice { get; private set; }

    /// <summary>Texto de la casilla opcional de marketing.</summary>
    public LocalizedText? MarketingConsent { get; private set; }

    public string ConsentVersion { get; private set; } = DefaultConsentVersion;

    [UserReference(UserReferenceKind.Provenance)]
    public Guid CreatedByUserId { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid UpdatedByUserId { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    /// <summary>La versión que lee el operador (RowVersion como número); la manda de vuelta en cada cambio de anfitrión.</summary>
    public long Version => RowVersion.Length == 8 ? BinaryPrimitives.ReadInt64BigEndian(RowVersion) : 0;

    public IReadOnlyList<BookingPageHost> Hosts => _hosts;
    public IReadOnlyList<BookingPageHeardAboutOption> HeardAboutOptions => _heardAboutOptions;

    public IReadOnlyList<int> IcsAlarmMinutes => JsonSerializer.Deserialize<List<int>>(IcsAlarmMinutesJson) ?? [];

    /// <summary>Anfitriones activos en orden estable: primero SortOrder, luego el id.</summary>
    public IReadOnlyList<BookingPageHost> ActiveHosts
    {
        get
        {
            var active = _hosts.FindAll(host => host.IsActive);
            active.Sort(
                (a, b) => a.SortOrder != b.SortOrder ? a.SortOrder.CompareTo(b.SortOrder) : a.UserId.CompareTo(b.UserId)
            );
            return active;
        }
    }

    public IReadOnlyList<BookingPageHeardAboutOption> ActiveHeardAboutOptions
    {
        get
        {
            var active = _heardAboutOptions.FindAll(option => option.IsActive);
            active.Sort(
                (a, b) =>
                    a.SortOrder != b.SortOrder
                        ? a.SortOrder.CompareTo(b.SortOrder)
                        : string.CompareOrdinal(a.Code, b.Code)
            );
            return active;
        }
    }

    public static Result<BookingPage> Create(
        Guid tenantId,
        BookingPageSlug slug,
        LocalizedText title,
        LocalizedText description,
        AppointmentType appointmentType,
        Guid actingUserId,
        DateTime nowUtc
    )
    {
        if (!title.Fits(MaxTitleLength) || !description.Fits(MaxDescriptionLength))
            return Result.Failure<BookingPage>(BookingPageErrors.TextTooLong);
        if (!IsUsableType(appointmentType) || appointmentType.TenantId != tenantId)
            return Result.Failure<BookingPage>(BookingPageErrors.TypeNotUsable);

        var page = new BookingPage
        {
            Slug = slug,
            Title = title,
            Description = description,
            AppointmentTypeId = appointmentType.Id,
            CreatedByUserId = actingUserId,
            CreatedAtUtc = nowUtc,
        };
        page.SetTenant(tenantId);
        page.Touch(actingUserId, nowUtc);
        return Result.Success(page);
    }

    public Result ChangeTexts(
        BookingPageSlug slug,
        LocalizedText title,
        LocalizedText description,
        Guid actingUserId,
        DateTime nowUtc
    )
    {
        if (!title.Fits(MaxTitleLength) || !description.Fits(MaxDescriptionLength))
            return Result.Failure(BookingPageErrors.TextTooLong);

        Slug = slug;
        Title = title;
        Description = description;
        Touch(actingUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>
    /// La única regla de "tipo usable" para una demo pública: activo, presencial (sin sala de Communication) y que
    /// bloquee choques. La usan la página, el planificador y la plataforma.
    /// </summary>
    public static bool IsUsableType(AppointmentType? type) =>
        type is { IsActive: true, IsVirtual: false, BlocksOnConflict: true };

    public Result ChangeAppointmentType(AppointmentType appointmentType, Guid actingUserId, DateTime nowUtc)
    {
        if (!IsUsableType(appointmentType) || appointmentType.TenantId != TenantId)
            return Result.Failure(BookingPageErrors.TypeNotUsable);

        AppointmentTypeId = appointmentType.Id;
        Touch(actingUserId, nowUtc);
        return Result.Success();
    }

    public Result ChangeRules(
        int minNoticeMinutes,
        int maxDaysAhead,
        int bufferMinutes,
        int slotStepMinutes,
        bool requireEmailVerification,
        int? reminderHoursBefore,
        IReadOnlyList<int> icsAlarmMinutes,
        Guid actingUserId,
        DateTime nowUtc
    )
    {
        var alarms = new List<int>(icsAlarmMinutes);
        alarms.Sort((a, b) => b.CompareTo(a));
        var valid =
            minNoticeMinutes is >= 0 and <= MaxNoticeMinutes
            && maxDaysAhead is >= 1 and <= 365
            && bufferMinutes is >= 0 and <= MaxBufferMinutes
            && IsAllowedSlotStep(slotStepMinutes)
            && reminderHoursBefore is null or (>= 1 and <= MaxReminderHours)
            && AreValidAlarms(alarms);
        if (!valid)
            return Result.Failure(BookingPageErrors.RulesOutOfRange);

        MinNoticeMinutes = minNoticeMinutes;
        MaxDaysAhead = maxDaysAhead;
        BufferMinutes = bufferMinutes;
        SlotStepMinutes = slotStepMinutes;
        RequireEmailVerification = requireEmailVerification;
        ReminderHoursBefore = reminderHoursBefore;
        IcsAlarmMinutesJson = JsonSerializer.Serialize(alarms);
        Touch(actingUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>La ventana de carga (1 a 60 días) y el plazo para reprogramar (24 a 336 horas).</summary>
    public Result ChangeHandoverSettings(
        int loadWindowDays,
        int rescheduleDeadlineHours,
        Guid actingUserId,
        DateTime nowUtc
    )
    {
        if (loadWindowDays is < 1 or > 60 || rescheduleDeadlineHours is < 24 or > 336)
            return Result.Failure(BookingPageErrors.HandoverSettingsOutOfRange);

        LoadWindowDays = loadWindowDays;
        RescheduleDeadlineHours = rescheduleDeadlineHours;
        Touch(actingUserId, nowUtc);
        return Result.Success();
    }

    public Result ConfigureFields(
        BookingFieldMode phone,
        BookingFieldMode officeSize,
        BookingFieldMode interest,
        Guid actingUserId,
        DateTime nowUtc
    )
    {
        if (!Enum.IsDefined(phone) || !Enum.IsDefined(officeSize) || !Enum.IsDefined(interest))
            return Result.Failure(BookingPageErrors.RulesOutOfRange);

        PhoneField = phone;
        OfficeSizeField = officeSize;
        InterestField = interest;
        Touch(actingUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Cambia los textos de consentimiento. Cada cambio de texto lleva versión nueva: así cada reserva prueba qué aceptó.</summary>
    public Result ChangeConsent(
        LocalizedText privacyNotice,
        LocalizedText marketingConsent,
        string? version,
        Guid actingUserId,
        DateTime nowUtc
    )
    {
        var trimmed = version?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > MaxConsentVersionLength)
            return Result.Failure(BookingPageErrors.ConsentVersionInvalid);
        if (!privacyNotice.Fits(MaxConsentTextLength) || !marketingConsent.Fits(MaxConsentTextLength))
            return Result.Failure(BookingPageErrors.TextTooLong);

        PrivacyNotice = privacyNotice;
        MarketingConsent = marketingConsent;
        ConsentVersion = trimmed;
        Touch(actingUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>
    /// Reemplaza la lista de anfitriones; los que faltan se quitan. Solo para la semilla: la consola usa
    /// <see cref="AddHost"/>, <see cref="UpdateHost"/> y <see cref="RemoveHost"/>.
    /// </summary>
    public Result SetHosts(IReadOnlyList<BookingPageHostInput> hosts, Guid actingUserId, DateTime nowUtc)
    {
        if (hosts.Count > MaxHosts)
            return Result.Failure(BookingPageErrors.TooManyHosts);

        var seen = new HashSet<Guid>();
        var anyActive = false;
        var validated = new List<(BookingPageHostInput Input, ValidHost Host)>();
        foreach (var host in hosts)
        {
            if (host.UserId == Guid.Empty || !seen.Add(host.UserId))
                return Result.Failure(BookingPageErrors.DuplicatedHost);
            anyActive |= host.IsActive;
            var valid = ValidateHost(host);
            if (valid.IsFailure)
                return Result.Failure(valid.Error);
            validated.Add((host, valid.Value));
        }

        if (IsActive && !anyActive)
            return Result.Failure(BookingPageErrors.NoActiveHost);

        _hosts.RemoveAll(existing => !seen.Contains(existing.UserId));
        foreach (var (input, valid) in validated)
        {
            var host = _hosts.Find(existing => existing.UserId == input.UserId);
            if (host is null)
            {
                host = BookingPageHost.Create(Id, input.UserId);
                _hosts.Add(host);
            }
            host.Apply(valid.Name, valid.Email, valid.Url, input.SortOrder, input.IsActive, valid.Zone);
        }

        Touch(actingUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>
    /// Suma un anfitrión activo. Quien ya dejó de atender (retiro o baja) vuelve con los datos nuevos; quien ya está
    /// en la página es un duplicado. Que sea un operador activo lo verifica Auth antes.
    /// </summary>
    public Result AddHost(BookingPageHostInput input, long expectedVersion, Guid actingUserId, DateTime nowUtc)
    {
        if (expectedVersion != Version)
            return Result.Failure(BookingPageErrors.StaleVersion);
        if (input.UserId == Guid.Empty)
            return Result.Failure(BookingPageErrors.DuplicatedHost);
        var existing = _hosts.Find(host => host.UserId == input.UserId);
        // El pausado sigue en la página: vuelve con «reanudar», no agregándolo otra vez.
        if (existing is not null && (existing.IsActive || existing.IsPaused))
            return Result.Failure(BookingPageErrors.DuplicatedHost);
        if (existing is null && _hosts.Count >= MaxHosts)
            return Result.Failure(BookingPageErrors.TooManyHosts);
        var valid = ValidateHost(input);
        if (valid.IsFailure)
            return Result.Failure(valid.Error);

        if (existing is null)
        {
            existing = BookingPageHost.Create(Id, input.UserId);
            _hosts.Add(existing);
        }
        existing.Apply(valid.Value.Name, valid.Value.Email, valid.Value.Url, input.SortOrder, true, valid.Value.Zone);
        HostChanged(input.UserId, BookingPageHostChange.Added, actingUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Cambia nombre, correo, enlace, orden y zona. No cambia si atiende: eso es pausar o quitar.</summary>
    public Result UpdateHost(BookingPageHostInput input, long expectedVersion, Guid actingUserId, DateTime nowUtc)
    {
        if (expectedVersion != Version)
            return Result.Failure(BookingPageErrors.StaleVersion);
        var host = _hosts.Find(existing => existing.UserId == input.UserId);
        if (host is null)
            return Result.Failure(BookingPageErrors.HostNotOnPage);
        var valid = ValidateHost(input);
        if (valid.IsFailure)
            return Result.Failure(valid.Error);

        host.Apply(
            valid.Value.Name,
            valid.Value.Email,
            valid.Value.Url,
            input.SortOrder,
            host.IsActive,
            valid.Value.Zone
        );
        HostChanged(input.UserId, BookingPageHostChange.Updated, actingUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>
    /// Quita al anfitrión de la página. Sus demos futuras siempre se traspasan (no hay "conservar" al quitar). Si era
    /// el último activo, la página se apaga: una página activa necesita quien atienda.
    /// </summary>
    public Result RemoveHost(
        Guid userId,
        string? reason,
        HostUpcomingPolicy upcomingPolicy,
        long expectedVersion,
        Guid actingUserId,
        DateTime nowUtc
    )
    {
        if (expectedVersion != Version)
            return Result.Failure(BookingPageErrors.StaleVersion);
        if (!IsValidReason(reason))
            return Result.Failure(BookingPageErrors.ReasonInvalid);
        if (upcomingPolicy != HostUpcomingPolicy.Handover)
            return Result.Failure(BookingPageErrors.RemoveAlwaysHandsOver);
        var host = _hosts.Find(existing => existing.UserId == userId);
        if (host is null)
            return Result.Failure(BookingPageErrors.HostNotOnPage);

        _hosts.Remove(host);
        SwitchOffWithoutHosts();
        HostChanged(userId, BookingPageHostChange.Removed, actingUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>
    /// V2-F7-L04: pausa al anfitrión con motivo y, si se sabe, la fecha de regreso. Deja de atender; sus demos futuras
    /// las traspasa el servicio de traspaso o se quedan con él (<paramref name="upcomingPolicy"/>, lo decide quien
    /// llama). Si era el último activo, la página se apaga.
    /// </summary>
    public Result PauseHost(
        Guid userId,
        string? reason,
        DateTime? resumeAtUtc,
        HostUpcomingPolicy upcomingPolicy,
        long expectedVersion,
        Guid actingUserId,
        DateTime nowUtc
    )
    {
        if (expectedVersion != Version)
            return Result.Failure(BookingPageErrors.StaleVersion);
        if (!IsValidReason(reason))
            return Result.Failure(BookingPageErrors.ReasonInvalid);
        if (!Enum.IsDefined(upcomingPolicy))
            return Result.Failure(BookingPageErrors.RulesOutOfRange);
        if (resumeAtUtc is { } back && (back <= nowUtc || back > nowUtc.AddYears(1)))
            return Result.Failure(BookingPageErrors.ResumeDateInvalid);
        var host = _hosts.Find(existing => existing.UserId == userId);
        if (host is null)
            return Result.Failure(BookingPageErrors.HostNotOnPage);
        if (!host.IsActive)
            return Result.Failure(BookingPageErrors.HostAlreadyPaused);

        host.Pause(reason!.Trim(), resumeAtUtc, actingUserId, nowUtc);
        if (SwitchOffWithoutHosts())
            SwitchedOffByHostPause = true;
        HostChanged(userId, BookingPageHostChange.Paused, actingUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Reanuda a mano. Si la página se apagó por pausar al último anfitrión, se vuelve a encender.</summary>
    public Result ResumeHost(Guid userId, string? reason, long expectedVersion, Guid actingUserId, DateTime nowUtc)
    {
        if (expectedVersion != Version)
            return Result.Failure(BookingPageErrors.StaleVersion);
        if (!IsValidReason(reason))
            return Result.Failure(BookingPageErrors.ReasonInvalid);
        var host = _hosts.Find(existing => existing.UserId == userId);
        if (host is null)
            return Result.Failure(BookingPageErrors.HostNotOnPage);
        if (!host.IsPaused)
            return Result.Failure(BookingPageErrors.HostNotPaused);

        host.Resume();
        SwitchBackOnAfterPause();
        HostChanged(userId, BookingPageHostChange.Resumed, actingUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>El job: reanuda a los pausados cuya fecha de regreso llegó. Devuelve cuántos.</summary>
    public int ResumeDueHosts(DateTime nowUtc)
    {
        var resumed = 0;
        foreach (var host in _hosts)
        {
            if (!host.IsPaused || host.ResumeAtUtc is not { } back || back > nowUtc)
                continue;
            var pausedBy = host.PausedByUserId ?? UpdatedByUserId;
            host.Resume();
            SwitchBackOnAfterPause();
            HostChanged(host.UserId, BookingPageHostChange.Resumed, pausedBy, nowUtc);
            resumed++;
        }
        return resumed;
    }

    /// <summary>Reemplaza las respuestas de "How did you hear about us?". Para retirar una sin perder reportes, desactivarla.</summary>
    public Result SetHeardAboutOptions(IReadOnlyList<HeardAboutOptionInput> options, Guid actingUserId, DateTime nowUtc)
    {
        if (options.Count > MaxOptions)
            return Result.Failure(BookingPageErrors.TooManyOptions);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var anyActive = false;
        var validated = new List<(HeardAboutOptionInput Input, string En, string? Es)>();
        foreach (var option in options)
        {
            if (!HeardAboutAnswer.IsValidCode(option.Code))
                return Result.Failure(BookingPageErrors.OptionCodeInvalid);
            if (!seen.Add(option.Code!))
                return Result.Failure(BookingPageErrors.DuplicatedOption);
            anyActive |= option.IsActive;
            var en = option.LabelEn?.Trim() ?? string.Empty;
            var es = string.IsNullOrWhiteSpace(option.LabelEs) ? null : option.LabelEs.Trim();
            if (
                en.Length is 0 or > BookingPageHeardAboutOption.MaxLabelLength
                || es?.Length > BookingPageHeardAboutOption.MaxLabelLength
            )
                return Result.Failure(BookingPageErrors.OptionLabelInvalid);
            validated.Add((option, en, es));
        }

        if (IsActive && !anyActive)
            return Result.Failure(BookingPageErrors.NoHeardAboutOption);

        _heardAboutOptions.RemoveAll(existing => !seen.Contains(existing.Code));
        foreach (var (input, en, es) in validated)
        {
            var option = _heardAboutOptions.Find(existing => existing.Code == input.Code);
            if (option is null)
            {
                option = BookingPageHeardAboutOption.Create(Id, input.Code!);
                _heardAboutOptions.Add(option);
            }
            option.Apply(en, es, input.SortOrder, input.IsActive, input.AllowsDetail);
        }

        Touch(actingUserId, nowUtc);
        return Result.Success();
    }

    public Result Activate(Guid actingUserId, DateTime nowUtc)
    {
        if (!_hosts.Exists(host => host.IsActive))
            return Result.Failure(BookingPageErrors.NoActiveHost);
        if (!_heardAboutOptions.Exists(option => option.IsActive))
            return Result.Failure(BookingPageErrors.NoHeardAboutOption);
        if (PrivacyNotice is null || MarketingConsent is null)
            return Result.Failure(BookingPageErrors.NoConsent);

        IsActive = true;
        SwitchedOffByHostPause = false;
        Touch(actingUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Apagada por un operador: reanudar a un anfitrión ya no la enciende.</summary>
    public void Deactivate(Guid actingUserId, DateTime nowUtc)
    {
        IsActive = false;
        SwitchedOffByHostPause = false;
        Touch(actingUserId, nowUtc);
    }

    /// <summary>
    /// Retiro del empleado: deja de atender. Si era el último anfitrión activo, la página se apaga para no
    /// ofrecer horarios que nadie va a cubrir.
    /// </summary>
    public bool RemoveHostOnOffboarding(Guid userId, DateTime nowUtc)
    {
        // El pausado también: si no, el job lo devolvería después de su retiro.
        var host = _hosts.Find(existing => existing.UserId == userId && (existing.IsActive || existing.IsPaused));
        if (host is null)
            return false;

        host.Deactivate();
        SwitchOffWithoutHosts();
        UpdatedAtUtc = nowUtc;
        AddDomainEvent(
            new BookingPageHostChangedDomainEvent(Id, TenantId, userId, BookingPageHostChange.Deactivated, nowUtc)
        );
        return true;
    }

    public BookingPageHost? FindActiveHost(Guid userId) => _hosts.Find(host => host.UserId == userId && host.IsActive);

    public BookingPageHeardAboutOption? FindActiveOption(string? code) =>
        _heardAboutOptions.Find(option => option.IsActive && option.Code == code);

    private static bool IsAllowedSlotStep(int minutes)
    {
        foreach (var step in BookingPolicy.AllowedSlotSteps)
        {
            if (step == minutes)
                return true;
        }
        return false;
    }

    private static bool AreValidAlarms(List<int> alarms)
    {
        if (alarms.Count > MaxAlarms)
            return false;
        for (var i = 0; i < alarms.Count; i++)
        {
            if (alarms[i] is < 1 or > MaxAlarmMinutes || (i > 0 && alarms[i] == alarms[i - 1]))
                return false;
        }
        return true;
    }

    public static bool IsValidReason(string? reason) =>
        reason?.Trim().Length is >= MinReasonLength and <= MaxReasonLength;

    private sealed record ValidHost(string Name, string Email, string Url, string? Zone);

    private static Result<ValidHost> ValidateHost(BookingPageHostInput host)
    {
        var name = host.DisplayName?.Trim() ?? string.Empty;
        if (name.Length is 0 or > BookingPageHost.MaxDisplayNameLength)
            return Result.Failure<ValidHost>(BookingPageErrors.HostNameInvalid);
        var email = WorkEmail.Create(host.NotificationEmail);
        if (email.IsFailure)
            return Result.Failure<ValidHost>(BookingPageErrors.EmailInvalid);
        var url = ValueObjects.MeetingUrl.Create(host.MeetingUrl);
        if (url.IsFailure)
            return Result.Failure<ValidHost>(BookingPageErrors.MeetingUrlInvalid);
        string? zone = null;
        if (!string.IsNullOrWhiteSpace(host.TimeZoneId) && !IanaTimeZone.TryNormalize(host.TimeZoneId, out zone))
            return Result.Failure<ValidHost>(BookingPageErrors.HostTimeZoneInvalid);
        return Result.Success(new ValidHost(name, email.Value.Value, url.Value.Value, zone));
    }

    /// <summary>
    /// Una página activa sin nadie que atienda ofrecería horarios que nadie cubre: se apaga. Devuelve true si estaba
    /// encendida y se apagó ahora.
    /// </summary>
    private bool SwitchOffWithoutHosts()
    {
        if (!IsActive || _hosts.Exists(existing => existing.IsActive))
            return false;
        IsActive = false;
        return true;
    }

    // Solo si la apagó una pausa y sigue cumpliendo lo que pide Activate.
    private void SwitchBackOnAfterPause()
    {
        if (
            !SwitchedOffByHostPause
            || IsActive
            || !_heardAboutOptions.Exists(option => option.IsActive)
            || PrivacyNotice is null
            || MarketingConsent is null
        )
            return;
        IsActive = true;
        SwitchedOffByHostPause = false;
    }

    private void HostChanged(Guid userId, BookingPageHostChange change, Guid actingUserId, DateTime nowUtc)
    {
        Touch(actingUserId, nowUtc);
        AddDomainEvent(new BookingPageHostChangedDomainEvent(Id, TenantId, userId, change, nowUtc));
    }

    private void Touch(Guid actingUserId, DateTime nowUtc)
    {
        UpdatedByUserId = actingUserId;
        UpdatedAtUtc = nowUtc;
    }
}
