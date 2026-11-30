BEGIN TRY

BEGIN TRAN;

-- Interruptor de las cuotas del libro (COM-009) en la base: una fila de plataforma, sin oficina. Sin fila rige
-- Measure (el valor que tenía COMMUNICATION_QUOTA_MODE por defecto); no se siembra nada.
CREATE TABLE [dbo].[CommunicationQuotaPolicies] (
    [Id] NVARCHAR(16) NOT NULL,
    [Mode] NVARCHAR(16) NOT NULL,
    [Version] INT NOT NULL,
    [UpdatedAtUtc] DATETIME2 NOT NULL,
    [UpdatedByUserId] UNIQUEIDENTIFIER,
    CONSTRAINT [CommunicationQuotaPolicies_pkey] PRIMARY KEY CLUSTERED ([Id])
);

-- Historial: qué cambió, antes y después, por qué, quién y cuándo.
CREATE TABLE [dbo].[CommunicationQuotaPolicyChanges] (
    [Id] UNIQUEIDENTIFIER NOT NULL,
    [PolicyId] NVARCHAR(16) NOT NULL,
    [Setting] NVARCHAR(64) NOT NULL,
    [Before] NVARCHAR(64) NOT NULL,
    [After] NVARCHAR(64) NOT NULL,
    [Reason] NVARCHAR(500) NOT NULL,
    [ChangedByUserId] UNIQUEIDENTIFIER NOT NULL,
    [AtUtc] DATETIME2 NOT NULL,
    CONSTRAINT [CommunicationQuotaPolicyChanges_pkey] PRIMARY KEY CLUSTERED ([Id])
);

-- CreateIndex
CREATE NONCLUSTERED INDEX [CommunicationQuotaPolicyChanges_AtUtc_idx] ON [dbo].[CommunicationQuotaPolicyChanges]([AtUtc]);

COMMIT TRAN;

END TRY
BEGIN CATCH

IF @@TRANCOUNT > 0
BEGIN
    ROLLBACK TRAN;
END;
THROW

END CATCH
