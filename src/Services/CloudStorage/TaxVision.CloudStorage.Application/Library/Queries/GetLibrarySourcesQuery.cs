namespace TaxVision.CloudStorage.Application.Library.Queries;

public sealed record GetLibrarySourcesQuery(LibraryAccess Access);

/// <summary>Orígenes que quien llama puede leer. No toca la base.</summary>
public static class GetLibrarySourcesHandler
{
    public static LibrarySourcesResponse Handle(GetLibrarySourcesQuery query)
    {
        // Abrir se decide por origen (VEH-013): el permiso propio del origen o cloudstorage.file.download.
        var sources = LibraryAccessPolicy
            .Requested(query.Access, [])
            .Select(LibrarySourceCatalog.Get)
            .Select(definition =>
            {
                var canOpen = LibraryAccessPolicy.CanOpen(query.Access, definition.Source);
                return new LibrarySourceCapability(definition.Id, definition.RowScoped, canOpen, canOpen);
            })
            .ToList();
        return new LibrarySourcesResponse(sources, LibraryAccessPolicy.AssignmentRestricted(query.Access));
    }
}
