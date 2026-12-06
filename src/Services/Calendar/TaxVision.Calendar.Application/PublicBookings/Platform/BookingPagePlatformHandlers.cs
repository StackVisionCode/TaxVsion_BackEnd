using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.Calendar.Application.Platform;
using TaxVision.Calendar.Application.PublicBookings.Abstractions;
using TaxVision.Calendar.Application.Staff.Abstractions;
using TaxVision.Calendar.Application.Types.Abstractions;
using TaxVision.Calendar.Domain.PublicBookings;
using TaxVision.Calendar.Domain.Types;
using TaxVision.Calendar.Domain.ValueObjects;
using Wolverine;

namespace TaxVision.Calendar.Application.PublicBookings.Platform;

// La configuración de las páginas públicas. Cada handler: cargar en el tenant del token → cambiar → guardar.

/// <summary>Carga y guarda para los handlers de la página.</summary>
internal static class PlatformPages
{
    public static async Task<Result<BookingPageAdminView>> ChangeAsync(
        IBookingPageRepository pages,
        Guid tenantId,
        Guid pageId,
        Func<BookingPage, Result> change,
        Func<BookingPage, Result<PlatformOperatorActionRecordedIntegrationEvent?>> audit,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var page = await pages.GetByIdAsync(tenantId, pageId, ct);
        if (page is null)
            return Result.Failure<BookingPageAdminView>(BookingPageErrors.NotFound);
        // V2-F2-L09: el registro se arma antes de cambiar la página (Wolverine guarda aunque el handler falle).
        var record = audit(page);
        if (record.IsFailure)
            return Result.Failure<BookingPageAdminView>(record.Error);
        var changed = change(page);
        if (changed.IsFailure)
            return Result.Failure<BookingPageAdminView>(changed.Error);
        await unitOfWork.SaveChangesAsync(ct);
        await CalendarOperatorAudit.PublishAsync(bus, record.Value);
        return Result.Success(PlatformViews.Page(page));
    }

    /// <summary>Registro de una escritura sobre la página: solo ids, modos y números.</summary>
    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Audit(
        PlatformOperatorStamp? stamp,
        string action,
        Guid pageId,
        object? before,
        object? after,
        string? reason = null
    ) =>
        CalendarOperatorAudit.Build(
            stamp,
            action,
            CalendarOperatorAudit.BookingPageResource,
            pageId.ToString(),
            before,
            after,
            reason
        );

    /// <summary>Un anfitrión en la auditoría: id, orden y si atiende; sin nombre, correo ni enlace.</summary>
    public static object? Host(BookingPage page, Guid userId) =>
        page.Hosts.FirstOrDefault(host => host.UserId == userId) is { } host
            ? new
            {
                userId = host.UserId,
                sortOrder = host.SortOrder,
                isActive = host.IsActive,
            }
            : null;

    public static object Rules(
        int minNoticeMinutes,
        int maxDaysAhead,
        int bufferMinutes,
        int slotStepMinutes,
        bool requireEmailVerification,
        int? reminderHoursBefore,
        int icsAlarmCount
    ) =>
        new
        {
            minNoticeMinutes,
            maxDaysAhead,
            bufferMinutes,
            slotStepMinutes,
            requireEmailVerification,
            reminderHoursBefore,
            icsAlarmCount,
        };

    public static object Fields(BookingFieldMode phone, BookingFieldMode officeSize, BookingFieldMode interest) =>
        new
        {
            phoneField = phone.ToString(),
            officeSizeField = officeSize.ToString(),
            interestField = interest.ToString(),
        };

    /// <summary>Encender o apagar la página: el interruptor antes y después.</summary>
    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Switch(
        PlatformOperatorStamp? stamp,
        string action,
        BookingPage page,
        bool isActive
    ) => Audit(stamp, action, page.Id, new { isActive = page.IsActive }, new { isActive });

