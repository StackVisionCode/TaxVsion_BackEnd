using System.Security.Cryptography;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Messaging.CalendarIntegrationEvents;
using BuildingBlocks.Messaging.ClientFormsIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Calendar.Application.Appointments.Abstractions;
using TaxVision.Calendar.Application.PublicBookings;
using TaxVision.Calendar.Domain.Appointments;
using TaxVision.Calendar.Domain.PublicBookings;
using TaxVision.Calendar.Domain.Types;
using TaxVision.Calendar.Domain.ValueObjects;
using TaxVision.Calendar.Tests.Domain;
using Xunit;

namespace TaxVision.Calendar.Tests.Application;

/// <summary>
/// Arnés de los anfitriones de demos (V2-F7): una página activa de la plataforma con Ana, Ben y Cy de 9 a 17 en
/// Nueva York, y demos confirmadas por el mismo camino que el visitante.
/// </summary>
internal sealed class DemoHostKit
{
    public const string Reason = "Host changes team next month";
    public static readonly Guid Tenant = PlatformTenant.Id;

    public DemoHostKit()
    {
        Availability.Add(Ana);
        Availability.Add(Ben);
        Availability.Add(Cy);
    }

    public Guid Admin { get; } = Guid.NewGuid();
    public Guid Ana { get; } = new("00000000-0000-0000-0000-00000000000a");
    public Guid Ben { get; } = new("00000000-0000-0000-0000-00000000000b");
    public Guid Cy { get; } = new("00000000-0000-0000-0000-00000000000c");
    public FakeMessageBus Bus { get; } = new();
    public PublicBookingStore Store { get; } = new();
    public InMemoryAppointments Appointments { get; } = new();
    public NineToFiveAvailability Availability { get; } = new();
    public CountingUnitOfWork UnitOfWork { get; } = new();

    public AppointmentType Type { get; } =
        AppointmentType
            .Create(
                Tenant,
                "Product demo",
                TimeSpan.FromMinutes(30),
                "#2563EB",
                DateTime.UtcNow,
                blocksOnConflict: true
            )
            .Value;

    private readonly JsonProtectedPayloadCodec _codec = new(
        new AesGcmRotatingSecretProtector(
            Options.Create(
                new RotatingSecretProtectionOptions
                {
                    MasterKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                    MasterKeyVersion = 1,
                }
            )
        )
    );

    public BookingPage Page => Store.Pages[0];

    /// <summary>La página activa con esos anfitriones en ese orden (SortOrder 0, 1, 2…).</summary>
    public BookingPage ActivePage(params Guid[] hosts)
    {
        var page = BookingPage
            .Create(
                Tenant,
                BookingPageSlug.Create("demo").Value,
                LocalizedText.Create("Book a live demo", null, BookingPage.MaxTitleLength).Value,
                LocalizedText.Create("See it live.", null, BookingPage.MaxDescriptionLength).Value,
                Type,
                Admin,
                DateTime.UtcNow
            )
            .Value;
        var order = 0;
        foreach (var host in hosts)
        {
            var added = page.AddHost(
                BookingPageTests.Host(host, order: order) with
                {
                    MeetingUrl = $"https://zoom.us/j/{order + 1}",
                    NotificationEmail = $"host{order + 1}@taxoffix.io",
                },
                page.Version,
                Admin,
                DateTime.UtcNow
            );
            Assert.True(added.IsSuccess, added.IsFailure ? added.Error.Code : null);
            order++;
        }
        page.SetHeardAboutOptions([BookingPageTests.Option("whatsapp")], Admin, DateTime.UtcNow);
        page.ChangeConsent(
            BookingPageTests.Privacy,
            BookingPageTests.Marketing,
            "2026-11-demo-v1",
            Admin,
            DateTime.UtcNow
        );
        Assert.True(page.Activate(Admin, DateTime.UtcNow).IsSuccess);
        page.ClearDomainEvents();
        Store.Add(page);
        return page;
    }

    /// <summary>Los comienzos que ofrece la página en los próximos 7 días.</summary>
    public async Task<List<DateTime>> SlotsAsync()
    {
        var now = DateTime.UtcNow;
        return [.. await Scheduler().ListStartsAsync(Page, Type, now, now.AddDays(7), now, default)];
    }

    /// <summary>Una demo confirmada con su cita; el anfitrión es el pedido si está libre.</summary>
    public async Task<PublicBooking> ConfirmAsync(Guid host, DateTime slot, string? email = null)
    {
        var issued = PublicBooking
            .Request(
                Tenant,
                Page.Id,
                PublicBookingTests.Data(email ?? $"{Guid.NewGuid():N}@acme-tax.com"),
                slot,
                30,
                host,
                Guid.NewGuid().ToString("N"),
                false,
                10,
                DateTime.UtcNow
            )
            .Value;
        Store.Add(issued.Booking);
        var confirmed = await Scheduler().ConfirmAsync(Page, issued.Booking, DateTime.UtcNow, default);
        Assert.True(confirmed.IsSuccess, confirmed.IsFailure ? confirmed.Error.Code : null);
        Assert.Equal(host, issued.Booking.HostUserId);
        issued.Booking.ClearDomainEvents();
        return issued.Booking;
    }

    public Appointment AppointmentOf(PublicBooking booking) =>
        Appointments.All.Single(a => a.Id == booking.AppointmentId);

    public PublicBookingScheduler Scheduler(IOrganizerScheduleLock? scheduleLock = null) =>
        new(
            Appointments,
            Availability,
            Types(),
            new NoOfficeSchedule(),
            scheduleLock ?? new NoScheduleLock(),
            Store,
            UnitOfWork
        );

    public PublicBookingNotices Notices() => new(Availability, _codec, new FixedCorrelation());

    public PublicBookingHostHandover Handover() => new(Store, Store, Appointments, Scheduler(), Notices(), UnitOfWork);

    public SingleTypeRepository Types() => new(Type);

    /// <summary>El enlace de gestión que viaja cifrado en el aviso, como lo abriría Notification.</summary>
    public string TokenOf(ProtectedPayload payload, PublicBooking booking) =>
        _codec
            .Unprotect<PublicBookingSecretPayload>(
                payload,
                PublicBookingPayloadSchemas.ManagementToken,
                PublicBookingPayloadSchemas.ManagementTokenBinding(Tenant, booking.Id, booking.ManagementTokenVersion)
            )
            .Value;
}
