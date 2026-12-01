BEGIN TRY

BEGIN TRAN;

-- Decisión del dueño (2026-12-01): grabación y transcripción se hacen cumplir por defecto, con modo propio. Una fila
-- ya guardada queda en Enforce por el valor por defecto; sin fila, el código aplica el mismo valor.
ALTER TABLE [dbo].[CommunicationQuotaPolicies] ADD
    [RecordingMode] NVARCHAR(16) NOT NULL CONSTRAINT [CommunicationQuotaPolicies_RecordingMode_df] DEFAULT 'Enforce',
    [TranscriptMode] NVARCHAR(16) NOT NULL CONSTRAINT [CommunicationQuotaPolicies_TranscriptMode_df] DEFAULT 'Enforce';

COMMIT TRAN;

END TRY
BEGIN CATCH

IF @@TRANCOUNT > 0
BEGIN
    ROLLBACK TRAN;
END;
THROW

END CATCH