    public static object Hosts(IEnumerable<Guid> userIds)
    {
        var ids = userIds.ToList();
        return new { hostCount = ids.Count, hostUserIds = ids };
    }

    /// <summary>El tipo de cita del tenant, o null. Si sirve para una demo lo decide el dominio (BookingPage).</summary>
    public static async Task<AppointmentType?> TypeAsync(
        IAppointmentTypeRepository types,
        Guid tenantId,
        Guid typeId,
        CancellationToken ct
    )
    {
        var type = await types.GetByIdAsync(tenantId, typeId, ct);
        return type.IsSuccess && type.Value.Id == typeId ? type.Value : null;
    }

    public static Result<(BookingPageSlug Slug, LocalizedText Title, LocalizedText Description)> Texts(
        string? slug,
        string? titleEn,
        string? titleEs,
        string? descriptionEn,
        string? descriptionEs
    )
    {
        var parsedSlug = BookingPageSlug.Create(slug);
        if (parsedSlug.IsFailure)
            return Result.Failure<(BookingPageSlug, LocalizedText, LocalizedText)>(parsedSlug.Error);
        var title = LocalizedText.Create(titleEn, titleEs, BookingPage.MaxTitleLength);
        if (title.IsFailure)
            return Result.Failure<(BookingPageSlug, LocalizedText, LocalizedText)>(title.Error);
        var description = LocalizedText.Create(descriptionEn, descriptionEs, BookingPage.MaxDescriptionLength);
        return description.IsFailure
            ? Result.Failure<(BookingPageSlug, LocalizedText, LocalizedText)>(description.Error)
            : Result.Success((parsedSlug.Value, title.Value, description.Value));
    }
}

/// <summary>Crea la página, apagada. Solo en un tenant permitido (la plataforma): una oficina no publica.</summary>
public static class CreateBookingPageHandler
{
    public static async Task<Result<BookingPageAdminView>> Handle(
        CreateBookingPageCommand command,
        IBookingPageRepository pages,
        IAppointmentTypeRepository types,
        IOptions<PublicBookingOptions> options,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (!options.Value.EffectiveTenantIds.Contains(command.TenantId))
            return Result.Failure<BookingPageAdminView>(BookingPageErrors.TenantNotAllowed);
        var texts = PlatformPages.Texts(
            command.Slug,
            command.TitleEn,
            command.TitleEs,
            command.DescriptionEn,
            command.DescriptionEs
        );
        if (texts.IsFailure)
            return Result.Failure<BookingPageAdminView>(texts.Error);
        if (await pages.GetBySlugAsync(command.TenantId, texts.Value.Slug.Value, ct) is not null)
            return Result.Failure<BookingPageAdminView>(BookingPageErrors.SlugTaken);
        var type = await PlatformPages.TypeAsync(types, command.TenantId, command.AppointmentTypeId, ct);
        if (type is null)
            return Result.Failure<BookingPageAdminView>(BookingPageErrors.TypeNotUsable);

        var page = BookingPage.Create(
            command.TenantId,
            texts.Value.Slug,
            texts.Value.Title,
            texts.Value.Description,
            type,
            command.UserId,
            DateTime.UtcNow
        );
        if (page.IsFailure)
            return Result.Failure<BookingPageAdminView>(page.Error);
        // El registro se arma antes de agregar la página; sin textos ni nombre público.
        var audit = PlatformPages.Audit(
            command.Operator,
            CalendarOperatorAudit.BookingPageCreated,
            page.Value.Id,
            null,
            new { appointmentTypeId = page.Value.AppointmentTypeId, isActive = page.Value.IsActive }
        );
        if (audit.IsFailure)
            return Result.Failure<BookingPageAdminView>(audit.Error);

        pages.Add(page.Value);
        await unitOfWork.SaveChangesAsync(ct);
        await CalendarOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(PlatformViews.Page(page.Value));
    }
}

