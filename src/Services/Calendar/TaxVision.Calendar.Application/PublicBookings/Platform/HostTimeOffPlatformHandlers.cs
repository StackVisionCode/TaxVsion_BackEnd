using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Calendar.Application.Availability.Abstractions;
using TaxVision.Calendar.Application.Platform;
using TaxVision.Calendar.Application.PublicBookings.Abstractions;
using TaxVision.Calendar.Domain.Availability;
using TaxVision.Calendar.Domain.PublicBookings;
using Wolverine;

namespace TaxVision.Calendar.Application.PublicBookings.Platform;

// F10: tiempo libre del anfitrión desde su página. Es la ausencia de siempre (BlockedTime), que ya cierra sus
// horarios de demo; aquí se suma el motivo, la auditoría y cuántas demos confirmadas caen dentro.

public sealed record ListBookingPageHostTimeOffQuery(Guid TenantId, Guid PageId, Guid HostUserId);

public sealed record AddBookingPageHostTimeOffCommand(
    Guid TenantId,
    Guid UserId,
    Guid PageId,
    Guid HostUserId,
    DateTime StartUtc,
    DateTime EndUtc,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public sealed record RemoveBookingPageHostTimeOffCommand(
    Guid TenantId,
    Guid UserId,
    Guid PageId,
    Guid HostUserId,
    Guid TimeOffId,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

/// <summary>Un tiempo libre y cuántas demos confirmadas del anfitrión caen dentro (hay que reasignarlas).</summary>
public sealed record HostTimeOffView(Guid Id, DateTime StartUtc, DateTime EndUtc, string? Reason, int DemosInside);

internal static class HostTimeOff
{
    public const int MaxDays = 90;
    public const int ListDaysAhead = 365;

    public static async Task<int> DemosInsideAsync(
        IPublicBookingRepository bookings,
        Guid tenantId,
        Guid hostUserId,
        DateTime startUtc,
        DateTime endUtc,
        CancellationToken ct
    )
    {
        var (_, total) = await bookings.ListAsync(
            new PublicBookingFilter(
                tenantId,
                null,
                startUtc,
                endUtc,
                PublicBookingStatus.Confirmed,
                HostUserId: hostUserId
            ),
            1,
            1,
            ct
        );
        return total;
    }

    public static async Task<HostTimeOffView> ViewAsync(
        IPublicBookingRepository bookings,
        BlockedTime block,
        CancellationToken ct
    ) =>
        new(
            block.Id,
            block.StartUtc,
            block.EndUtc,
            block.Reason,
            await DemosInsideAsync(bookings, block.TenantId, block.UserId, block.StartUtc, block.EndUtc, ct)
        );
}

/// <summary>El tiempo libre que aún no termina, del próximo año, en orden.</summary>
public static class ListBookingPageHostTimeOffHandler
{
    public static async Task<Result<IReadOnlyList<HostTimeOffView>>> Handle(
        ListBookingPageHostTimeOffQuery query,
        IBookingPageRepository pages,
        IAvailabilityRepository availability,
        IPublicBookingRepository bookings,
        CancellationToken ct
    )
    {
        var page = await HostSchedulePages.HostPageAsync(pages, query.TenantId, query.PageId, query.HostUserId, ct);
        if (page.IsFailure)
            return Result.Failure<IReadOnlyList<HostTimeOffView>>(page.Error);

        var now = DateTime.UtcNow;
        var blocks = await availability.ListBlocksAsync(
            query.TenantId,
            query.HostUserId,
            now,
            now.AddDays(HostTimeOff.ListDaysAhead),
            ct
        );
        var views = new List<HostTimeOffView>();
        foreach (var block in blocks.Where(b => b.EndUtc > now).OrderBy(b => b.StartUtc))
            views.Add(await HostTimeOff.ViewAsync(bookings, block, ct));
        return Result.Success<IReadOnlyList<HostTimeOffView>>(views);
    }
}

/// <summary>Suma tiempo libre con motivo y auditoría. Las demos que caen dentro se quedan: la consola avisa.</summary>
public static class AddBookingPageHostTimeOffHandler
{
    public static async Task<Result<HostTimeOffView>> Handle(
        AddBookingPageHostTimeOffCommand command,
        IBookingPageRepository pages,
        IAvailabilityRepository availability,
        IPublicBookingRepository bookings,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var page = await HostSchedulePages.HostPageAsync(
            pages,
            command.TenantId,
            command.PageId,
            command.HostUserId,
            ct
        );
        if (page.IsFailure)
            return Result.Failure<HostTimeOffView>(page.Error);
        if (!BookingPage.IsValidReason(command.Reason) || command.Reason!.Trim().Length > BlockedTime.MaxReasonLength)
            return Result.Failure<HostTimeOffView>(BookingPageErrors.ReasonInvalid);
        var now = DateTime.UtcNow;
        if (
            command.EndUtc <= command.StartUtc
            || command.EndUtc <= now
            || command.EndUtc - command.StartUtc > TimeSpan.FromDays(HostTimeOff.MaxDays)
        )
            return Result.Failure<HostTimeOffView>(BookingPageErrors.TimeOffInvalid);

        var block = BlockedTime.Create(
            command.TenantId,
            command.HostUserId,
            DateTime.SpecifyKind(command.StartUtc, DateTimeKind.Utc),
            DateTime.SpecifyKind(command.EndUtc, DateTimeKind.Utc),
            command.Reason,
            now
        );
        if (block.IsFailure)
            return Result.Failure<HostTimeOffView>(block.Error);

        var view = await HostTimeOff.ViewAsync(bookings, block.Value, ct);
        var audit = PlatformPages.Audit(
            command.Operator,
            CalendarOperatorAudit.BookingPageHostTimeOffAdded,
            command.PageId,
            null,
            new
            {
                userId = command.HostUserId,
                timeOffId = view.Id,
                startUtc = view.StartUtc,
                endUtc = view.EndUtc,
                demosInside = view.DemosInside,
            },
            command.Reason
        );
        if (audit.IsFailure)
            return Result.Failure<HostTimeOffView>(audit.Error);

        availability.AddBlock(block.Value);
        await unitOfWork.SaveChangesAsync(ct);
        await CalendarOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(view);
    }
}

/// <summary>Quita un tiempo libre del anfitrión (solo suyo) con motivo y auditoría; sus horarios vuelven.</summary>
public static class RemoveBookingPageHostTimeOffHandler
{
    public static async Task<Result> Handle(
        RemoveBookingPageHostTimeOffCommand command,
        IBookingPageRepository pages,
        IAvailabilityRepository availability,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var page = await HostSchedulePages.HostPageAsync(
            pages,
            command.TenantId,
            command.PageId,
            command.HostUserId,
            ct
        );
        if (page.IsFailure)
            return Result.Failure(page.Error);
        if (!BookingPage.IsValidReason(command.Reason))
            return Result.Failure(BookingPageErrors.ReasonInvalid);

        var block = await availability.FindBlockAsync(command.TenantId, command.TimeOffId, ct);
        if (block is null || block.UserId != command.HostUserId)
            return Result.Failure(BookingPageErrors.TimeOffNotFound);

        var audit = PlatformPages.Audit(
            command.Operator,
            CalendarOperatorAudit.BookingPageHostTimeOffRemoved,
            command.PageId,
            new
            {
                userId = command.HostUserId,
                timeOffId = block.Id,
                startUtc = block.StartUtc,
                endUtc = block.EndUtc,
            },
            null,
            command.Reason
        );
        if (audit.IsFailure)
            return Result.Failure(audit.Error);

        availability.RemoveBlock(block);
        await unitOfWork.SaveChangesAsync(ct);
        await CalendarOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success();
    }
}
