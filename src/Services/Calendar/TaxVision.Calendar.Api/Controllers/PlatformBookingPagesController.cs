using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Calendar.Api.Idempotency;
using TaxVision.Calendar.Api.Requests;
using TaxVision.Calendar.Application.Availability;
using TaxVision.Calendar.Application.PublicBookings;
using TaxVision.Calendar.Application.PublicBookings.Platform;
using TaxVision.Calendar.Domain.PublicBookings;
using Wolverine;

namespace TaxVision.Calendar.Api.Controllers;

/// <summary>
/// Las páginas públicas de reservas y sus demos, solo para la plataforma. La UI irá en el futuro admin panel;
/// mientras tanto se usa con la colección de Postman. El tenant es el del token: no viaja en la petición.
/// Toda escritura respeta <c>Idempotency-Key</c> si viene.
/// </summary>
[ApiController]
[Route("calendar/platform")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformBookingPagesController(IMessageBus bus) : ControllerBase
{
    private const string ReadLimit = "calendar.f.read";
    private const string WriteLimit = "calendar.g.update";
    private const int MyDemosDefaultDays = 30;

    [HttpGet("booking-pages")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(ReadLimit)]
    public Task<IActionResult> List(CancellationToken ct) =>
        Run<IReadOnlyList<BookingPageSummary>>((tenant, _) => new ListBookingPagesQuery(tenant), ct);

    /// <summary>Para elegir página y anfitrión con solo la lectura de reservas: sin configuración ni visitantes.</summary>
    [HttpGet("booking-pages/directory")]
    [HasPermission(PlatformPermissions.DemosBookingsRead)]
    [RateLimit(ReadLimit)]
    public Task<IActionResult> Directory(CancellationToken ct) =>
        Run<IReadOnlyList<BookingPageDirectoryItem>>((tenant, _) => new ListBookingPageDirectoryQuery(tenant), ct);

    [HttpGet("booking-pages/{id:guid}")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(ReadLimit)]
    public Task<IActionResult> Get(Guid id, CancellationToken ct) =>
        Run<BookingPageAdminView>((tenant, _) => new GetBookingPageQuery(tenant, id), ct);

    [HttpPost("booking-pages")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(WriteLimit)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    public Task<IActionResult> Create([FromBody] BookingPageRequest request, CancellationToken ct) =>
        Run<BookingPageAdminView>(
            (tenant, user) =>
                new CreateBookingPageCommand(
                    tenant,
                    user,
                    request.Slug,
                    request.TitleEn,
                    request.TitleEs,
                    request.DescriptionEn,
                    request.DescriptionEs,
                    request.AppointmentTypeId,
                    HttpContext.GetPlatformOperatorStamp()
                ),
            ct
        );

    [HttpPut("booking-pages/{id:guid}")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(WriteLimit)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    public Task<IActionResult> Update(Guid id, [FromBody] BookingPageRequest request, CancellationToken ct) =>
        Run<BookingPageAdminView>(
            (tenant, user) =>
                new UpdateBookingPageCommand(
                    tenant,
                    user,
                    id,
                    request.Slug,
                    request.TitleEn,
                    request.TitleEs,
                    request.DescriptionEn,
                    request.DescriptionEs,
                    request.AppointmentTypeId,
                    HttpContext.GetPlatformOperatorStamp()
                ),
            ct
        );

    [HttpPut("booking-pages/{id:guid}/rules")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(WriteLimit)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    public Task<IActionResult> Rules(Guid id, [FromBody] BookingPageRulesRequest request, CancellationToken ct) =>
        Run<BookingPageAdminView>(
            (tenant, user) =>
                new ChangeBookingPageRulesCommand(
                    tenant,
                    user,
                    id,
                    request.MinNoticeMinutes,
                    request.MaxDaysAhead,
                    request.BufferMinutes,
                    request.SlotStepMinutes,
                    request.RequireEmailVerification,
                    request.ReminderHoursBefore,
                    request.IcsAlarmMinutes ?? [],
                    HttpContext.GetPlatformOperatorStamp()
                ),
            ct
        );

    [HttpPut("booking-pages/{id:guid}/fields")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(WriteLimit)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    public Task<IActionResult> Fields(Guid id, [FromBody] BookingPageFieldsRequest request, CancellationToken ct) =>
        Run<BookingPageAdminView>(
            (tenant, user) =>
                new ConfigureBookingPageFieldsCommand(
                    tenant,
                    user,
                    id,
                    request.PhoneField,
                    request.OfficeSizeField,
                    request.InterestField,
                    HttpContext.GetPlatformOperatorStamp()
                ),
            ct
        );

    [HttpPut("booking-pages/{id:guid}/consent")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(WriteLimit)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    public Task<IActionResult> Consent(Guid id, [FromBody] BookingPageConsentRequest request, CancellationToken ct) =>
        Run<BookingPageAdminView>(
            (tenant, user) =>
                new ChangeBookingPageConsentCommand(
                    tenant,
                    user,
                    id,
                    request.PrivacyNoticeEn,
                    request.PrivacyNoticeEs,
                    request.MarketingConsentEn,
                    request.MarketingConsentEs,
                    request.ConsentVersion,
                    HttpContext.GetPlatformOperatorStamp()
                ),
            ct
        );

    [HttpPut("booking-pages/{id:guid}/hosts")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(WriteLimit)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    public async Task<IActionResult> Hosts(Guid id, [FromBody] BookingPageHostsRequest request, CancellationToken ct)
    {
        // Auth se consulta en un paso aparte y sin base: la llamada HTTP no retiene la transacción del guardado.
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Forbid();
        var hosts = request.Hosts ?? [];
        var userIds = new List<Guid>(hosts.Count);
        foreach (var host in hosts)
            userIds.Add(host.UserId);
        var verified = await bus.InvokeAsync<Result>(new VerifyPlatformHostsQuery(tenantId, userIds), ct);
        if (verified.IsFailure)
            return StatusCode(StatusOf(verified.Error), new { verified.Error.Code, verified.Error.Message });

        return await Run<BookingPageAdminView>(
            (tenant, user) =>
                new SetBookingPageHostsCommand(tenant, user, id, hosts, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
    }

    /// <summary>V2-F7-L01: suma un anfitrión; antes Auth confirma que es un operador activo (sin base).</summary>
    [HttpPost("booking-pages/{id:guid}/hosts")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(WriteLimit)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    public async Task<IActionResult> AddHost(
        Guid id,
        [FromBody] BookingPageHostAddRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Forbid();
        var verified = await bus.InvokeAsync<Result>(new VerifyPlatformHostsQuery(tenantId, [request.UserId]), ct);
        if (verified.IsFailure)
            return StatusCode(StatusOf(verified.Error), new { verified.Error.Code, verified.Error.Message });

        return await Run<BookingPageAdminView>(
            (tenant, user) =>
                new AddBookingPageHostCommand(
                    tenant,
                    user,
                    id,
                    new BookingPageHostInput(
                        request.UserId,
                        request.DisplayName,
                        request.NotificationEmail,
                        request.MeetingUrl,
                        request.SortOrder,
                        true,
                        request.TimeZoneId
                    ),
                    request.Reason,
                    request.ExpectedVersion,
                    HttpContext.GetPlatformOperatorStamp()
                ),
            ct
        );
    }

    [HttpPut("booking-pages/{id:guid}/hosts/{userId:guid}")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(WriteLimit)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    public Task<IActionResult> UpdateHost(
        Guid id,
        Guid userId,
        [FromBody] BookingPageHostUpdateRequest request,
        CancellationToken ct
    ) =>
        Run<BookingPageAdminView>(
            (tenant, user) =>
                new UpdateBookingPageHostCommand(
                    tenant,
                    user,
                    id,
                    new BookingPageHostInput(
                        userId,
                        request.DisplayName,
                        request.NotificationEmail,
                        request.MeetingUrl,
                        request.SortOrder,
                        true,
                        request.TimeZoneId
                    ),
                    request.Reason,
                    request.ExpectedVersion,
                    HttpContext.GetPlatformOperatorStamp()
                ),
            ct
        );

    /// <summary>Quita al anfitrión de la página y traspasa sus demos futuras de esa página.</summary>
    [HttpPost("booking-pages/{id:guid}/hosts/{userId:guid}/remove")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit(WriteLimit)]
    [AdminIdempotent]
    public Task<IActionResult> RemoveHost(
        Guid id,
        Guid userId,
        [FromBody] BookingPageHostRemoveRequest request,
        CancellationToken ct
    ) =>
        Run<BookingPageHostHandoverResponse>(
            (tenant, user) =>
                new RemoveBookingPageHostCommand(
                    tenant,
                    user,
                    id,
                    userId,
                    request.Reason,
                    request.UpcomingPolicy,
                    request.ExpectedVersion,
                    HttpContext.GetPlatformOperatorStamp()
                ),
            ct
        );

    /// <summary>V2-F7-L04: pausa al anfitrión; sus demos futuras se traspasan (por defecto) o se quedan con él.</summary>
    [HttpPost("booking-pages/{id:guid}/hosts/{userId:guid}/pause")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit(WriteLimit)]
    [AdminIdempotent]
    public Task<IActionResult> PauseHost(
        Guid id,
        Guid userId,
        [FromBody] BookingPageHostPauseRequest request,
        CancellationToken ct
    ) =>
        Run<BookingPageHostHandoverResponse>(
            (tenant, user) =>
                new PauseBookingPageHostCommand(
                    tenant,
                    user,
                    id,
                    userId,
                    request.Reason,
                    request.ResumeAtUtc,
                    request.UpcomingPolicy,
                    request.ExpectedVersion,
                    HttpContext.GetPlatformOperatorStamp()
                ),
            ct
        );

    [HttpPost("booking-pages/{id:guid}/hosts/{userId:guid}/resume")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(WriteLimit)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    public Task<IActionResult> ResumeHost(
        Guid id,
        Guid userId,
        [FromBody] BookingPageHostResumeRequest request,
        CancellationToken ct
    ) =>
        Run<BookingPageAdminView>(
            (tenant, user) =>
                new ResumeBookingPageHostCommand(
                    tenant,
                    user,
                    id,
                    userId,
                    request.Reason,
                    request.ExpectedVersion,
                    HttpContext.GetPlatformOperatorStamp()
                ),
            ct
        );

    /// <summary>V2-F7-L06: el horario semanal del anfitrión (el mismo de Calendar), solo si es anfitrión de la página.</summary>
    [HttpGet("booking-pages/{id:guid}/hosts/{userId:guid}/availability")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(ReadLimit)]
    public Task<IActionResult> HostAvailability(Guid id, Guid userId, CancellationToken ct) =>
        Run<IReadOnlyList<AvailabilityRuleResponse>>(
            (tenant, _) => new GetBookingPageHostAvailabilityQuery(tenant, id, userId),
            ct
        );

    [HttpPut("booking-pages/{id:guid}/hosts/{userId:guid}/availability")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(WriteLimit)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    public async Task<IActionResult> ChangeHostAvailability(
        Guid id,
        Guid userId,
        [FromBody] BookingPageHostAvailabilityRequest request,
        CancellationToken ct
    )
    {
        var rules = new List<AvailabilityRuleInput>();
        foreach (var rule in request.Rules ?? [])
        {
            if (
                !AvailabilityManagementController.TryTime(rule.StartTime, out var start)
                || !AvailabilityManagementController.TryTime(rule.EndTime, out var end)
            )
                return BadRequest(AvailabilityManagementController.TimeInvalid);
            rules.Add(new AvailabilityRuleInput(rule.DaysMask, start, end, rule.TimeZoneId));
        }
        return await Run<IReadOnlyList<AvailabilityRuleResponse>>(
            (tenant, user) =>
                new ChangeBookingPageHostAvailabilityCommand(
                    tenant,
                    user,
                    id,
                    userId,
                    rules,
                    request.Reason,
                    HttpContext.GetPlatformOperatorStamp()
                ),
            ct
        );
    }

    /// <summary>F10: el tiempo libre del anfitrión que aún no termina, con las demos confirmadas que caen dentro.</summary>
    [HttpGet("booking-pages/{id:guid}/hosts/{userId:guid}/time-off")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(ReadLimit)]
    public Task<IActionResult> HostTimeOff(Guid id, Guid userId, CancellationToken ct) =>
        Run<IReadOnlyList<HostTimeOffView>>((tenant, _) => new ListBookingPageHostTimeOffQuery(tenant, id, userId), ct);

    [HttpPost("booking-pages/{id:guid}/hosts/{userId:guid}/time-off")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(WriteLimit)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    public Task<IActionResult> AddHostTimeOff(
        Guid id,
        Guid userId,
        [FromBody] BookingPageHostTimeOffRequest request,
        CancellationToken ct
    ) =>
        Run<HostTimeOffView>(
            (tenant, user) =>
                new AddBookingPageHostTimeOffCommand(
                    tenant,
                    user,
                    id,
                    userId,
                    AsUtc(request.StartUtc),
                    AsUtc(request.EndUtc),
                    request.Reason,
                    HttpContext.GetPlatformOperatorStamp()
                ),
            ct
        );

    [HttpPost("booking-pages/{id:guid}/hosts/{userId:guid}/time-off/{timeOffId:guid}/remove")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(WriteLimit)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    public async Task<IActionResult> RemoveHostTimeOff(
        Guid id,
        Guid userId,
        Guid timeOffId,
        [FromBody] BookingPageHostTimeOffRemoveRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var actingUserId))
            return Forbid();
        var result = await bus.InvokeAsync<Result>(
            new RemoveBookingPageHostTimeOffCommand(
                tenantId,
                actingUserId,
                id,
                userId,
                timeOffId,
                request.Reason,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess
            ? NoContent()
            : StatusCode(StatusOf(result.Error), new { result.Error.Code, result.Error.Message });
    }

    /// <summary>V2-F7-L06: libre y ocupado de cada anfitrión en el rango (máximo 31 días), sin datos del visitante.</summary>
    [HttpGet("booking-pages/{id:guid}/hosts/schedule")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(ReadLimit)]
    public Task<IActionResult> HostSchedule(
        Guid id,
        [FromQuery] DateTime from,
        [FromQuery] DateTime to,
        CancellationToken ct
    ) =>
        Run<BookingPageHostScheduleView>(
            (tenant, _) => new GetBookingPageHostScheduleQuery(tenant, id, AsUtc(from), AsUtc(to)),
            ct
        );

    /// <summary>
    /// V2-F7-L03: qué pasaría con las demos futuras del anfitrión en esta página al quitarlo o pausarlo. Solo lee:
    /// es POST por el cuerpo, no escribe ni audita.
    /// </summary>
    [HttpPost("booking-pages/{id:guid}/hosts/{userId:guid}/handover/preview")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(ReadLimit)]
    public Task<IActionResult> PreviewHandover(
        Guid id,
        Guid userId,
        [FromBody] HostHandoverPreviewRequest request,
        CancellationToken ct
    ) =>
        Run<HostHandoverPreview>(
            (tenant, _) => new PreviewHostHandoverQuery(tenant, id, userId, request.UpcomingPolicy),
            ct
        );

    /// <summary>V2-F7-L02/L03: la ventana de carga del reparto y el plazo para reprogramar.</summary>
    [HttpGet("booking-pages/{id:guid}/handover-settings")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(ReadLimit)]
    public Task<IActionResult> HandoverSettings(Guid id, CancellationToken ct) =>
        Run<BookingPageHandoverSettingsView>((tenant, _) => new GetBookingPageHandoverSettingsQuery(tenant, id), ct);

    [HttpPut("booking-pages/{id:guid}/handover-settings")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit(WriteLimit)]
    [AdminIdempotent]
    public Task<IActionResult> ChangeHandoverSettings(
        Guid id,
        [FromBody] BookingPageHandoverSettingsRequest request,
        CancellationToken ct
    ) =>
        Run<BookingPageHandoverSettingsView>(
            (tenant, user) =>
                new ChangeBookingPageHandoverSettingsCommand(
                    tenant,
                    user,
                    id,
                    request.LoadWindowDays,
                    request.RescheduleDeadlineHours,
                    request.Reason,
                    request.ExpectedVersion,
                    HttpContext.GetPlatformOperatorStamp()
                ),
            ct
        );

    [HttpPut("booking-pages/{id:guid}/heard-about-options")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(WriteLimit)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    public Task<IActionResult> HeardAboutOptions(
        Guid id,
        [FromBody] BookingPageHeardAboutOptionsRequest request,
        CancellationToken ct
    ) =>
        Run<BookingPageAdminView>(
            (tenant, user) =>
                new SetBookingPageHeardAboutOptionsCommand(
                    tenant,
                    user,
                    id,
                    request.Options ?? [],
                    HttpContext.GetPlatformOperatorStamp()
                ),
            ct
        );

    [HttpPost("booking-pages/{id:guid}/activate")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(WriteLimit)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    public Task<IActionResult> Activate(Guid id, CancellationToken ct) =>
        Run<BookingPageAdminView>(
            (tenant, user) => new ActivateBookingPageCommand(tenant, user, id, HttpContext.GetPlatformOperatorStamp()),
            ct
        );

    [HttpPost("booking-pages/{id:guid}/deactivate")]
    [HasPermission(PlatformPermissions.DemosManage)]
    [RateLimit(WriteLimit)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    public Task<IActionResult> Deactivate(Guid id, CancellationToken ct) =>
        Run<BookingPageAdminView>(
            (tenant, user) =>
                new DeactivateBookingPageCommand(tenant, user, id, HttpContext.GetPlatformOperatorStamp()),
            ct
        );

    [HttpGet("booking-pages/{id:guid}/bookings")]
    [HasPermission(PlatformPermissions.DemosBookingsRead)]
    [RateLimit(ReadLimit)]
    public Task<IActionResult> Bookings(
        Guid id,
        [FromQuery] DateTime from,
        [FromQuery] DateTime to,
        [FromQuery] PublicBookingStatus? status,
        [FromQuery] string? heardAbout,
        [FromQuery] BookingEntrySource? source,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        [FromQuery] Guid? hostUserId = null
    ) =>
        Run<PublicBookingListResponse>(
            (tenant, _) =>
                new ListPublicBookingsQuery(
                    tenant,
                    id,
                    AsUtc(from),
                    AsUtc(to),
                    status,
                    heardAbout,
                    source,
                    page,
                    pageSize,
                    HttpContext.GetPlatformOperatorStamp(),
                    hostUserId
                ),
            ct
        );

    /// <summary>
    /// V2-F7-L07: las demos del usuario del token en todas las páginas. Sin rango: desde ahora y 30 días.
    /// </summary>
    [HttpGet("my-demos")]
    [HasPermission(PlatformPermissions.DemosHost)]
    [RateLimit(ReadLimit)]
    public Task<IActionResult> MyDemos(
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] PublicBookingStatus? status,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50
    )
    {
        var fromUtc = from is { } start ? AsUtc(start) : DateTime.UtcNow;
        var toUtc = to is { } end ? AsUtc(end) : fromUtc.AddDays(MyDemosDefaultDays);
        return Run<PublicBookingListResponse>(
            (tenant, user) =>
                new ListMyDemosQuery(
                    tenant,
                    user,
                    fromUtc,
                    toUtc,
                    status,
                    page,
                    pageSize,
                    HttpContext.GetPlatformOperatorStamp()
                ),
            ct
        );
    }

    [HttpGet("booking-pages/{id:guid}/bookings/summary")]
    [HasPermission(PlatformPermissions.DemosBookingsRead)]
    [RateLimit(ReadLimit)]
    public Task<IActionResult> Summary(
        Guid id,
        [FromQuery] DateTime from,
        [FromQuery] DateTime to,
        CancellationToken ct
    ) =>
        Run<PublicBookingSummaryResponse>(
            (tenant, _) => new GetPublicBookingSummaryQuery(tenant, id, AsUtc(from), AsUtc(to)),
            ct
        );

    /// <summary>Los anfitriones libres a la hora de la demo (sin el actual ni los pausados), para reasignar.</summary>
    /// <summary>F10: horas libres de la página para mover la demo (las del visitante), los próximos 14 días.</summary>
    [HttpGet("bookings/{bookingId:guid}/reschedule-options")]
    [HasPermission(PlatformPermissions.DemosBookingsManage)]
    [RateLimit(ReadLimit)]
    public Task<IActionResult> RescheduleOptions(Guid bookingId, CancellationToken ct) =>
        Run<IReadOnlyList<DateTime>>((tenant, _) => new ListRescheduleOptionsQuery(tenant, bookingId), ct);

    [HttpGet("bookings/{bookingId:guid}/reassign-candidates")]
    [HasPermission(PlatformPermissions.DemosBookingsManage)]
    [RateLimit(ReadLimit)]
    public Task<IActionResult> ReassignCandidates(Guid bookingId, CancellationToken ct) =>
        Run<IReadOnlyList<ReassignCandidateView>>(
            (tenant, _) => new ListReassignCandidatesQuery(tenant, bookingId),
            ct
        );

    [HttpPost("bookings/{bookingId:guid}/cancel")]
    [HasPermission(PlatformPermissions.DemosBookingsManage)]
    [RateLimit(WriteLimit)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    public Task<IActionResult> CancelBooking(
        Guid bookingId,
        [FromBody] StaffCancelPublicBookingRequest request,
        CancellationToken ct
    ) =>
        Run<PublicBookingAdminItem>(
            (tenant, user) =>
                new StaffCancelPublicBookingCommand(
                    tenant,
                    user,
                    bookingId,
                    request.Reason,
                    HttpContext.GetPlatformOperatorStamp()
                ),
            ct
        );

    [HttpPost("bookings/{bookingId:guid}/reschedule")]
    [HasPermission(PlatformPermissions.DemosBookingsManage)]
    [RateLimit(WriteLimit)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    public Task<IActionResult> RescheduleBooking(
        Guid bookingId,
        [FromBody] StaffReschedulePublicBookingRequest request,
        CancellationToken ct
    ) =>
        Run<PublicBookingAdminItem>(
            (tenant, user) =>
                new StaffReschedulePublicBookingCommand(
                    tenant,
                    user,
                    bookingId,
                    AsUtc(request.SlotStartUtc),
                    request.Reason,
                    HttpContext.GetPlatformOperatorStamp()
                ),
            ct
        );

    /// <summary>V2-F7-L05: la demo pasa a otro anfitrión libre a la misma hora.</summary>
    [HttpPost("bookings/{bookingId:guid}/reassign")]
    [HasPermission(PlatformPermissions.DemosBookingsManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit(WriteLimit)]
    [AdminIdempotent]
    public Task<IActionResult> ReassignBooking(
        Guid bookingId,
        [FromBody] ReassignPublicBookingRequest request,
        CancellationToken ct
    ) =>
        Run<PublicBookingAdminItem>(
            (tenant, user) =>
                new ReassignPublicBookingCommand(
                    tenant,
                    user,
                    bookingId,
                    request.ToHostUserId,
                    request.Reason,
                    HttpContext.GetPlatformOperatorStamp()
                ),
            ct
        );

    [HttpPost("bookings/{bookingId:guid}/outcome")]
    [HasPermission(PlatformPermissions.DemosBookingsManage)]
    [RateLimit(WriteLimit)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    public Task<IActionResult> Outcome(
        Guid bookingId,
        [FromBody] PublicBookingOutcomeRequest request,
        CancellationToken ct
    ) =>
        Run<PublicBookingAdminItem>(
            (tenant, user) =>
                new MarkPublicBookingOutcomeCommand(
                    tenant,
                    user,
                    bookingId,
                    request.Outcome,
                    HttpContext.GetPlatformOperatorStamp()
                ),
            ct
        );

    /// <summary>Tenant y usuario del token → mensaje → respuesta con código de error estable.</summary>
    private async Task<IActionResult> Run<T>(Func<Guid, Guid, object> message, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Forbid();

        var result = await bus.InvokeAsync<Result<T>>(message(tenantId, userId), ct);
        return result.IsSuccess
            ? Ok(result.Value)
            : StatusCode(StatusOf(result.Error), new { result.Error.Code, result.Error.Message });
    }

    public static int StatusOf(Error error)
    {
        if (
            error == BookingPageErrors.NotFound
            || error == PublicBookingErrors.NotFound
            || error == BookingPageErrors.HostNotOnPage
            || error == BookingPageErrors.TimeOffNotFound
        )
            return StatusCodes.Status404NotFound;
        if (
            error == BookingPageErrors.SlugTaken
            || error == BookingPageErrors.StaleVersion
            || error == PublicBookingErrors.SlotTaken
            || error == PublicBookingErrors.AlreadyHappened
            || error == PublicBookingErrors.NotConfirmed
            || error == PublicBookingErrors.NotFinishedYet
        )
            return StatusCodes.Status409Conflict;
        return error == BookingPageErrors.TenantNotAllowed
            ? StatusCodes.Status403Forbidden
            : StatusCodes.Status400BadRequest;
    }

    private static DateTime AsUtc(DateTime value) =>
        value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
}