/// <summary>Cambia el nombre público, los textos y el tipo de cita.</summary>
public static class UpdateBookingPageHandler
{
    public static async Task<Result<BookingPageAdminView>> Handle(
        UpdateBookingPageCommand command,
        IBookingPageRepository pages,
        IAppointmentTypeRepository types,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var texts = PlatformPages.Texts(
            command.Slug,
            command.TitleEn,
            command.TitleEs,
            command.DescriptionEn,
            command.DescriptionEs
        );
        if (texts.IsFailure)
            return Result.Failure<BookingPageAdminView>(texts.Error);
        if (
            await pages.GetBySlugAsync(command.TenantId, texts.Value.Slug.Value, ct) is { } other
            && other.Id != command.PageId
        )
            return Result.Failure<BookingPageAdminView>(BookingPageErrors.SlugTaken);
        var appointmentType = await PlatformPages.TypeAsync(types, command.TenantId, command.AppointmentTypeId, ct);
        if (appointmentType is null)
            return Result.Failure<BookingPageAdminView>(BookingPageErrors.TypeNotUsable);

        return await PlatformPages.ChangeAsync(
            pages,
            command.TenantId,
            command.PageId,
            page =>
            {
                var type = page.ChangeAppointmentType(appointmentType, command.UserId, DateTime.UtcNow);
                return type.IsFailure
                    ? type
                    : page.ChangeTexts(
                        texts.Value.Slug,
                        texts.Value.Title,
                        texts.Value.Description,
                        command.UserId,
                        DateTime.UtcNow
                    );
            },
            page =>
                PlatformPages.Audit(
                    command.Operator,
                    CalendarOperatorAudit.BookingPageUpdated,
                    page.Id,
                    new { appointmentTypeId = page.AppointmentTypeId },
                    new { appointmentTypeId = command.AppointmentTypeId }
                ),
            unitOfWork,
            bus,
            ct
        );
    }
}

public static class ChangeBookingPageRulesHandler
{
    public static Task<Result<BookingPageAdminView>> Handle(
        ChangeBookingPageRulesCommand command,
        IBookingPageRepository pages,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    ) =>
        PlatformPages.ChangeAsync(
            pages,
            command.TenantId,
            command.PageId,
            page =>
                page.ChangeRules(
                    command.MinNoticeMinutes,
                    command.MaxDaysAhead,
                    command.BufferMinutes,
                    command.SlotStepMinutes,
                    command.RequireEmailVerification,
                    command.ReminderHoursBefore,
                    command.IcsAlarmMinutes ?? [],
                    command.UserId,
                    DateTime.UtcNow
                ),
            page =>
                PlatformPages.Audit(
                    command.Operator,
                    CalendarOperatorAudit.BookingPageRulesChanged,
                    page.Id,
                    PlatformPages.Rules(
                        page.MinNoticeMinutes,
                        page.MaxDaysAhead,
                        page.BufferMinutes,
                        page.SlotStepMinutes,
                        page.RequireEmailVerification,
                        page.ReminderHoursBefore,
                        page.IcsAlarmMinutes.Count
                    ),
                    PlatformPages.Rules(
                        command.MinNoticeMinutes,
                        command.MaxDaysAhead,
                        command.BufferMinutes,
                        command.SlotStepMinutes,
                        command.RequireEmailVerification,
                        command.ReminderHoursBefore,
                        command.IcsAlarmMinutes?.Count ?? 0
                    )
                ),
            unitOfWork,
            bus,
            ct
        );
}

