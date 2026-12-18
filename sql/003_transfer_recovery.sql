/*
  Stop all writers and run after 002. Requires database compatibility level 130 or later (STRING_SPLIT).
  The registry covers every position in a split acknowledgement. A pre-existing duplicate across transfers
  must be investigated. Never choose a winner during migration.
*/
SET XACT_ABORT ON;
SET NOCOUNT ON;
GO
IF COL_LENGTH(N'mvr.Transfer', N'RecoveryKey') IS NULL
    ALTER TABLE mvr.Transfer ADD RecoveryKey VARCHAR(64) NULL;
IF COL_LENGTH(N'mvr.Transfer', N'ReconcileAt') IS NULL
    ALTER TABLE mvr.Transfer ADD ReconcileAt DATETIMEOFFSET NULL;
IF COL_LENGTH(N'mvr.Transfer', N'NeedsReview') IS NULL
    ALTER TABLE mvr.Transfer ADD NeedsReview BIT NOT NULL CONSTRAINT DF_Transfer_NeedsReview DEFAULT (0);
GO
IF NOT EXISTS (SELECT 1 FROM mvr.SchemaVersion WHERE Version = 3)
BEGIN
    BEGIN TRANSACTION;
    CREATE TABLE mvr.TransferJobId (
        MimJobId VARCHAR(64) COLLATE Latin1_General_100_CI_AS NOT NULL CONSTRAINT PK_TransferJobId PRIMARY KEY,
        TransferId BIGINT NOT NULL CONSTRAINT FK_TransferJobId_Transfer REFERENCES mvr.Transfer (TransferId)
    );
    INSERT INTO mvr.TransferJobId (MimJobId, TransferId)
    SELECT DISTINCT LTRIM(RTRIM(ids.value)), t.TransferId
    FROM mvr.Transfer t
    CROSS APPLY STRING_SPLIT(CONCAT(CAST(t.MimJobId AS VARCHAR(MAX)), ',', t.AdditionalMimJobIds), ',') ids
    WHERE LTRIM(RTRIM(ids.value)) <> '';

    CREATE INDEX IX_Transfer_NeedsReview ON mvr.Transfer (Kind) WHERE NeedsReview = 1;

    -- A no-match retry already scheduled by an older worker must not slip through after upgrade.
    -- Pass 3 will close these under the shared policy, keeping the attempt count and original claim.
    UPDATE t SET Status = 'UNKNOWN', NextAttemptAt = NULL, ReconcileAt = SYSDATETIMEOFFSET()
    FROM mvr.Transfer t
    WHERE t.Status = 'PENDING' AND
        (t.FailureReason = N'No MIM job found after an uncertain submission; resubmitting.'
         OR EXISTS (SELECT 1 FROM mvr.AuditEvent a WHERE a.TransferId = t.TransferId AND a.EventType = 'RESUBMIT'));

    INSERT INTO mvr.SchemaVersion (Version, Name) VALUES (3, '003_transfer_recovery');
    COMMIT TRANSACTION;
END;
GO

-- Only designated reviewers need EXECUTE. The worker never invokes this procedure.
IF OBJECT_ID(N'mvr.ReleaseTransferReview', N'P') IS NULL
    EXEC(N'CREATE PROCEDURE mvr.ReleaseTransferReview AS RETURN 1;');
GO
ALTER PROCEDURE mvr.ReleaseTransferReview
    @transferId BIGINT,
    @expectedClaim UNIQUEIDENTIFIER,
    @reference VARCHAR(64)
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    IF NULLIF(LTRIM(RTRIM(@reference)), '') IS NULL THROW 51001, 'A review reference is required.', 1;
    BEGIN TRANSACTION;
    DECLARE @jobId BIGINT;
    UPDATE mvr.Transfer SET NeedsReview = 0, @jobId = JobId
    WHERE TransferId = @transferId AND Status = 'FAILED' AND NeedsReview = 1
      AND (ClaimToken = @expectedClaim OR (ClaimToken IS NULL AND @expectedClaim IS NULL));
    IF @@ROWCOUNT <> 1 THROW 51002, 'The transfer no longer has this review hold.', 1;
    DECLARE @detail NVARCHAR(256) = CONCAT(ORIGINAL_LOGIN(), N' / ', @reference);
    INSERT INTO mvr.AuditEvent (JobId, TransferId, EventType, Detail)
    VALUES (@jobId, @transferId, 'REVIEW_RELEASED', @detail);
    COMMIT TRANSACTION;
END;
GO
