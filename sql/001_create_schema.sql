/*
  MIM VNA Retrieval service - database schema (SQL Server 2016+)
  Run once against an empty database, e.g.  CREATE DATABASE MimVnaRetrieval;  then run 002_*.sql and later.
  Contains PHI (MRNs, Study/Series UIDs, descriptions). Restrict access accordingly.
*/
-- One-time baseline: if the schema already exists, do nothing (run the later migrations instead).
IF SCHEMA_ID('mvr') IS NOT NULL
BEGIN
    RAISERROR('Schema mvr already exists; 001 is a one-time baseline and was skipped. Run 002 and later only.', 10, 1) WITH NOWAIT;
    SET NOEXEC ON;
END
GO
SET XACT_ABORT ON;
BEGIN TRANSACTION;
GO
CREATE SCHEMA mvr;
GO

CREATE TABLE mvr.Job (
    JobId               BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Job PRIMARY KEY,
    JobName             NVARCHAR(64)   NOT NULL,
    Owner               NVARCHAR(128)  NOT NULL,
    Description         NVARCHAR(512)  NULL,
    Protocol            NVARCHAR(64)   NULL,
    SourceFileName      NVARCHAR(260)  NOT NULL,
    ProcessingFilePath  NVARCHAR(400)  NOT NULL,
    SourceFileSha256    CHAR(64)       NOT NULL,
    SourceName          NVARCHAR(128)  NOT NULL,
    SourceLocationJson  NVARCHAR(MAX)  NOT NULL,
    StagingName         NVARCHAR(128)  NOT NULL,
    StagingLocationJson NVARCHAR(MAX)  NOT NULL,
    StagingListName     NVARCHAR(128)  NOT NULL,
    StagingListJson     NVARCHAR(MAX)  NOT NULL,
    DestinationName     NVARCHAR(128)  NOT NULL,
    DestinationJson     NVARCHAR(MAX)  NOT NULL,
    FinalOperation      VARCHAR(8)     NOT NULL CONSTRAINT CK_Job_FinalOp CHECK (FinalOperation IN ('COPY','MOVE')),
    WindowDays          INT            NOT NULL,
    Modalities          NVARCHAR(128)  NOT NULL,
    ExcludeSeries       NVARCHAR(2048) NULL,
    SelectionRule       VARCHAR(32)    NOT NULL,
    MaxConcurrent       INT            NULL,
    RequestCount        INT            NOT NULL,
    Status              VARCHAR(32)    NOT NULL,
    CancelRequested     BIT            NOT NULL CONSTRAINT DF_Job_Cancel DEFAULT (0),
    ResultsWritten      BIT            NOT NULL CONSTRAINT DF_Job_Results DEFAULT (0),
    CreatedAt           DATETIMEOFFSET NOT NULL CONSTRAINT DF_Job_Created DEFAULT (SYSDATETIMEOFFSET()),
    StartedAt           DATETIMEOFFSET NULL,
    CompletedAt         DATETIMEOFFSET NULL
);
CREATE UNIQUE INDEX UX_Job_Sha256 ON mvr.Job (SourceFileSha256);
CREATE INDEX IX_Job_Status ON mvr.Job (Status);

CREATE TABLE mvr.Request (
    RequestPk                BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Request PRIMARY KEY,
    JobId                    BIGINT        NOT NULL CONSTRAINT FK_Request_Job REFERENCES mvr.Job (JobId),
    RequestId                NVARCHAR(64)  NOT NULL,
    LineNumber               INT           NOT NULL,
    Mrn                      NVARCHAR(32)  NOT NULL,
    ReferenceDate            DATE          NOT NULL,
    WindowStart              DATE          NOT NULL,
    WindowEnd                DATE          NOT NULL,
    StudyDescriptionContains NVARCHAR(128) NULL,
    Comment                  NVARCHAR(256) NULL,
    Status                   VARCHAR(32)   NOT NULL,
    MatchedStudyCount        INT           NULL,
    SelectedSeriesCount      INT           NULL,
    Message                  NVARCHAR(1024) NULL,
    UpdatedAt                DATETIMEOFFSET NOT NULL CONSTRAINT DF_Request_Updated DEFAULT (SYSDATETIMEOFFSET()),
    CONSTRAINT UX_Request_JobRequest UNIQUE (JobId, RequestId)
);
CREATE INDEX IX_Request_Status ON mvr.Request (Status) INCLUDE (JobId);