public static class ConfigureBookingPageFieldsHandler
{
    public static Task<Result<BookingPageAdminView>> Handle(
        ConfigureBookingPageFieldsCommand command,
        IBookingPageRepository pages,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    ) =>
        PlatformPages.ChangeAsync(
            pages,
            command.TenantId,
            command.PageId,
            page =>
                page.ConfigureFields(
                    command.PhoneField,
                    command.OfficeSizeField,
                    command.InterestField,
                    command.UserId,
                    DateTime.UtcNow
                ),
            page =>
                PlatformPages.Audit(
                    command.Operator,
                    CalendarOperatorAudit.BookingPageFieldsChanged,
                    page.Id,
                    PlatformPages.Fields(page.PhoneField, page.OfficeSizeField, page.InterestField),
                    PlatformPages.Fields(command.PhoneField, command.OfficeSizeField, command.InterestField)
                ),
            unitOfWork,
            bus,
            ct
        );
}

/// <summary>Los textos de consentimiento y su versión: cada reserva guarda la versión que aceptó.</summary>
public static class ChangeBookingPageConsentHandler
{
    public static Task<Result<BookingPageAdminView>> Handle(
        ChangeBookingPageConsentCommand command,
        IBookingPageRepository pages,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var privacy = LocalizedText.Create(
            command.PrivacyNoticeEn,
            command.PrivacyNoticeEs,
            BookingPage.MaxConsentTextLength
        );
        var marketing = LocalizedText.Create(
            command.MarketingConsentEn,
            command.MarketingConsentEs,
            BookingPage.MaxConsentTextLength
        );
        if (privacy.IsFailure || marketing.IsFailure)
            return Task.FromResult(
                Result.Failure<BookingPageAdminView>(privacy.IsFailure ? privacy.Error : marketing.Error)
            );

        return PlatformPages.ChangeAsync(
            pages,
            command.TenantId,
            command.PageId,
            page =>
                page.ChangeConsent(
                    privacy.Value,
                    marketing.Value,
                    command.ConsentVersion,
                    command.UserId,
                    DateTime.UtcNow
                ),
            // Solo la versión: los textos del aviso no viajan a la auditoría.
            page =>
                PlatformPages.Audit(
                    command.Operator,
                    CalendarOperatorAudit.BookingPageConsentChanged,
                    page.Id,
                    new { consentVersion = page.ConsentVersion },
                    new { consentVersion = command.ConsentVersion?.Trim() }
                ),
            unitOfWork,
            bus,
            ct
        );
    }
}

/// <summary>
/// Comprueba en Auth que cada anfitrión sea un usuario activo de la plataforma. Va aparte y sin base de datos:
/// así la llamada HTTP no ocurre con una transacción abierta. El controlador la corre antes de guardar.
/// </summary>
public static class VerifyPlatformHostsHandler
{
    public static async Task<Result> Handle(
        VerifyPlatformHostsQuery query,
        IStaffContactClient contacts,
        CancellationToken ct
    )
    {
        foreach (var userId in query.UserIds)
        {
            var contact = await contacts.FindAsync(query.TenantId, userId, ct);
            if (contact is null)
                return Result.Failure(BookingPageErrors.HostNotFound);
            if (!contact.IsActive)
                return Result.Failure(BookingPageErrors.HostInactive);
        }
        return Result.Success();
    }
}

/// <summary>Reemplaza los anfitriones. Ya vienen verificados en Auth (VerifyPlatformHostsHandler).</summary>
public static class SetBookingPageHostsHandler
{
    public static Task<Result<BookingPageAdminView>> Handle(
        SetBookingPageHostsCommand command,
        IBookingPageRepository pages,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    ) =>
        PlatformPages.ChangeAsync(
            pages,
            command.TenantId,
            command.PageId,
            page => page.SetHosts(command.Hosts ?? [], command.UserId, DateTime.UtcNow),
            // Ids y conteo; sin nombres, correos ni enlaces de reunión.
            page =>
                PlatformPages.Audit(
                    command.Operator,
                    CalendarOperatorAudit.BookingPageHostsChanged,
                    page.Id,
                    PlatformPages.Hosts(page.ActiveHosts.Select(host => host.UserId)),
                    PlatformPages.Hosts((command.Hosts ?? []).Select(host => host.UserId))
                ),
            unitOfWork,
            bus,
            ct
        );
}

