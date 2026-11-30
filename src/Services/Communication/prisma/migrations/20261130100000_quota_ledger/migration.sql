BEGIN TRY

BEGIN TRAN;

-- COM-009: cuotas del libro en la proyección de límites (null = sin tope). Columnas nuevas nullable; sin datos.
ALTER TABLE [dbo].[TenantCommunicationLimits] ADD [RecordingMinutesPerPeriod] INT,
[TranscriptMinutesPerPeriod] INT,
[MaxConcurrentMeetings] INT;

-- Libro de cuota (mismo contrato que BuildingBlocks.Quotas): contador por oficina, clave y período.
CREATE TABLE [dbo].[QuotaCounters] (
    [TenantId] UNIQUEIDENTIFIER NOT NULL,
    [Key] NVARCHAR(100) NOT NULL,
    [PeriodKey] NVARCHAR(32) NOT NULL,
    [Used] INT NOT NULL CONSTRAINT [QuotaCounters_Used_df] DEFAULT 0,
    [Reserved] INT NOT NULL CONSTRAINT [QuotaCounters_Reserved_df] DEFAULT 0,
    [Sequence] INT NOT NULL CONSTRAINT [QuotaCounters_Sequence_df] DEFAULT 0,
    [UpdatedAtUtc] DATETIME2 NOT NULL,
    CONSTRAINT [QuotaCounters_pkey] PRIMARY KEY CLUSTERED ([TenantId],[Key],[PeriodKey])
);

-- Una reserva por operación medida.
CREATE TABLE [dbo].[QuotaReservations] (
    [TenantId] UNIQUEIDENTIFIER NOT NULL,
    [Key] NVARCHAR(100) NOT NULL,
    [OperationId] NVARCHAR(128) NOT NULL,
    [PeriodKey] NVARCHAR(32) NOT NULL,
    [Amount] INT NOT NULL,
    [CommittedAmount] INT,
    [Status] NVARCHAR(16) NOT NULL,
    [ExpiresAtUtc] DATETIME2,
    [CreatedAtUtc] DATETIME2 NOT NULL,
    [ClosedAtUtc] DATETIME2,
    CONSTRAINT [QuotaReservations_pkey] PRIMARY KEY CLUSTERED ([TenantId],[Key],[OperationId])
);

-- CreateIndex
CREATE NONCLUSTERED INDEX [QuotaCounters_UpdatedAtUtc_idx] ON [dbo].[QuotaCounters]([UpdatedAtUtc]);

-- CreateIndex
CREATE NONCLUSTERED INDEX [QuotaReservations_Status_ExpiresAtUtc_idx] ON [dbo].[QuotaReservations]([Status], [ExpiresAtUtc]);

COMMIT TRAN;

END TRY
BEGIN CATCH

IF @@TRANCOUNT > 0
BEGIN
    ROLLBACK TRAN;
END;
THROW

END CATCH
