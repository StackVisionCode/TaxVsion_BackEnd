using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Calendar.Application.Platform;
using TaxVision.Calendar.Application.PublicBookings.Platform;
using TaxVision.Calendar.Domain.PublicBookings;
using TaxVision.Calendar.Tests.Domain;
using TaxVision.Calendar.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Calendar.Tests.Application;

/// <summary>
/// V2-F2-L09: con el sello del operador, cada escritura de la plataforma deja un registro de auditoría sin datos del
/// prospecto ni textos libres; la lista de reservas es una lectura sensible. Sin sello no se registra nada.
/// </summary>
public sealed partial class PublicBookingPlatformTests
{
    private const string AuditReason = "Requested by the sales team lead";
    private static readonly PlatformOperatorStamp Stamp = OperatorStamps.Operator;

    [Fact]
    public async Task Creating_a_page_with_a_stamp_records_it_without_its_texts()
    {
        var created = await CreateBookingPageHandler.Handle(
            new CreateBookingPageCommand(Tenant, _admin, "demo", "Book", "Agenda", "Live", null, _type.Id, Stamp),
            _store,
            Types(),
            _options,
            _unitOfWork,
            _bus,
            default
        );

        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(CalendarOperatorAudit.BookingPageCreated, audit.Action);
        Assert.Equal(CalendarOperatorAudit.BookingPageResource, audit.ResourceType);
        Assert.Equal(created.Value.Id.ToString(), audit.ResourceId);
        Assert.Equal((OperatorStamps.OperatorId, "Calendar"), (audit.OperatorUserId, audit.SourceService));
        Assert.Contains("\"isActive\":false", audit.AfterJson);
        Assert.DoesNotContain("Agenda", audit.AfterJson);
    }

    [Fact]
    public async Task Page_writes_without_a_stamp_record_nothing()
    {
        var page = (await CreateAsync()).Value;
        await SetHostsAsync(page.Id, _ana);
        await ChangeBookingPageRulesHandler.Handle(
            new ChangeBookingPageRulesCommand(Tenant, _admin, page.Id, 120, 45, 10, 15, false, null, [60]),
            _store,
            _unitOfWork,
            _bus,
            default
        );

        OperatorStamps.NoAudit(_bus.Published);
    }

    [Fact]
    public async Task Updating_a_page_records_the_appointment_type_only()
    {
        var page = (await CreateAsync()).Value;

        await UpdateBookingPageHandler.Handle(
            new UpdateBookingPageCommand(Tenant, _admin, page.Id, "demo", "New", null, "Text", null, _type.Id, Stamp),
            _store,
            Types(),
            _unitOfWork,
            _bus,
            default
        );

        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(CalendarOperatorAudit.BookingPageUpdated, audit.Action);
        Assert.Contains($"\"appointmentTypeId\":\"{_type.Id}\"", audit.AfterJson);
        Assert.DoesNotContain("New", audit.AfterJson);
    }

    [Fact]
    public async Task Changing_rules_records_before_and_after()
    {
        var page = (await CreateAsync()).Value;

        await ChangeBookingPageRulesHandler.Handle(
            new ChangeBookingPageRulesCommand(Tenant, _admin, page.Id, 120, 45, 10, 15, false, null, [60, 10], Stamp),
            _store,
            _unitOfWork,
            _bus,
            default
        );

        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(CalendarOperatorAudit.BookingPageRulesChanged, audit.Action);
        Assert.Equal(page.Id.ToString(), audit.ResourceId);
        Assert.Contains($"\"slotStepMinutes\":{page.SlotStepMinutes}", audit.BeforeJson);
        Assert.Contains("\"slotStepMinutes\":15", audit.AfterJson);
        Assert.Contains("\"requireEmailVerification\":false", audit.AfterJson);
        Assert.Contains("\"icsAlarmCount\":2", audit.AfterJson);
    }

    [Fact]
    public async Task Configuring_fields_records_the_modes()
    {
        var page = (await CreateAsync()).Value;

        await ConfigureBookingPageFieldsHandler.Handle(
            new ConfigureBookingPageFieldsCommand(
                Tenant,
                _admin,
                page.Id,
                BookingFieldMode.Hidden,
                BookingFieldMode.Required,
                BookingFieldMode.Optional,
                Stamp
            ),
            _store,
            _unitOfWork,
            _bus,
            default
        );

        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(CalendarOperatorAudit.BookingPageFieldsChanged, audit.Action);
        Assert.Contains("\"officeSizeField\":\"Required\"", audit.AfterJson);
        Assert.Contains("\"phoneField\":", audit.BeforeJson);
    }

