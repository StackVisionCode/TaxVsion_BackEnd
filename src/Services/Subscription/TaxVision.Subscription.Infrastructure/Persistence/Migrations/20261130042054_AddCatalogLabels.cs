using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Subscription.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCatalogLabels : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LabelEnDescription",
                table: "SubscriptionPlans",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "LabelEnName",
                table: "SubscriptionPlans",
                type: "nvarchar(120)",
                maxLength: 120,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "LabelEsDescription",
                table: "SubscriptionPlans",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "LabelEsName",
                table: "SubscriptionPlans",
                type: "nvarchar(120)",
                maxLength: 120,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "LabelEnDescription",
                table: "Modules",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "LabelEnName",
                table: "Modules",
                type: "nvarchar(120)",
                maxLength: 120,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "LabelEsDescription",
                table: "Modules",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "LabelEsName",
                table: "Modules",
                type: "nvarchar(120)",
                maxLength: 120,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "LabelEnDescription",
                table: "AddOnDefinitions",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "LabelEnName",
                table: "AddOnDefinitions",
                type: "nvarchar(120)",
                maxLength: 120,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "LabelEsDescription",
                table: "AddOnDefinitions",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "LabelEsName",
                table: "AddOnDefinitions",
                type: "nvarchar(120)",
                maxLength: 120,
                nullable: true
            );

            // Textos en/es iniciales (COM-017): solo donde todavía no hay y el dato no fue editado.
            migrationBuilder.Sql(
                "UPDATE [Modules] SET [LabelEnName] = N'Client management', [LabelEnDescription] = [Description], [LabelEsName] = N'Gestión de clientes', [LabelEsDescription] = N'Directorio de clientes, importaciones y asignaciones.' WHERE [Code] = N'customers' AND [LabelEnName] IS NULL AND [Description] = N'Customer directory, imports and assignments.';"
            );
            migrationBuilder.Sql(
                "UPDATE [Modules] SET [LabelEnName] = N'E-signatures', [LabelEnDescription] = [Description], [LabelEsName] = N'Firmas electrónicas', [LabelEsDescription] = N'Solicitudes de firma electrónica y su auditoría.' WHERE [Code] = N'signatures' AND [LabelEnName] IS NULL AND [Description] = N'Electronic signature requests and audit.';"
            );
            migrationBuilder.Sql(
                "UPDATE [Modules] SET [LabelEnName] = N'Document management', [LabelEnDescription] = [Description], [LabelEsName] = N'Gestión de documentos', [LabelEsDescription] = N'Almacenamiento, plantillas y documentos compartidos.' WHERE [Code] = N'documents' AND [LabelEnName] IS NULL AND [Description] = N'Storage, templates and shared documents.';"
            );
            migrationBuilder.Sql(
                "UPDATE [Modules] SET [LabelEnName] = N'Task planner', [LabelEnDescription] = [Description], [LabelEsName] = N'Planificador de tareas', [LabelEsDescription] = N'Calendario, recordatorios, tareas y notas.' WHERE [Code] = N'planner' AND [LabelEnName] IS NULL AND [Description] = N'Calendar, reminders, tasks and notes.';"
            );
            migrationBuilder.Sql(
                "UPDATE [Modules] SET [LabelEnName] = N'Integrated email', [LabelEnDescription] = [Description], [LabelEsName] = N'Correo integrado', [LabelEsDescription] = N'Bandeja de correspondencia, conexiones y envíos.' WHERE [Code] = N'email' AND [LabelEnName] IS NULL AND [Description] = N'Correspondence inbox, connectors and postmaster.';"
            );
            migrationBuilder.Sql(
                "UPDATE [Modules] SET [LabelEnName] = N'Video meetings', [LabelEnDescription] = [Description], [LabelEsName] = N'Reuniones por vídeo', [LabelEsDescription] = N'Reuniones programadas para el equipo y los clientes.' WHERE [Code] = N'meetings' AND [LabelEnName] IS NULL AND [Description] = N'Scheduled meetings for office staff and customers.';"
            );
            migrationBuilder.Sql(
                "UPDATE [Modules] SET [LabelEnName] = N'Client communication', [LabelEnDescription] = [Description], [LabelEsName] = N'Comunicación con clientes', [LabelEsDescription] = N'Chat, llamadas de voz y de vídeo.' WHERE [Code] = N'comms' AND [LabelEnName] IS NULL AND [Description] = N'Chat, voice and video communication.';"
            );
            migrationBuilder.Sql(
                "UPDATE [Modules] SET [LabelEnName] = N'Marketing campaigns', [LabelEnDescription] = [Description], [LabelEsName] = N'Campañas de marketing', [LabelEsDescription] = N'Campañas de correo y remitentes.' WHERE [Code] = N'campaigns' AND [LabelEnName] IS NULL AND [Description] = N'Outbound email campaigns and senders.';"
            );
            migrationBuilder.Sql(
                "UPDATE [Modules] SET [LabelEnName] = N'Prepaid wallet', [LabelEnDescription] = [Description], [LabelEsName] = N'Monedero prepago', [LabelEsDescription] = N'Saldo de la oficina, recargas y auditoría de gastos.' WHERE [Code] = N'wallet' AND [LabelEnName] IS NULL AND [Description] = N'Tenant wallet balance, top-ups and spend audit.';"
            );
            migrationBuilder.Sql(
                "UPDATE [Modules] SET [LabelEnName] = N'Financial Insights', [LabelEnDescription] = [Description], [LabelEsName] = N'Financial Insights', [LabelEsDescription] = N'Importación de estados de cuenta con análisis financiero asistido por IA.' WHERE [Code] = N'financial_insights' AND [LabelEnName] IS NULL AND [Description] = N'Client bank statement imports with AI-assisted financial analysis.';"
            );
            migrationBuilder.Sql(
                "UPDATE [Modules] SET [LabelEnName] = N'Mileage tracking', [LabelEnDescription] = [Description], [LabelEsName] = N'Registro de millaje', [LabelEsDescription] = N'Viajes por GPS, vehículos e informes de millaje.' WHERE [Code] = N'mileage' AND [LabelEnName] IS NULL AND [Description] = N'GPS trip tracking, vehicle management and mileage reporting.';"
            );
            migrationBuilder.Sql(
                "UPDATE [AddOnDefinitions] SET [LabelEnName] = N'Storage +2 GB', [LabelEnDescription] = N'Adds 2 GB to your office storage.', [LabelEsName] = N'Almacenamiento +2 GB', [LabelEsDescription] = N'Suma 2 GB al almacenamiento de la oficina.' WHERE [Code] = N'addon.storage.small' AND [LabelEnName] IS NULL;"
            );
            migrationBuilder.Sql(
                "UPDATE [AddOnDefinitions] SET [LabelEnName] = N'Storage +5 GB', [LabelEnDescription] = N'Adds 5 GB to your office storage.', [LabelEsName] = N'Almacenamiento +5 GB', [LabelEsDescription] = N'Suma 5 GB al almacenamiento de la oficina.' WHERE [Code] = N'addon.storage.medium' AND [LabelEnName] IS NULL;"
            );
            migrationBuilder.Sql(
                "UPDATE [AddOnDefinitions] SET [LabelEnName] = N'Storage +10 GB', [LabelEnDescription] = N'Adds 10 GB to your office storage.', [LabelEsName] = N'Almacenamiento +10 GB', [LabelEsDescription] = N'Suma 10 GB al almacenamiento de la oficina.' WHERE [Code] = N'addon.storage.large' AND [LabelEnName] IS NULL;"
            );
            migrationBuilder.Sql(
                "UPDATE [SubscriptionPlans] SET [LabelEnName] = [Name], [LabelEnDescription] = [Description], [LabelEsName] = [Name], [LabelEsDescription] = N'Para oficinas que empiezan: clientes, firmas electrónicas y documentos en un solo lugar.' WHERE [Code] = N'starter' AND [LabelEnName] IS NULL AND [Description] = N'For offices getting started: clients, e-signatures and documents in one place.';"
            );
            migrationBuilder.Sql(
                "UPDATE [SubscriptionPlans] SET [LabelEnName] = [Name], [LabelEnDescription] = [Description], [LabelEsName] = [Name], [LabelEsDescription] = N'Para oficinas en crecimiento: suma correo integrado, reuniones por vídeo y campañas de marketing.' WHERE [Code] = N'pro' AND [LabelEnName] IS NULL AND [Description] = N'For growing offices: adds integrated email, video meetings and marketing campaigns.';"
            );
            migrationBuilder.Sql(
                "UPDATE [SubscriptionPlans] SET [LabelEnName] = [Name], [LabelEnDescription] = [Description], [LabelEsName] = [Name], [LabelEsDescription] = N'Todo lo que tu oficina necesita: todos los módulos, de los expedientes de clientes al correo, las reuniones y las campañas.' WHERE [Code] = N'enterprise' AND [LabelEnName] IS NULL AND [Description] = N'Everything your office needs: every module, from client files to email, meetings and campaigns.';"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "LabelEnDescription", table: "SubscriptionPlans");

            migrationBuilder.DropColumn(name: "LabelEnName", table: "SubscriptionPlans");

            migrationBuilder.DropColumn(name: "LabelEsDescription", table: "SubscriptionPlans");

            migrationBuilder.DropColumn(name: "LabelEsName", table: "SubscriptionPlans");

            migrationBuilder.DropColumn(name: "LabelEnDescription", table: "Modules");

            migrationBuilder.DropColumn(name: "LabelEnName", table: "Modules");

            migrationBuilder.DropColumn(name: "LabelEsDescription", table: "Modules");

            migrationBuilder.DropColumn(name: "LabelEsName", table: "Modules");

            migrationBuilder.DropColumn(name: "LabelEnDescription", table: "AddOnDefinitions");

            migrationBuilder.DropColumn(name: "LabelEnName", table: "AddOnDefinitions");

            migrationBuilder.DropColumn(name: "LabelEsDescription", table: "AddOnDefinitions");

            migrationBuilder.DropColumn(name: "LabelEsName", table: "AddOnDefinitions");
        }
    }
}
