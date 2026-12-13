BEGIN TRY

BEGIN TRAN;

-- F3-01 (D-66): la transcripción de la nota de voz se guarda cifrada (tv1:...), que ocupa más que el texto.
ALTER TABLE [dbo].[Message] ALTER COLUMN [TranscriptText] NVARCHAR(MAX) NULL;

COMMIT TRAN;

END TRY
BEGIN CATCH

IF @@TRANCOUNT > 0
BEGIN
    ROLLBACK TRAN;
END;
THROW

END CATCH