    [Fact]
    public async Task Changing_consent_records_the_version_without_the_texts()
    {
        var page = (await CreateAsync()).Value;

        await ChangeBookingPageConsentHandler.Handle(
            new ChangeBookingPageConsentCommand(
                Tenant,
                _admin,
                page.Id,
                "Privacy",
                null,
                "Marketing",
                null,
                "v2",
                Stamp
            ),
            _store,
            _unitOfWork,
            _bus,
            default
        );

        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(CalendarOperatorAudit.BookingPageConsentChanged, audit.Action);
        Assert.Contains("\"consentVersion\":\"v2\"", audit.AfterJson);
        Assert.DoesNotContain("Privacy", audit.AfterJson);
    }

    [Fact]
    public async Task Setting_hosts_records_ids_and_count_without_contacts()
    {
        var page = (await CreateAsync()).Value;

        await SetBookingPageHostsHandler.Handle(
            new SetBookingPageHostsCommand(Tenant, _admin, page.Id, [BookingPageTests.Host(_ana)], Stamp),
            _store,
            _unitOfWork,
            _bus,
            default
        );

        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(CalendarOperatorAudit.BookingPageHostsChanged, audit.Action);
        Assert.Contains("\"hostCount\":0", audit.BeforeJson);
        Assert.Contains("\"hostCount\":1", audit.AfterJson);
        Assert.Contains(_ana.ToString(), audit.AfterJson);
        Assert.DoesNotContain("@", audit.AfterJson);
    }

    [Fact]
    public async Task Setting_heard_about_options_records_the_count()
    {
        var page = (await CreateAsync()).Value;

        await SetHeardAboutOptionsHandler.Handle(
            new SetBookingPageHeardAboutOptionsCommand(
                Tenant,
                _admin,
                page.Id,
                [BookingPageTests.Option("whatsapp"), BookingPageTests.Option("google")],
                Stamp
            ),
            _store,
            _unitOfWork,
            _bus,
            default
        );

        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(CalendarOperatorAudit.BookingPageHeardAboutOptionsChanged, audit.Action);
        Assert.Contains("\"optionCount\":2", audit.AfterJson);
    }

    [Fact]
    public async Task Activating_and_deactivating_record_the_switch()
    {
        await ConfirmedBookingAsync();
        var page = _store.Pages[0];
        Assert.True(page.IsActive);
        _bus.Published.Clear();

        await DeactivateBookingPageHandler.Handle(
            new DeactivateBookingPageCommand(Tenant, _admin, page.Id, Stamp),
            _store,
            _unitOfWork,
            _bus,
            default
        );
        await ActivateBookingPageHandler.Handle(
            new ActivateBookingPageCommand(Tenant, _admin, page.Id, Stamp),
            _store,
            Types(),
            _unitOfWork,
            _bus,
            default
        );

        var audits = _bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>().ToList();
        Assert.Equal(
            [CalendarOperatorAudit.BookingPageDeactivated, CalendarOperatorAudit.BookingPageActivated],
            audits.Select(a => a.Action)
        );
        Assert.Contains("\"isActive\":false", audits[0].AfterJson);
        Assert.Contains("\"isActive\":true", audits[1].AfterJson);
    }

    [Fact]
    public async Task Cancelling_a_demo_records_the_status_and_reason_without_the_prospect()
    {
        var booking = await ConfirmedBookingAsync();
        _bus.Published.Clear();

        await StaffCancelPublicBookingHandler.Handle(
            new StaffCancelPublicBookingCommand(Tenant, _admin, booking.Id, AuditReason, Stamp),
            _store,
            _store,
            _appointments,
            _unitOfWork,
            _bus,
            default
        );

        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(CalendarOperatorAudit.PublicBookingCancelled, audit.Action);
        Assert.Equal(CalendarOperatorAudit.PublicBookingResource, audit.ResourceType);
        Assert.Equal(booking.Id.ToString(), audit.ResourceId);
        Assert.Equal(AuditReason, audit.Reason);
        Assert.Contains("\"status\":\"Confirmed\"", audit.BeforeJson);
        Assert.Contains("\"status\":\"Cancelled\"", audit.AfterJson);
        Assert.DoesNotContain("Jane", audit.AfterJson + audit.BeforeJson);
    }

    [Fact]
    public async Task Cancelling_a_demo_without_a_stamp_records_nothing()
    {
        var booking = await ConfirmedBookingAsync();
        _bus.Published.Clear();

        await StaffCancelPublicBookingHandler.Handle(
            new StaffCancelPublicBookingCommand(Tenant, _admin, booking.Id, AuditReason),
            _store,
            _store,
            _appointments,
            _unitOfWork,
            _bus,
            default
        );

        OperatorStamps.NoAudit(_bus.Published);
    }

