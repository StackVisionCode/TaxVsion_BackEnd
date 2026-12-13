BEGIN TRY

BEGIN TRAN;

-- CG-05: el texto anterior de un mensaje editado se guarda cifrado (tv1:...), que ocupa más que el texto.
ALTER TABLE [dbo].[MessageEdit] ALTER COLUMN [PreviousBody] NVARCHAR(MAX) NOT NULL;

COMMIT TRAN;

END TRY
BEGIN CATCH

IF @@TRANCOUNT > 0
BEGIN
    ROLLBACK TRAN;
END;
THROW

END CATCH