/// <summary>V2-F7-L01: suma un anfitrión (ya verificado en Auth por el controlador) con la versión leída.</summary>
public static class AddBookingPageHostHandler
{
    public static Task<Result<BookingPageAdminView>> Handle(
        AddBookingPageHostCommand command,
        IBookingPageRepository pages,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    ) =>
        PlatformPages.ChangeAsync(
            pages,
            command.TenantId,
            command.PageId,
            page =>
                BookingPage.IsValidReason(command.Reason)
                    ? page.AddHost(command.Host, command.ExpectedVersion, command.UserId, DateTime.UtcNow)
                    : Result.Failure(BookingPageErrors.ReasonInvalid),
            page =>
                PlatformPages.Audit(
                    command.Operator,
                    CalendarOperatorAudit.BookingPageHostAdded,
                    page.Id,
                    PlatformPages.Host(page, command.Host.UserId),
                    new
                    {
                        userId = command.Host.UserId,
                        sortOrder = command.Host.SortOrder,
                        isActive = true,
                    },
                    command.Reason
                ),
            unitOfWork,
            bus,
            ct
        );
}

/// <summary>Cambia nombre, correo, enlace, orden o zona de un anfitrión.</summary>
public static class UpdateBookingPageHostHandler
{
    public static Task<Result<BookingPageAdminView>> Handle(
        UpdateBookingPageHostCommand command,
        IBookingPageRepository pages,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    ) =>
        PlatformPages.ChangeAsync(
            pages,
            command.TenantId,
            command.PageId,
            page =>
                BookingPage.IsValidReason(command.Reason)
                    ? page.UpdateHost(command.Host, command.ExpectedVersion, command.UserId, DateTime.UtcNow)
                    : Result.Failure(BookingPageErrors.ReasonInvalid),
            page =>
                PlatformPages.Audit(
                    command.Operator,
                    CalendarOperatorAudit.BookingPageHostUpdated,
                    page.Id,
                    PlatformPages.Host(page, command.Host.UserId),
                    new { userId = command.Host.UserId, sortOrder = command.Host.SortOrder },
                    command.Reason
                ),
            unitOfWork,
            bus,
            ct
        );
}

/// <summary>
/// Quita un anfitrión: primero la página (guardada con la versión leída), después cada demo futura suya de esa
/// página pasa a otro anfitrión, una por guardado (el traspaso compartido).
/// </summary>
public static class RemoveBookingPageHostHandler
{
    public static async Task<Result<BookingPageHostHandoverResponse>> Handle(
        RemoveBookingPageHostCommand command,
        IBookingPageRepository pages,
        PublicBookingHostHandover handover,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var page = await pages.GetByIdAsync(command.TenantId, command.PageId, ct);
        if (page is null)
            return Result.Failure<BookingPageHostHandoverResponse>(BookingPageErrors.NotFound);
        var audit = PlatformPages.Audit(
            command.Operator,
            CalendarOperatorAudit.BookingPageHostRemoved,
            page.Id,
            PlatformPages.Host(page, command.HostUserId),
            new { userId = command.HostUserId, upcomingPolicy = command.UpcomingPolicy.ToString() },
            command.Reason
        );
        if (audit.IsFailure)
            return Result.Failure<BookingPageHostHandoverResponse>(audit.Error);
        var removed = page.RemoveHost(
            command.HostUserId,
            command.Reason,
            command.UpcomingPolicy,
            command.ExpectedVersion,
            command.UserId,
            DateTime.UtcNow
        );
        if (removed.IsFailure)
            return Result.Failure<BookingPageHostHandoverResponse>(removed.Error);
        await unitOfWork.SaveChangesAsync(ct);

        var result = await handover.HandOverUpcomingAsync(
            command.TenantId,
            command.HostUserId,
            page.Id,
            command.UserId,
            bus,
            ct
        );
        await CalendarOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(
            new BookingPageHostHandoverResponse(PlatformViews.Page(page), result.Moved, result.NeedsReschedule)
        );
    }
}

