BEGIN TRY

BEGIN TRAN;

-- D-11 (CP-02): la purga de chat y grabaciones viene encendida y en simulación (cuenta y registra, no borra).
ALTER TABLE [dbo].[PlatformCommunicationSettings] ADD [PurgeDryRun] BIT NOT NULL CONSTRAINT [PlatformCommunicationSettings_PurgeDryRun_df] DEFAULT 1;

ALTER TABLE [dbo].[PlatformCommunicationSettings] DROP CONSTRAINT [PlatformCommunicationSettings_PurgeEnabled_df];
ALTER TABLE [dbo].[PlatformCommunicationSettings] ADD CONSTRAINT [PlatformCommunicationSettings_PurgeEnabled_df] DEFAULT 1 FOR [PurgeEnabled];

-- Fila global de ajustes de plataforma (no es dato de negocio): se enciende; sube la versión para refrescar las cachés.
UPDATE [dbo].[PlatformCommunicationSettings]
SET [PurgeEnabled] = 1, [Version] = [Version] + 1, [UpdatedAtUtc] = SYSUTCDATETIME()
WHERE [Id] = N'global' AND [PurgeEnabled] = 0;

COMMIT TRAN;

END TRY
BEGIN CATCH

IF @@TRANCOUNT > 0
BEGIN
    ROLLBACK TRAN;
END;
THROW

END CATCH
