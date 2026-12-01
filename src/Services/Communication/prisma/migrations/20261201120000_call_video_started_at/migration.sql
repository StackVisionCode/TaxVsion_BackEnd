BEGIN TRY

BEGIN TRAN;

-- Cuándo una llamada de audio pasó a video: los minutos del mes cuentan solo con video. Solo columna nueva.
ALTER TABLE [dbo].[Call] ADD [VideoStartedAtUtc] DATETIME2;

COMMIT TRAN;

END TRY
BEGIN CATCH

IF @@TRANCOUNT > 0
BEGIN
    ROLLBACK TRAN;
END;
THROW

END CATCH