/// <summary>
/// V2-F7-L04: pausa a un anfitrión. Primero la página (con la versión leída); después, si el operador eligió
/// traspasar (por defecto), sus demos futuras de esa página pasan por el traspaso compartido; si eligió conservar,
/// se quedan con él.
/// </summary>
public static class PauseBookingPageHostHandler
{
    public static async Task<Result<BookingPageHostHandoverResponse>> Handle(
        PauseBookingPageHostCommand command,
        IBookingPageRepository pages,
        PublicBookingHostHandover handover,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var page = await pages.GetByIdAsync(command.TenantId, command.PageId, ct);
        if (page is null)
            return Result.Failure<BookingPageHostHandoverResponse>(BookingPageErrors.NotFound);
        var audit = PlatformPages.Audit(
            command.Operator,
            CalendarOperatorAudit.BookingPageHostPaused,
            page.Id,
            PlatformPages.Host(page, command.HostUserId),
            new
            {
                userId = command.HostUserId,
                isActive = false,
                resumeAtUtc = command.ResumeAtUtc,
                upcomingPolicy = command.UpcomingPolicy.ToString(),
            },
            command.Reason
        );
        if (audit.IsFailure)
            return Result.Failure<BookingPageHostHandoverResponse>(audit.Error);
        var paused = page.PauseHost(
            command.HostUserId,
            command.Reason,
            command.ResumeAtUtc,
            command.UpcomingPolicy,
            command.ExpectedVersion,
            command.UserId,
            DateTime.UtcNow
        );
        if (paused.IsFailure)
            return Result.Failure<BookingPageHostHandoverResponse>(paused.Error);
        await unitOfWork.SaveChangesAsync(ct);

        var (moved, needsReschedule, kept) = (0, 0, 0);
        if (command.UpcomingPolicy == HostUpcomingPolicy.Handover)
        {
            var result = await handover.HandOverUpcomingAsync(
                command.TenantId,
                command.HostUserId,
                page.Id,
                command.UserId,
                bus,
                ct
            );
            (moved, needsReschedule) = (result.Moved, result.NeedsReschedule);
        }
        else
            kept = (await handover.PreviewAsync(page, command.HostUserId, HostUpcomingPolicy.Keep, ct)).Kept;
        await CalendarOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(
            new BookingPageHostHandoverResponse(PlatformViews.Page(page), moved, needsReschedule, kept)
        );
    }
}

/// <summary>V2-F7-L04: reanuda a mano a un anfitrión pausado.</summary>
public static class ResumeBookingPageHostHandler
{
    public static Task<Result<BookingPageAdminView>> Handle(
        ResumeBookingPageHostCommand command,
        IBookingPageRepository pages,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    ) =>
        PlatformPages.ChangeAsync(
            pages,
            command.TenantId,
            command.PageId,
            page =>
                page.ResumeHost(
                    command.HostUserId,
                    command.Reason,
                    command.ExpectedVersion,
                    command.UserId,
                    DateTime.UtcNow
                ),
            page =>
                PlatformPages.Audit(
                    command.Operator,
                    CalendarOperatorAudit.BookingPageHostResumed,
                    page.Id,
                    PlatformPages.Host(page, command.HostUserId),
                    new { userId = command.HostUserId, isActive = true },
                    command.Reason
                ),
            unitOfWork,
            bus,
            ct
        );
}

