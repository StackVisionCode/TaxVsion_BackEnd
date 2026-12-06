using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Separación de las tres apps (2026-12-02): las sesiones abiertas y los desafíos MFA pendientes de la app de
    /// soporte pasan de Mobile a SupportMobile, para que el operador no tenga que volver a entrar. Las de staff que
    /// quedaran en Mobile pasan a CrmMobile. Las del cliente no se tocan. Idempotente.
    /// </summary>
    public partial class MoveSupportSessionsToSupportSurface : Migration
    {
        public const string UpSql = """
            UPDATE t SET Surface = 'SupportMobile'
            FROM RefreshTokens t JOIN Users u ON u.Id = t.UserId
            WHERE t.Surface = 'Mobile' AND u.ActorType = 'PlatformAdmin';
            UPDATE c SET Surface = 'SupportMobile'
            FROM MfaChallenges c JOIN Users u ON u.Id = c.UserId
            WHERE c.Surface = 'Mobile' AND u.ActorType = 'PlatformAdmin';
            UPDATE t SET Surface = 'CrmMobile'
            FROM RefreshTokens t JOIN Users u ON u.Id = t.UserId
            WHERE t.Surface = 'Mobile' AND u.ActorType IN ('TenantEmployee', 'TenantAdmin');
            UPDATE c SET Surface = 'CrmMobile'
            FROM MfaChallenges c JOIN Users u ON u.Id = c.UserId
            WHERE c.Surface = 'Mobile' AND u.ActorType IN ('TenantEmployee', 'TenantAdmin');
            """;

        public const string DownSql = """
            UPDATE RefreshTokens SET Surface = 'Mobile' WHERE Surface IN ('SupportMobile', 'CrmMobile');
            UPDATE MfaChallenges SET Surface = 'Mobile' WHERE Surface IN ('SupportMobile', 'CrmMobile');
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(UpSql);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(DownSql);
    }
}