    [Fact]
    public async Task Moving_a_demo_records_the_old_and_new_slot()
    {
        var booking = await ConfirmedBookingAsync();
        var previous = booking.SlotStartUtc;
        var later = (await SlotsAsync())[3];
        _bus.Published.Clear();

        await StaffReschedulePublicBookingHandler.Handle(
            new StaffReschedulePublicBookingCommand(Tenant, _admin, booking.Id, later, AuditReason, Stamp),
            _store,
            _store,
            _appointments,
            Scheduler(),
            Notices(),
            _unitOfWork,
            _bus,
            default
        );

        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(CalendarOperatorAudit.PublicBookingRescheduled, audit.Action);
        Assert.Contains($"\"slotStartUtc\":\"{previous:yyyy-MM-ddTHH:mm:ss}", audit.BeforeJson);
        Assert.Contains($"\"slotStartUtc\":\"{later:yyyy-MM-ddTHH:mm:ss}", audit.AfterJson);
        Assert.Equal(AuditReason, audit.Reason);
    }

    [Fact]
    public async Task Marking_the_outcome_records_it()
    {
        var page = (await CreateAsync()).Value;
        var past = DateTime.UtcNow.AddHours(-3);
        var issued = PublicBooking
            .Request(Tenant, page.Id, PublicBookingTests.Data(), past.AddHours(1), 30, _ana, "key-9", false, 10, past)
            .Value;
        Assert.True(issued.Booking.Confirm(_ana, Guid.NewGuid(), past.AddMinutes(1)).IsSuccess);
        _store.Add(issued.Booking);

        var marked = await MarkPublicBookingOutcomeHandler.Handle(
            new MarkPublicBookingOutcomeCommand(Tenant, _admin, issued.Booking.Id, PublicBookingOutcome.NoShow, Stamp),
            _store,
            _store,
            _unitOfWork,
            _bus,
            default
        );

        Assert.True(marked.IsSuccess, marked.IsFailure ? marked.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(CalendarOperatorAudit.PublicBookingOutcomeMarked, audit.Action);
        Assert.Contains("\"status\":\"Confirmed\"", audit.BeforeJson);
        Assert.Contains("\"outcome\":\"NoShow\"", audit.AfterJson);
    }

    [Fact]
    public async Task A_rejected_outcome_records_nothing()
    {
        var booking = await ConfirmedBookingAsync();
        _bus.Published.Clear();

        await MarkPublicBookingOutcomeHandler.Handle(
            new MarkPublicBookingOutcomeCommand(Tenant, _admin, booking.Id, PublicBookingOutcome.Completed, Stamp),
            _store,
            _store,
            _unitOfWork,
            _bus,
            default
        );

        OperatorStamps.NoAudit(_bus.Published);
    }

    [Fact]
    public async Task Listing_bookings_is_a_sensitive_read_with_the_row_count()
    {
        await ConfirmedBookingAsync();
        var page = _store.Pages[0];
        _bus.Published.Clear();
        var saves = _unitOfWork.Saves;
        var from = DateTime.UtcNow.AddDays(-1);

        var list = await ListPublicBookingsHandler.Handle(
            new ListPublicBookingsQuery(Tenant, page.Id, from, from.AddDays(30), null, null, null, Operator: Stamp),
            _store,
            _store,
            _unitOfWork,
            _bus,
            default
        );

        Assert.Single(list.Value.Items);
        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.True(audit.IsSensitiveRead);
        Assert.Equal(CalendarOperatorAudit.PublicBookingsViewed, audit.Action);
        Assert.Equal(page.Id.ToString(), audit.ResourceId);
        Assert.Contains("\"rows\":1", audit.AfterJson);
        Assert.DoesNotContain("Jane", audit.AfterJson);
        Assert.DoesNotContain("acme", audit.AfterJson, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(saves + 1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task Listing_bookings_without_a_stamp_records_nothing()
    {
        await ConfirmedBookingAsync();
        _bus.Published.Clear();
        var saves = _unitOfWork.Saves;
        var from = DateTime.UtcNow.AddDays(-1);

        await ListPublicBookingsHandler.Handle(
            new ListPublicBookingsQuery(Tenant, _store.Pages[0].Id, from, from.AddDays(30), null, null, null),
            _store,
            _store,
            _unitOfWork,
            _bus,
            default
        );

        OperatorStamps.NoAudit(_bus.Published);
        Assert.Equal(saves, _unitOfWork.Saves);
    }
}