/* One row per POST /transfer we intend to make.
   RETRIEVE: VNA -> MIM DICOM receiver (staging AE), one per MRN x modality x merged window.
   COPY:     staging patient list -> destination patient list, selected SeriesInstanceUIDs. */
CREATE TABLE mvr.Transfer (
    TransferId          BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Transfer PRIMARY KEY,
    JobId               BIGINT         NOT NULL CONSTRAINT FK_Transfer_Job REFERENCES mvr.Job (JobId),
    Kind                VARCHAR(16)    NOT NULL CONSTRAINT CK_Transfer_Kind CHECK (Kind IN ('RETRIEVE','COPY')),
    RequestPk           BIGINT         NULL CONSTRAINT FK_Transfer_Request REFERENCES mvr.Request (RequestPk),
    Mrn                 NVARCHAR(32)   NULL,
    Modality            VARCHAR(16)    NULL,
    WindowStart         DATE           NULL,
    WindowEnd           DATE           NULL,
    Status              VARCHAR(16)    NOT NULL, -- PENDING, UNKNOWN, SUBMITTED, FINISHED, NO_SERIES, FAILED, CANCELLED
    PayloadJson         NVARCHAR(MAX)  NOT NULL, -- exact body sent to POST /transfer
    ExpectedSeriesCount INT            NULL,
    Attempts            INT            NOT NULL CONSTRAINT DF_Transfer_Attempts DEFAULT (0),
    NextAttemptAt       DATETIMEOFFSET NULL,
    SubmittedAt         DATETIMEOFFSET NULL,
    MimJobId            VARCHAR(64)    NULL,
    AdditionalMimJobIds VARCHAR(1024)  NULL,
    MimStatus           VARCHAR(32)    NULL,
    LastCheckedAt       DATETIMEOFFSET NULL,
    CompletedAt         DATETIMEOFFSET NULL,
    SeriesCount         INT            NULL,
    FailureReason       NVARCHAR(2048) NULL,
    CreatedAt           DATETIMEOFFSET NOT NULL CONSTRAINT DF_Transfer_Created DEFAULT (SYSDATETIMEOFFSET())
);
CREATE UNIQUE INDEX UX_Transfer_MimJobId ON mvr.Transfer (MimJobId) WHERE MimJobId IS NOT NULL;
CREATE INDEX IX_Transfer_KindStatus ON mvr.Transfer (Kind, Status) INCLUDE (JobId, NextAttemptAt);
CREATE INDEX IX_Transfer_Job ON mvr.Transfer (JobId);

CREATE TABLE mvr.RequestRetrieval (
    RequestPk  BIGINT NOT NULL CONSTRAINT FK_RR_Request REFERENCES mvr.Request (RequestPk),
    TransferId BIGINT NOT NULL CONSTRAINT FK_RR_Transfer REFERENCES mvr.Transfer (TransferId),
    CONSTRAINT PK_RequestRetrieval PRIMARY KEY (RequestPk, TransferId)
);
CREATE INDEX IX_RR_Transfer ON mvr.RequestRetrieval (TransferId);

/* Series MIM reported for a FINISHED retrieval (job-history series list). */
CREATE TABLE mvr.RetrievedSeries (
    TransferId        BIGINT        NOT NULL CONSTRAINT FK_RS_Transfer REFERENCES mvr.Transfer (TransferId),
    SeriesInstanceUid VARCHAR(128)  NOT NULL,
    StudyInstanceUid  VARCHAR(128)  NULL,
    StudyDate         DATE          NULL,
    StudyDateTime     VARCHAR(40)   NULL,
    Modality          VARCHAR(16)   NULL,
    StudyDescription  NVARCHAR(256) NULL,
    SeriesDescription NVARCHAR(256) NULL,
    PatientId         NVARCHAR(64)  NULL,
    CONSTRAINT PK_RetrievedSeries PRIMARY KEY (TransferId, SeriesInstanceUid)
);

