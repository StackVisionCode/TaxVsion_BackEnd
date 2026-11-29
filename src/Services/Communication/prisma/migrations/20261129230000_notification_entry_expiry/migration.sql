BEGIN TRY

BEGIN TRAN;

-- Caducidad opcional de los avisos (campañas In-App). Columna nueva nullable e índice para la purga; sin datos.
ALTER TABLE [dbo].[NotificationEntry] ADD [ExpiresAtUtc] DATETIME2;

-- CreateIndex
CREATE NONCLUSTERED INDEX [NotificationEntry_ExpiresAtUtc_idx] ON [dbo].[NotificationEntry]([ExpiresAtUtc]);

COMMIT TRAN;

END TRY
BEGIN CATCH

IF @@TRANCOUNT > 0
BEGIN
    ROLLBACK TRAN;
END;
THROW

END CATCH
