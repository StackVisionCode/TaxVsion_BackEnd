BEGIN TRY

BEGIN TRAN;

-- CG-11 (D-96): a quién va el ticket (Office = bandeja de la oficina; Platform = TaxOffix) y el cliente que lo abrió.
ALTER TABLE [dbo].[SupportTicket] ADD [Route] NVARCHAR(16) NOT NULL CONSTRAINT [SupportTicket_Route_df] DEFAULT 'Platform',
[CustomerId] UNIQUEIDENTIFIER;

CREATE NONCLUSTERED INDEX [SupportTicket_AgentTenantId_Route_CustomerId_idx] ON [dbo].[SupportTicket]([AgentTenantId], [Route], [CustomerId]);

-- Solo rellena la columna nueva: los tickets viejos abiertos por un cliente del portal (sus archivos no van a TaxOffix).
EXEC sp_executesql N'
UPDATE t
SET t.[CustomerId] = a.[CustomerId]
FROM [dbo].[SupportTicket] t
INNER JOIN [dbo].[CustomerPortalAccount] a ON a.[UserId] = t.[OpenedByUserId] AND a.[TenantId] = t.[TenantId]
WHERE t.[CustomerId] IS NULL;';

COMMIT TRAN;

END TRY
BEGIN CATCH

IF @@TRANCOUNT > 0
BEGIN
    ROLLBACK TRAN;
END;
THROW

END CATCH
