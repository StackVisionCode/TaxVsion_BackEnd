using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Architecture;

/// <summary>
/// PC-15: todo servicio con auditoría del operador registra también lo que le negó, y lo hace antes
/// de <c>UseAuthorization</c> (después, los 403 de la autorización no pasarían por el registro).
/// </summary>
public sealed class PlatformOperatorDenialAuditFitnessTests
{
    // Lo llaman todos los servicios con acciones de operador: configura PlatformAudit.
    private const string OperatorAudit = "AddPlatformOps(";
    private const string DenialAudit = "\napp.UsePlatformOperatorDenialAudit(\"";
    private const string Authorization = "\napp.UseAuthorization();";

    [Fact]
    public void Every_service_with_operator_audit_records_denied_requests()
    {
        var services = Directory
            .EnumerateFiles(
                Path.Combine(RepositoryRoot(), "src", "Services"),
                "Program.cs",
                SearchOption.AllDirectories
            )
            .Select(file => (Service: ServiceName(file), Source: File.ReadAllText(file)))
            .Where(host => host.Source.Contains(OperatorAudit, StringComparison.Ordinal))
            .ToList();
        Assert.True(services.Count >= 27, $"Solo se encontraron {services.Count} servicios con auditoría de operador.");

        var offenders = services.Where(host => !RecordsDenials(host.Service, host.Source)).Select(host => host.Service);

        Assert.Empty(offenders.Order());
    }

    private static bool RecordsDenials(string service, string source)
    {
        var denial = source.IndexOf($"{DenialAudit}{service}\");", StringComparison.Ordinal);
        var authorization = source.IndexOf(Authorization, StringComparison.Ordinal);
        return denial >= 0 && authorization > denial;
    }

    // src/Services/<Servicio>/…/Program.cs
    private static string ServiceName(string file) =>
        Path.GetRelativePath(Path.Combine(RepositoryRoot(), "src", "Services"), file)
            .Split(Path.DirectorySeparatorChar)[0];

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "TaxVision.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("No se encontró la raíz del repositorio.");
    }
}
