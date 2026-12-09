/*
  MIM VNA Retrieval - migration 002 (after 001_create_schema.sql).
  Safe to run more than once: every change is guarded. Run against the existing database, e.g. in SSMS or
    sqlcmd -S <server> -d MimVnaRetrieval -i sql\002_hardening.sql
  Changes:
    - mvr.SchemaVersion records applied migrations.
    - Transfer.AdditionalMimJobIds widened to VARCHAR(MAX): one submission can return many MIM job IDs, and a
      truncation error after MIM accepted the request used to strand the transfer.
    - Indexes matching the engine's per-tick queries (Transfer by Status; Transfer by Job+Status; Job by file path).
    - Transfer.ClaimToken: identifies the current submission claim, so an engine instance holding an older claim of
      the same row cannot overwrite a newer one.
    - CHECK constraints on status columns, matching JobStatus / RequestStatus / TransferStatus in Repository.cs.
      If one fails to add, a row holds an unexpected status: investigate before forcing it.
*/
SET XACT_ABORT ON;
SET NOCOUNT ON;
GO

IF OBJECT_ID(N'mvr.SchemaVersion', N'U') IS NULL
    CREATE TABLE mvr.SchemaVersion (
        Version   INT            NOT NULL CONSTRAINT PK_SchemaVersion PRIMARY KEY,
        Name      VARCHAR(128)   NOT NULL,
        AppliedAt DATETIMEOFFSET NOT NULL CONSTRAINT DF_SchemaVersion_Applied DEFAULT (SYSDATETIMEOFFSET())
    );
GO
IF NOT EXISTS (SELECT 1 FROM mvr.SchemaVersion WHERE Version = 1)
    INSERT INTO mvr.SchemaVersion (Version, Name) VALUES (1, '001_create_schema');
GO

-- Wider job-id list.
IF EXISTS (SELECT 1 FROM sys.columns
           WHERE object_id = OBJECT_ID(N'mvr.Transfer') AND name = N'AdditionalMimJobIds' AND max_length <> -1)
    ALTER TABLE mvr.Transfer ALTER COLUMN AdditionalMimJobIds VARCHAR(MAX) NULL;
GO

-- Submission claim token.
IF COL_LENGTH(N'mvr.Transfer', N'ClaimToken') IS NULL
    ALTER TABLE mvr.Transfer ADD ClaimToken UNIQUEIDENTIFIER NULL;
GO

-- Indexes for the queries the engine runs every tick.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'mvr.Transfer') AND name = N'IX_Transfer_Status')
    CREATE INDEX IX_Transfer_Status ON mvr.Transfer (Status) INCLUDE (Kind, JobId, NextAttemptAt);
GO
IF EXISTS (SELECT 1 FROM sys.indexes i
           WHERE i.object_id = OBJECT_ID(N'mvr.Transfer') AND i.name = N'IX_Transfer_Job'
             AND (SELECT COUNT(*) FROM sys.index_columns ic
                  WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal > 0) = 1)
    CREATE INDEX IX_Transfer_Job ON mvr.Transfer (JobId, Status) WITH (DROP_EXISTING = ON);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'mvr.Job') AND name = N'IX_Job_ProcessingFilePath')
    CREATE INDEX IX_Job_ProcessingFilePath ON mvr.Job (ProcessingFilePath);
GO

-- Status values.
IF OBJECT_ID(N'mvr.CK_Job_Status', N'C') IS NULL
    ALTER TABLE mvr.Job WITH CHECK ADD CONSTRAINT CK_Job_Status
        CHECK (Status IN ('VALIDATED', 'RUNNING', 'COMPLETED', 'COMPLETED_WITH_ISSUES', 'CANCELLED'));
GO
IF OBJECT_ID(N'mvr.CK_Request_Status', N'C') IS NULL
    ALTER TABLE mvr.Request WITH CHECK ADD CONSTRAINT CK_Request_Status
        CHECK (Status IN ('PENDING', 'COPYING', 'COMPLETED', 'NO_MATCH', 'REVIEW_REQUIRED', 'FAILED', 'CANCELLED'));
GO
IF OBJECT_ID(N'mvr.CK_Transfer_Status', N'C') IS NULL
    ALTER TABLE mvr.Transfer WITH CHECK ADD CONSTRAINT CK_Transfer_Status
        CHECK (Status IN ('PENDING', 'UNKNOWN', 'SUBMITTED', 'FINISHED', 'NO_SERIES', 'FAILED', 'CANCELLED'));
GO

IF NOT EXISTS (SELECT 1 FROM mvr.SchemaVersion WHERE Version = 2)
    INSERT INTO mvr.SchemaVersion (Version, Name) VALUES (2, '002_hardening');
GO
