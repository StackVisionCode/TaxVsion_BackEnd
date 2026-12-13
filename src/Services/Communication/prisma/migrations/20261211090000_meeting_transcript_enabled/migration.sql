BEGIN TRY

BEGIN TRAN;

-- CG-03 (D-76): la oficina decide si las grabaciones de reunión se transcriben; encendido por defecto.
ALTER TABLE [dbo].[TenantCommunicationSettings] ADD [MeetingTranscriptEnabled] BIT NOT NULL CONSTRAINT [TenantCommunicationSettings_MeetingTranscriptEnabled_df] DEFAULT 1;

COMMIT TRAN;

END TRY
BEGIN CATCH

IF @@TRANCOUNT > 0
BEGIN
    ROLLBACK TRAN;
END;
THROW

END CATCH