/// <summary>V2-F7-L03: la vista previa del traspaso. Solo lee: ni candados, ni guardados, ni avisos.</summary>
public static class PreviewHostHandoverHandler
{
    public static async Task<Result<HostHandoverPreview>> Handle(
        PreviewHostHandoverQuery query,
        IBookingPageRepository pages,
        PublicBookingHostHandover handover,
        CancellationToken ct
    )
    {
        var page = await pages.GetByIdAsync(query.TenantId, query.PageId, ct);
        if (page is null)
            return Result.Failure<HostHandoverPreview>(BookingPageErrors.NotFound);
        if (page.Hosts.All(h => h.UserId != query.HostUserId))
            return Result.Failure<HostHandoverPreview>(BookingPageErrors.HostNotOnPage);
        return Result.Success(await handover.PreviewAsync(page, query.HostUserId, query.UpcomingPolicy, ct));
    }
}

/// <summary>V2-F7-L02/L03: la ventana de carga y el plazo para reprogramar de la página.</summary>
public static class GetBookingPageHandoverSettingsHandler
{
    public static async Task<Result<BookingPageHandoverSettingsView>> Handle(
        GetBookingPageHandoverSettingsQuery query,
        IBookingPageRepository pages,
        CancellationToken ct
    ) =>
        await pages.GetByIdAsync(query.TenantId, query.PageId, ct) is { } page
            ? Result.Success(Settings(page))
            : Result.Failure<BookingPageHandoverSettingsView>(BookingPageErrors.NotFound);

    internal static BookingPageHandoverSettingsView Settings(BookingPage page) =>
        new(page.LoadWindowDays, page.RescheduleDeadlineHours, page.Version);
}

/// <summary>Cambia los dos ajustes con motivo y la versión leída; la auditoría lleva antes y después.</summary>
public static class ChangeBookingPageHandoverSettingsHandler
{
    public static async Task<Result<BookingPageHandoverSettingsView>> Handle(
        ChangeBookingPageHandoverSettingsCommand command,
        IBookingPageRepository pages,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var changed = await PlatformPages.ChangeAsync(
            pages,
            command.TenantId,
            command.PageId,
            page =>
            {
                if (!BookingPage.IsValidReason(command.Reason))
                    return Result.Failure(BookingPageErrors.ReasonInvalid);
                return command.ExpectedVersion != page.Version
                    ? Result.Failure(BookingPageErrors.StaleVersion)
                    : page.ChangeHandoverSettings(
                        command.LoadWindowDays,
                        command.RescheduleDeadlineHours,
                        command.UserId,
                        DateTime.UtcNow
                    );
            },
            page =>
                PlatformPages.Audit(
                    command.Operator,
                    CalendarOperatorAudit.BookingPageHandoverSettingsChanged,
                    page.Id,
                    new
                    {
                        loadWindowDays = page.LoadWindowDays,
                        rescheduleDeadlineHours = page.RescheduleDeadlineHours,
                    },
                    new
                    {
                        loadWindowDays = command.LoadWindowDays,
                        rescheduleDeadlineHours = command.RescheduleDeadlineHours,
                    },
                    command.Reason
                ),
            unitOfWork,
            bus,
            ct
        );
        if (changed.IsFailure)
            return Result.Failure<BookingPageHandoverSettingsView>(changed.Error);
        var page = await pages.GetByIdAsync(command.TenantId, command.PageId, ct);
        return Result.Success(GetBookingPageHandoverSettingsHandler.Settings(page!));
    }
}

public static class SetHeardAboutOptionsHandler
{
    public static Task<Result<BookingPageAdminView>> Handle(
        SetBookingPageHeardAboutOptionsCommand command,
        IBookingPageRepository pages,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    ) =>
        PlatformPages.ChangeAsync(
            pages,
            command.TenantId,
            command.PageId,
            page => page.SetHeardAboutOptions(command.Options ?? [], command.UserId, DateTime.UtcNow),
            page =>
                PlatformPages.Audit(
                    command.Operator,
                    CalendarOperatorAudit.BookingPageHeardAboutOptionsChanged,
                    page.Id,
                    new { optionCount = page.HeardAboutOptions.Count },
                    new { optionCount = command.Options?.Count ?? 0 }
                ),
            unitOfWork,
            bus,
            ct
        );
}

