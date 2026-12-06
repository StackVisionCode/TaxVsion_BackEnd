using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.Layouts;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;
using TaxVision.Scribe.Infrastructure.Platform;

namespace TaxVision.Scribe.Tests.Integration;

/// <summary>V2-F8-L13 contra SQL real: las proyecciones del lector de plataforma se traducen y cruzan oficinas.</summary>
[Collection(ScribeTempDatabaseCollection.Name)]
public sealed class ScribePlatformReaderIntegrationTests(ScribeTempDatabase database)
{
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Reads_office_templates_and_system_rows_with_version_numbers()
    {
        var office = Guid.NewGuid();
        var key = $"it.platform.{Guid.NewGuid():N}";
        await SeedTemplateAsync(TemplateScope.Tenant, office, key, versions: 3);
        await SeedTemplateAsync(TemplateScope.System, null, key, versions: 2);
        await SeedLayoutAsync();
        await using var db = database.NewContext();
        var reader = new ScribePlatformReader(db);

        var officeRows = await reader.ListTenantTemplatesAsync(office, 1, 50, default);
        var systemRows = await reader.ListSystemTemplatesAsync(default);
        var layouts = await reader.ListSystemLayoutsAsync(default);
        var detail = await reader.FindSystemTemplateAsync(systemRows.Single(r => r.TemplateKey == key).Id, default);

        var row = Assert.Single(officeRows.Items);
        Assert.Equal((3, 3, "Published"), (row.VersionCount, row.PublishedVersionNumber, row.LatestVersionStatus));
        Assert.Equal(2, systemRows.Single(r => r.TemplateKey == key).PublishedVersionNumber);
        Assert.Contains(layouts, l => l.VersionCount == 1 && l.PublishedVersionNumber is null);
        Assert.Equal(2, detail!.Versions.Count);
    }

    private async Task SeedTemplateAsync(TemplateScope scope, Guid? tenant, string key, int versions)
    {
        var template = EmailTemplate
            .CreateNew(scope, tenant, TemplateKey.Create(key).Value, "Template", null, Guid.NewGuid(), Now)
            .Value;
        EmailTemplateVersion last = null!;
        for (var i = 0; i < versions; i++)
            last = template
                .AddDraftVersion(
                    $"Subject {i}",
                    "html-key",
                    Guid.NewGuid(),
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    Guid.NewGuid(),
                    1,
                    [],
                    Now
                )
                .Value;
        Assert.True(template.PublishVersion(last.Id, Guid.NewGuid(), Now).IsSuccess);
        await using var seed = database.NewContext();
        seed.EmailTemplates.Add(template);
        await seed.SaveChangesAsync();
    }

    private async Task SeedLayoutAsync()
    {
        var layout = EmailLayout
            .CreateNew(
                TemplateScope.System,
                null,
                LayoutKey.Create($"it-platform-{Guid.NewGuid():N}").Value,
                "Layout",
                null,
                Guid.NewGuid(),
                Now
            )
            .Value;
        layout.AddDraftVersion("key", Guid.NewGuid(), null, null, null, null, Now);
        await using var seed = database.NewContext();
        seed.EmailLayouts.Add(layout);
        await seed.SaveChangesAsync();
    }
}
