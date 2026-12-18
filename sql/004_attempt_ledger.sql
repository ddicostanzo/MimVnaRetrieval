/*
  Stop all workers. Apply after 003. The claim and dispatch record commit together.
  Older claims and their IDs retain their existing provenance; no historical response
  or sending time is manufactured. All new ledger rows are append-only.
*/
SET XACT_ABORT ON;
SET NOCOUNT ON;
GO
IF NOT EXISTS (SELECT 1 FROM mvr.SchemaVersion WHERE Version = 4)
BEGIN
    BEGIN TRANSACTION;
    CREATE TABLE mvr.TransferAttempt (
        AttemptSequence BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TransferAttempt PRIMARY KEY,
        ClaimToken UNIQUEIDENTIFIER NOT NULL CONSTRAINT UQ_TransferAttempt_Claim UNIQUE,
        TransferId BIGINT NOT NULL CONSTRAINT FK_TransferAttempt_Transfer REFERENCES mvr.Transfer (TransferId),
        ArmedAt DATETIMEOFFSET NOT NULL,
        PayloadSha256 BINARY(32) NOT NULL,
        EndpointKey VARCHAR(64) NULL,
        Mrn NVARCHAR(32) NULL -- frozen patient scope; PHI
    );
    CREATE INDEX IX_TransferAttempt_Transfer ON mvr.TransferAttempt (TransferId, AttemptSequence);
    CREATE TABLE mvr.TransferAttemptEvent (
        EventId BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TransferAttemptEvent PRIMARY KEY,
        ClaimToken UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_TransferAttemptEvent_Claim REFERENCES mvr.TransferAttempt (ClaimToken),
        EventType VARCHAR(24) NOT NULL CONSTRAINT CK_TransferAttemptEvent_Type CHECK (EventType IN ('OBSERVED','BOUND','REVIEW_RELEASED','LATE_ACK_RELEASED')),
        Outcome VARCHAR(24) NULL,
        JobIds VARCHAR(MAX) NULL,
        EventTime DATETIMEOFFSET NOT NULL CONSTRAINT DF_TransferAttemptEvent_Time DEFAULT (SYSDATETIMEOFFSET()),
        CONSTRAINT UQ_TransferAttemptEvent_Type UNIQUE (ClaimToken, EventType)
    );
    CREATE INDEX IX_TransferAttemptEvent_Accepted ON mvr.TransferAttemptEvent (ClaimToken, EventId)
        WHERE EventType = 'OBSERVED' AND Outcome = 'Accepted';
    -- Observed IDs are not ownership assignments: two claims may observe the same ID.
    -- The index prevents scanning/splitting the entire response journal for every lookup.
    CREATE TABLE mvr.TransferAttemptObservedJobId (
        MimJobId VARCHAR(64) COLLATE Latin1_General_100_CI_AS NOT NULL,
        ClaimToken UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_TransferAttemptObservedJobId_Claim REFERENCES mvr.TransferAttempt (ClaimToken),
        CONSTRAINT PK_TransferAttemptObservedJobId PRIMARY KEY (MimJobId, ClaimToken)
    );
    -- The worker has schema-wide UPDATE permission; enforce append-only even with that grant.
    EXEC(N'CREATE TRIGGER mvr.TR_TransferAttempt_Immutable ON mvr.TransferAttempt INSTEAD OF UPDATE, DELETE AS
        BEGIN THROW 51003, ''Transfer attempts are append-only.'', 1; END;');
    EXEC(N'CREATE TRIGGER mvr.TR_TransferAttemptEvent_Immutable ON mvr.TransferAttemptEvent INSTEAD OF UPDATE, DELETE AS
        BEGIN THROW 51003, ''Transfer attempt events are append-only.'', 1; END;');

    EXEC(N'CREATE TRIGGER mvr.TR_TransferAttemptObservedJobId_Immutable ON mvr.TransferAttemptObservedJobId INSTEAD OF UPDATE, DELETE AS
        BEGIN THROW 51003, ''Observed job IDs are append-only.'', 1; END;');

    INSERT INTO mvr.SchemaVersion (Version, Name) VALUES (4, '004_attempt_ledger');
    COMMIT TRANSACTION;
END;
GO

-- A review release is recorded in both the existing audit and the immutable claim ledger.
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
    DECLARE @rc INT;
    EXEC @rc = sys.sp_getapplock @Resource = 'MimVnaRetrieval.Claim', @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 5000;
    IF @rc < 0 THROW 51000, 'Could not serialize transfer claims.', 1;
    DECLARE @jobId BIGINT;
    UPDATE mvr.Transfer SET NeedsReview = 0, @jobId = JobId
    WHERE TransferId = @transferId AND Status = 'FAILED' AND NeedsReview = 1
      AND (ClaimToken = @expectedClaim OR (ClaimToken IS NULL AND @expectedClaim IS NULL));
    IF @@ROWCOUNT <> 1 THROW 51002, 'The transfer no longer has this review hold.', 1;
    DECLARE @detail NVARCHAR(256) = CONCAT(ORIGINAL_LOGIN(), N' / ', @reference);
    INSERT INTO mvr.AuditEvent (JobId, TransferId, EventType, Detail)
    VALUES (@jobId, @transferId, 'REVIEW_RELEASED', @detail);
    INSERT INTO mvr.TransferAttemptEvent (ClaimToken, EventType)
    SELECT ClaimToken, 'REVIEW_RELEASED' FROM mvr.TransferAttempt WHERE ClaimToken = @expectedClaim;
    COMMIT TRANSACTION;
END;
GO

-- A late response can arrive after a review release or on an obsolete claim. It must
-- independently hold overlapping work until a reviewer verifies that exact attempt.
IF OBJECT_ID(N'mvr.ReleaseUnprojectedAttempt', N'P') IS NULL
    EXEC(N'CREATE PROCEDURE mvr.ReleaseUnprojectedAttempt AS RETURN 1;');
GO
ALTER PROCEDURE mvr.ReleaseUnprojectedAttempt
    @transferId BIGINT,
    @expectedClaim UNIQUEIDENTIFIER,
    @reference VARCHAR(64)
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    IF NULLIF(LTRIM(RTRIM(@reference)), '') IS NULL THROW 51001, 'A review reference is required.', 1;
    BEGIN TRANSACTION;
    DECLARE @rc INT;
    EXEC @rc = sys.sp_getapplock @Resource = 'MimVnaRetrieval.Claim', @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 5000;
    IF @rc < 0 THROW 51000, 'Could not serialize transfer claims.', 1;
    INSERT INTO mvr.TransferAttemptEvent (ClaimToken, EventType)
    SELECT a.ClaimToken, 'LATE_ACK_RELEASED'
    FROM mvr.TransferAttempt a JOIN mvr.Transfer t ON t.TransferId = a.TransferId
    JOIN mvr.TransferAttemptEvent e ON e.ClaimToken = a.ClaimToken
    WHERE a.TransferId = @transferId AND a.ClaimToken = @expectedClaim
      AND t.Status NOT IN ('UNKNOWN','SUBMITTED')
      AND e.EventType = 'OBSERVED' AND e.Outcome = 'Accepted'
      AND NOT EXISTS (SELECT 1 FROM mvr.TransferAttemptEvent d
          WHERE d.ClaimToken = a.ClaimToken AND d.EventType IN ('BOUND','REVIEW_RELEASED','LATE_ACK_RELEASED')
            AND d.EventId > e.EventId);
    IF @@ROWCOUNT <> 1 THROW 51002, 'The attempt does not have an independent acknowledgement hold.', 1;
    DECLARE @jobId BIGINT = (SELECT JobId FROM mvr.Transfer WHERE TransferId = @transferId);
    DECLARE @detail NVARCHAR(256) = CONCAT(ORIGINAL_LOGIN(), N' / ', @reference, N' / claim ', CONVERT(VARCHAR(36), @expectedClaim));
    INSERT INTO mvr.AuditEvent (JobId, TransferId, EventType, Detail)
    VALUES (@jobId, @transferId, 'REVIEW_RELEASED', @detail);
    COMMIT TRANSACTION;
END;
GO