/* Selection decision for every series considered by a request. */
CREATE TABLE mvr.RequestSeries (
    RequestPk         BIGINT        NOT NULL CONSTRAINT FK_ReqS_Request REFERENCES mvr.Request (RequestPk),
    SeriesInstanceUid VARCHAR(128)  NOT NULL,
    StudyInstanceUid  VARCHAR(128)  NULL,
    StudyDate         DATE          NULL,
    Modality          VARCHAR(16)   NULL,
    StudyDescription  NVARCHAR(256) NULL,
    SeriesDescription NVARCHAR(256) NULL,
    Selected          BIT           NOT NULL,
    Reason            VARCHAR(64)   NOT NULL,
    CopyTransferId    BIGINT        NULL CONSTRAINT FK_ReqS_Transfer REFERENCES mvr.Transfer (TransferId),
    CONSTRAINT PK_RequestSeries PRIMARY KEY (RequestPk, SeriesInstanceUid)
);
CREATE INDEX IX_ReqS_CopyTransfer ON mvr.RequestSeries (CopyTransferId) INCLUDE (SeriesInstanceUid);

CREATE TABLE mvr.AuditEvent (
    AuditEventId BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AuditEvent PRIMARY KEY,
    EventTime    DATETIMEOFFSET NOT NULL CONSTRAINT DF_Audit_Time DEFAULT (SYSDATETIMEOFFSET()),
    JobId        BIGINT         NULL,
    TransferId   BIGINT         NULL,
    EventType    VARCHAR(64)    NOT NULL,
    Detail       NVARCHAR(2048) NULL
);
CREATE INDEX IX_Audit_Job ON mvr.AuditEvent (JobId, EventTime);
GO

/* Operator view: progress per job (no MRNs). */
CREATE VIEW mvr.vJobProgress AS
SELECT  j.JobId, j.JobName, j.Owner, j.DestinationName, j.Status, j.CancelRequested,
        j.CreatedAt, j.StartedAt, j.CompletedAt, j.RequestCount,
        SUM(CASE WHEN r.Status = 'PENDING'         THEN 1 ELSE 0 END) AS RequestsPending,
        SUM(CASE WHEN r.Status = 'COPYING'         THEN 1 ELSE 0 END) AS RequestsCopying,
        SUM(CASE WHEN r.Status = 'COMPLETED'       THEN 1 ELSE 0 END) AS RequestsCompleted,
        SUM(CASE WHEN r.Status = 'NO_MATCH'        THEN 1 ELSE 0 END) AS RequestsNoMatch,
        SUM(CASE WHEN r.Status = 'REVIEW_REQUIRED' THEN 1 ELSE 0 END) AS RequestsReview,
        SUM(CASE WHEN r.Status = 'FAILED'          THEN 1 ELSE 0 END) AS RequestsFailed,
        SUM(CASE WHEN r.Status = 'CANCELLED'       THEN 1 ELSE 0 END) AS RequestsCancelled
FROM    mvr.Job j
LEFT JOIN mvr.Request r ON r.JobId = j.JobId
GROUP BY j.JobId, j.JobName, j.Owner, j.DestinationName, j.Status, j.CancelRequested,
         j.CreatedAt, j.StartedAt, j.CompletedAt, j.RequestCount;
GO
COMMIT TRANSACTION;
GO
SET NOEXEC OFF;
GO

/* Grant the service account access (replace the login name):
CREATE USER [CORP\svc-mimvna$] FOR LOGIN [CORP\svc-mimvna$];
GRANT SELECT, INSERT, UPDATE ON SCHEMA::mvr TO [CORP\svc-mimvna$];
*/