/// <summary>Enciende la página; antes revisa que el tipo de cita siga sirviendo.</summary>
public static class ActivateBookingPageHandler
{
    public static async Task<Result<BookingPageAdminView>> Handle(
        ActivateBookingPageCommand command,
        IBookingPageRepository pages,
        IAppointmentTypeRepository types,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var page = await pages.GetByIdAsync(command.TenantId, command.PageId, ct);
        if (
            page is not null
            && !BookingPage.IsUsableType(
                await PlatformPages.TypeAsync(types, command.TenantId, page.AppointmentTypeId, ct)
            )
        )
            return Result.Failure<BookingPageAdminView>(BookingPageErrors.TypeNotUsable);

        return await PlatformPages.ChangeAsync(
            pages,
            command.TenantId,
            command.PageId,
            target => target.Activate(command.UserId, DateTime.UtcNow),
            target => PlatformPages.Switch(command.Operator, CalendarOperatorAudit.BookingPageActivated, target, true),
            unitOfWork,
            bus,
            ct
        );
    }
}

/// <summary>Apaga la página: el landing ofrece escribirnos. Las demos ya confirmadas siguen en pie.</summary>
public static class DeactivateBookingPageHandler
{
    public static Task<Result<BookingPageAdminView>> Handle(
        DeactivateBookingPageCommand command,
        IBookingPageRepository pages,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    ) =>
        PlatformPages.ChangeAsync(
            pages,
            command.TenantId,
            command.PageId,
            page =>
            {
                page.Deactivate(command.UserId, DateTime.UtcNow);
                return Result.Success();
            },
            page => PlatformPages.Switch(command.Operator, CalendarOperatorAudit.BookingPageDeactivated, page, false),
            unitOfWork,
            bus,
            ct
        );
}

public static class ListBookingPagesHandler
{
    public static async Task<Result<IReadOnlyList<BookingPageSummary>>> Handle(
        ListBookingPagesQuery query,
        IBookingPageRepository pages,
        CancellationToken ct
    )
    {
        var summaries = new List<BookingPageSummary>();
        foreach (var page in await pages.ListAsync(query.TenantId, ct))
            summaries.Add(
                new BookingPageSummary(
                    page.Id,
                    page.Slug.Value,
                    page.Title.En,
                    page.IsActive,
                    page.ActiveHosts.Count,
                    page.UpdatedAtUtc
                )
            );
        return Result.Success<IReadOnlyList<BookingPageSummary>>(summaries);
    }
}

public static class GetBookingPageHandler
{
    public static async Task<Result<BookingPageAdminView>> Handle(
        GetBookingPageQuery query,
        IBookingPageRepository pages,
        CancellationToken ct
    )
    {
        var page = await pages.GetByIdAsync(query.TenantId, query.PageId, ct);
        return page is null
            ? Result.Failure<BookingPageAdminView>(BookingPageErrors.NotFound)
            : Result.Success(PlatformViews.Page(page));
    }
}

/// <summary>El directorio de páginas para quien trabaja con reservas: lo mínimo para elegir página y anfitrión.</summary>
public static class ListBookingPageDirectoryHandler
{
    public static async Task<Result<IReadOnlyList<BookingPageDirectoryItem>>> Handle(
        ListBookingPageDirectoryQuery query,
        IBookingPageRepository pages,
        CancellationToken ct
    )
    {
        var items = new List<BookingPageDirectoryItem>();
        foreach (var page in await pages.ListAsync(query.TenantId, ct))
            items.Add(
                new BookingPageDirectoryItem(
                    page.Id,
                    page.Title.En,
                    page.IsActive,
                    [
                        .. page
                            .Hosts.OrderBy(h => h.SortOrder)
                            .Select(h => new BookingPageDirectoryHost(h.UserId, h.DisplayName)),
                    ]
                )
            );
        return Result.Success<IReadOnlyList<BookingPageDirectoryItem>>(items);
    }
}
