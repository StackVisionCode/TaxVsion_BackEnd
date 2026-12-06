namespace TaxVision.Auth.Tests.Architecture;

/// <summary>
/// V2-F1-L10 (DV2-03): ningún camino crea un operador con una contraseña puesta por otro. Solo registran usuarios la
/// aceptación de invitaciones, el acceso de emergencia y el alta del dueño de una oficina nueva.
/// </summary>
public sealed class OperatorAccountCreationTests
{
    private static readonly string[] AllowedCallers =
    [
        "src/Services/Auth/Api/Bootstrap/PlatformAdminEmergencyAccessService.cs",
        "src/Services/Auth/Application/Invitations/Commands/AcceptInvitation.cs",
        "src/Services/Auth/Onboarding/Application/Internal/Commands/CreateTenantOwnerFromOnboardingCommand.cs",
    ];

    // Incluye la fábrica de la cuenta de emergencia (SEC-04).
    private static readonly System.Text.RegularExpressions.Regex RegistersUser = new(
        @"\bUser\.Register(BreakGlass)?\("
    );

    [Fact]
    public void Only_invitation_and_emergency_access_register_platform_admins()
    {
        var root = RepoRoot();
        var callers = Directory
            .EnumerateFiles(Path.Combine(root, "src", "Services", "Auth"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsGenerated(path))
            .Where(path => RegistersUser.IsMatch(File.ReadAllText(path)))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(AllowedCallers.Order(StringComparer.Ordinal), callers);
    }

    private static bool IsGenerated(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains(
            $"{Path.DirectorySeparatorChar}Generated{Path.DirectorySeparatorChar}",
            StringComparison.Ordinal
        );

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repo root (TaxVision.slnx) not found.");
    }
}
