# R4: Deploy script can leave PHI folders unprotected and still report success

## Problem
**Actual:**
- **`-DataRoot` is not propagated:** the script locked down `-DataRoot` but never wrote it into
  `appsettings.json`, so the service used the hard-coded `D:\MimVnaRetrieval\...` paths.
- **The service created folders itself:** `Directory.CreateDirectory` in `IntakeWorker`, `ResultWriter` and
  `TokenStore.Save` gave any missing folder the volume's default ACL.
- **Native failures were ignored:** `$ErrorActionPreference='Stop'` does not cover native commands, so
  `icacls`/`sc.exe` failures (for example a mistyped account) went unnoticed and the script still printed
  "Installed."
- **PowerShell 7:** `New-EventLog` does not exist there.

**Expected:** the service uses exactly the folders the script secured, any failed step stops the install, and the
script runs under 5.1 and 7.

## Root cause (confidence HIGH)
Configuration and ACL setup were two separate sources of truth, the service backstopped missing folders by
creating them, and no native exit codes were checked.

## Evidence (Pass 1)
- Native-call table: 6 `icacls`/`sc.exe` calls, none checked.
- Path keys: `Service:{Inbox,Processing,Completed,Rejected}Path` and `MimApi:TokenFile`. The deepest nesting is
  4 levels, so `ConvertTo-Json` in 5.1 (default depth 2) would corrupt `Logging.EventLog.LogLevel`, which rules out
  a JSON round-trip.
- The script was already pure ASCII with no BOM.
- Red feedback loop: the Pester suite (8 of 11 failing before the change) and the xUnit
  `Saving_the_token_does_not_create_the_secrets_folder`.

## Fix
- New `deploy/MimVnaInstall.psm1`:
  - `Set-MimDataRootPaths` rewrites only the 6 path keys in place, adds `ArchivePath` to settings files from older
    installs, throws if a key is missing, and returns the changes.
  - `Invoke-Native` throws on a non-zero `$LASTEXITCODE`.
  - `Assert-AccountResolves` checks that an account resolves to a SID.
- `install-service.ps1`:
  - resolves accounts before changing anything and wraps every `icacls`/`sc.exe` call in `Invoke-Native`;
  - uses well-known SIDs for Administrators and SYSTEM (works on localized Windows);
  - creates and locks down `Archive`, then rewrites the settings paths and prints the changes;
  - uses `[EventLog]::CreateEventSource` instead of `New-EventLog`;
  - is still ASCII-only.
- Service:
  - `ServiceOptions.MissingDataFolders()`;
  - `IntakeWorker` throws at startup if a folder is missing, which stops the host, instead of creating it;
  - `ResultWriter` no longer creates `Completed`;
  - `TokenStore.Save` throws `DirectoryNotFoundException` (the CLI prints it) instead of creating `Secrets`.

## Tests
- `tests/deploy/MimVnaInstall.Tests.ps1` (Pester 3.4, Windows PowerShell 5.1): 11 tests. They cover the path
  rewrite (keys, untouched settings, the depth regression), adding ArchivePath, a missing key, `Invoke-Native`,
  `Assert-AccountResolves`, a 5.1 parse check, ASCII-only, no `New-EventLog` call (checked on the AST), and the
  Archive folder. All 11 pass under 5.1.
  - **Under pwsh 7 with Pester 3.4,** the three `Should Throw` assertions fail because of Pester 3.4 itself. The
    functions were checked directly in pwsh 7 and throw as intended. Both files parse with 0 errors in pwsh 7.
- `tests/MimVnaRetrieval.Tests/DataFolderTests.cs`: `Missing_data_folders_are_reported`, and
  `Saving_the_token_does_not_create_the_secrets_folder` (red before, green after).

## Not covered
- The script was not run end to end: that needs administrator rights and real accounts.
- The interactive `Get-Credential` path is untestable.
- The other deploy findings in the review were not addressed: a changed service account isn't applied on re-run,
  stale publish files are left behind, and the start type differs between the two install paths.
