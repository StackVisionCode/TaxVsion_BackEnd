using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.Extensions.Logging;
using TaxVision.Notes.Api.Controllers;
using TaxVision.Notes.Application.Notes.Exports;
using TaxVision.Notes.Domain.Notes;
using TaxVision.Notes.Domain.ValueObjects;
using Xunit;

namespace TaxVision.Notes.Tests.Application;

/// <summary>CP-08 (D-45): exportación de las notas de la oficina con la misma regla por nota que la app.</summary>
public sealed class ExportOfficeNotesHandlerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid AdminId = Guid.NewGuid();
    private static readonly Guid CustomerId = Guid.NewGuid();

    [Fact]
    public async Task Exports_team_notes_with_the_customer_name()
    {
        var note = NewNote(
            Guid.NewGuid(),
            NoteVisibility.Team,
            NoteReference.Create(NoteTargetType.Customer, CustomerId).Value
        );
        var logger = new CapturingLogger();

        var result = await ExportAsync([note], canViewAll: false, logger);

        Assert.True(result.IsSuccess);
        Assert.Equal(["notes.csv", "note-attachments.csv"], result.Value.Tables.Select(table => table.EntryName));
        var row = Assert.Single(result.Value.Tables[0].Rows);
        Assert.Contains("Ana Pérez", row);
        Assert.Contains("<p>Call back</p>", row);
        Assert.Contains("granted, 1 rows", Assert.Single(logger.Messages));
    }

    [Fact]
    public async Task Private_notes_of_others_need_view_all()
    {
        var note = NewNote(
            Guid.NewGuid(),
            NoteVisibility.Private,
            NoteReference.Create(NoteTargetType.None, null).Value
        );

        var without = await ExportAsync([note], canViewAll: false, new CapturingLogger());
        var with = await ExportAsync([note], canViewAll: true, new CapturingLogger());

        Assert.Empty(without.Value.Tables[0].Rows);
        Assert.Single(with.Value.Tables[0].Rows);
    }

    [Fact]
    public void Only_the_tenant_admin_exports_and_the_route_is_for_closed_offices()
    {
        var action = typeof(NotesExportsController).GetMethod(nameof(NotesExportsController.Notes))!;

        Assert.NotNull(action.GetCustomAttribute<ClosedTenantExportRouteAttribute>());
        Assert.Equal("notes.i.office_export", action.GetCustomAttribute<RateLimitAttribute>()?.PolicyName);
        Assert.NotNull(typeof(NotesExportsController).GetCustomAttribute<DenyPlatformAdminAttribute>());
        Assert.Equal(
            [ActorType.TenantAdmin],
            typeof(NotesExportsController).GetCustomAttribute<AllowActorTypesAttribute>()!.ActorTypes
        );
    }

    private static Note NewNote(Guid authorId, NoteVisibility visibility, NoteReference reference) =>
        Note.Create(
            TenantId,
            authorId,
            NoteContent.Create("<p>Call back</p>").Value,
            reference,
            visibility,
            null,
            DateTime.UtcNow
        ).Value;

    private static Task<BuildingBlocks.Results.Result<BuildingBlocks.Common.OfficeDataExport>> ExportAsync(
        IReadOnlyList<Note> notes,
        bool canViewAll,
        CapturingLogger logger
    ) =>
        ExportOfficeNotesHandler.Handle(
            new ExportOfficeNotesQuery(TenantId, AdminId, canViewAll, "corr-1"),
            new FakeReader(notes),
            logger,
            CancellationToken.None
        );

    private sealed class FakeReader(IReadOnlyList<Note> notes) : INoteOfficeExportReader
    {
        public Task<int> CountAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(notes.Count);

        public Task<IReadOnlyList<Note>> ReadPageAsync(
            Guid tenantId,
            int pageIndex,
            int pageSize,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<Note>>([.. notes.Skip(pageIndex * pageSize).Take(pageSize)]);

        public Task<IReadOnlyDictionary<Guid, string>> CustomerNamesAsync(
            Guid tenantId,
            CancellationToken ct = default
        ) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(
                new Dictionary<Guid, string> { [CustomerId] = "Ana Pérez" }
            );
    }

    private sealed class CapturingLogger : ILogger<ExportOfficeNotesQuery>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        ) => Messages.Add(formatter(state, exception));
    }
}
