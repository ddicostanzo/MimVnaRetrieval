#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Installs MimVnaRetrieval as a Windows service.

.DESCRIPTION
  Creates the data folders under -DataRoot with restricted ACLs, copies the published service into -InstallDir,
  points the installed appsettings.json at -DataRoot (data folders and token file only; other settings are kept
  on reinstall), registers the Event Log source and creates the service.
  With -DocsDir (the built artifacts\docs folder) it also deploys the documentation: user\ to DataRoot\Docs
  (readable by -SubmitterGroup, which is then required) and staff\ to InstallDir\docs (administrators and the
  service account only). -DocsDir and -SubmitterGroup are checked before anything is changed, and the two docs
  folders must not overlap (so -InstallDir and -DataRoot cannot be the same folder). The docs are deployed last,
  after the service is registered. Without -DocsDir a warning says the docs were not deployed.
  The repository the script is run from, -PublishDir and -DocsDir must be outside -DataRoot; otherwise the
  script stops before anything is changed (DataRoot\Docs would be the repository's own docs folder).
  Any failed step (including icacls / sc.exe) stops the script, except the docs step: a docs failure is a
  warning (the service is already installed) and the script can be re-run to deploy them.
  When the service account or submitter group changes, name the previous ones in -RemovePrincipal: their grants
  are removed from the data folders and Secrets (the docs folders are reset on every run anyway). The script
  warns when the service account changed and the previous one was not named.
  Runs under Windows PowerShell 5.1 and PowerShell 7. Keep this file ASCII-only.

.EXAMPLE
  dotnet publish ..\src\MimVnaRetrieval -c Release -o .\publish
  .\install-service.ps1 -PublishDir .\publish -ServiceAccount 'CORP\svc-mimvna$' -GroupManagedServiceAccount

.EXAMPLE
  # With documentation (build it first with tools\DocsBuilder); -SubmitterGroup is required with -DocsDir
  .\install-service.ps1 -PublishDir .\publish -DocsDir ..\artifacts\docs -SubmitterGroup 'CORP\mimvna-submitters' `
      -ServiceAccount 'CORP\svc-mimvna$' -GroupManagedServiceAccount

.EXAMPLE
  # Switch to a gMSA and an AD group, removing the old account's access to the data folders
  .\install-service.ps1 -PublishDir .\publish -DocsDir ..\artifacts\docs -SubmitterGroup 'CORP\mimvna-submitters' `
      -ServiceAccount 'CORP\svc-mimvna$' -GroupManagedServiceAccount -RemovePrincipal 'CORP\old.account'

.NOTES
  After install:
    1. Edit appsettings.json in the install folder (SQL server, allow-lists). The data paths are already set.
    2. Run sql\001_create_schema.sql, sql\002_hardening.sql, sql\003_transfer_recovery.sql, then sql\004_attempt_ledger.sql, and grant the service account access.
       On an upgrade, stop all workers and run migrations 002, 003 and 004 (safe to re-run).
    3. As an administrator on THIS server:  & "$InstallDir\MimVnaRetrieval.exe" protect-token
    4. Start-Service MimVnaRetrieval
    5. Only with -DocsDir: share "$DataRoot\Docs" over SMB for the submitters. The script does NOT create the
       SMB share; that stays a manual step (see the operator guide).
#>
param(
    [Parameter(Mandatory)] [string] $PublishDir,
    [Parameter(Mandatory)] [string] $ServiceAccount,
    [string] $InstallDir = 'C:\Program Files\MimVnaRetrieval',
    [string] $DataRoot   = 'D:\MimVnaRetrieval',
    [string] $SubmitterGroup = '',          # AD group allowed to drop job files and read results
    [string] $DocsDir = '',                 # built docs folder (artifacts\docs) with user\ and staff\; needs -SubmitterGroup
    [string[]] $RemovePrincipal = @(),      # previous service account or submitter group: grants removed from the data folders
    [switch] $GroupManagedServiceAccount
)

$ErrorActionPreference = 'Stop'
$ServiceName = 'MimVnaRetrieval'
Import-Module (Join-Path $PSScriptRoot 'MimVnaInstall.psm1') -Force

# Well-known SIDs, so the script also works on non-English Windows.
$Administrators = '*S-1-5-32-544'
$System = '*S-1-5-18'

# Fail on a typo before anything is changed.
Assert-AccountResolves $ServiceAccount
if ($SubmitterGroup) { Assert-AccountResolves $SubmitterGroup }
Assert-MimOutsideDataRoot -DataRoot $DataRoot -RepoRoot (Split-Path -Parent $PSScriptRoot) -PublishDir $PublishDir -DocsDir $DocsDir
Assert-MimRemovePrincipal -RemovePrincipal $RemovePrincipal -ServiceAccount $ServiceAccount -SubmitterGroup $SubmitterGroup
if ($DocsDir) { Assert-MimDocsArgs -DocsDir $DocsDir -SubmitterGroup $SubmitterGroup -InstallDir $InstallDir -DataRoot $DataRoot }

# The account the service runs as now, read before anything changes it.
$previousAccount = (Get-CimInstance Win32_Service -Filter "Name='$ServiceName'" -ErrorAction SilentlyContinue).StartName

if (Get-Service $ServiceName -ErrorAction SilentlyContinue) {
    Stop-Service $ServiceName -ErrorAction SilentlyContinue
}

New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
$settingsPath = Join-Path $InstallDir 'appsettings.json'
$keepSettings = Test-Path $settingsPath
Copy-Item (Join-Path $PublishDir '*') $InstallDir -Recurse -Force -Exclude $(if ($keepSettings) { 'appsettings.json' } else { @() })

# Data folders. The service never creates these itself (a runtime-created folder would inherit the volume's
# default ACL); it refuses to start if one is missing.
$dataFolders = 'Inbox', 'Processing', 'Completed', 'Rejected', 'Archive'
foreach ($d in $dataFolders + 'Secrets') {
    New-Item -ItemType Directory -Force -Path (Join-Path $DataRoot $d) | Out-Null
}

# All data folders hold PHI: no inherited access.
foreach ($d in $dataFolders) {
    $p = Join-Path $DataRoot $d
    Invoke-Native { icacls $p /inheritance:r /grant:r "${Administrators}:(OI)(CI)F" "${System}:(OI)(CI)F" "${ServiceAccount}:(OI)(CI)M" } "icacls on $p"
}
# Submitters may drop files into Inbox and read results and error reports. They get NO access to Processing or
# Archive: those hold the original job files, which contain MRNs.
if ($SubmitterGroup) {
    Invoke-Native { icacls (Join-Path $DataRoot 'Inbox')     /grant "${SubmitterGroup}:(OI)(CI)W" }  'icacls grant on Inbox'
    Invoke-Native { icacls (Join-Path $DataRoot 'Completed') /grant "${SubmitterGroup}:(OI)(CI)RX" } 'icacls grant on Completed'
    Invoke-Native { icacls (Join-Path $DataRoot 'Rejected')  /grant "${SubmitterGroup}:(OI)(CI)RX" } 'icacls grant on Rejected'
}
$secrets = Join-Path $DataRoot 'Secrets'
Invoke-Native { icacls $secrets /inheritance:r /grant:r "${Administrators}:(OI)(CI)F" "${System}:(OI)(CI)F" "${ServiceAccount}:(OI)(CI)R" } "icacls on $secrets"
# A previous service account or submitter group keeps its grants unless removed: /grant:r replaces only the
# entries of the accounts it names.
foreach ($d in $dataFolders + 'Secrets') {
    Remove-MimFolderGrants -Path (Join-Path $DataRoot $d) -Principal $RemovePrincipal
}

# Earlier versions moved original job files (with MRNs) into Completed/Rejected. Flag any left behind.
foreach ($d in 'Completed', 'Rejected') {
    $left = @(Get-ChildItem (Join-Path $DataRoot $d) -Filter '*.mimjob' -File -ErrorAction SilentlyContinue)
    if ($left.Count -gt 0) {
        Write-Warning ("{0} original job file(s) in {1} are readable by the submitter group. Move them to {2}: Move-Item '{1}\*.mimjob' '{2}'" -f $left.Count, (Join-Path $DataRoot $d), (Join-Path $DataRoot 'Archive'))
    }
}

# Point the installed settings at DataRoot (other settings are left untouched).
foreach ($change in Set-MimDataRootPaths -SettingsPath $settingsPath -DataRoot $DataRoot) {
    Write-Host "appsettings.json: $change"
}

if (-not [System.Diagnostics.EventLog]::SourceExists($ServiceName)) {
    # New-EventLog does not exist in PowerShell 7; the .NET API works in both.
    [System.Diagnostics.EventLog]::CreateEventSource($ServiceName, 'Application')
}

$exe = Join-Path $InstallDir 'MimVnaRetrieval.exe'
if (-not (Get-Service $ServiceName -ErrorAction SilentlyContinue)) {
    if ($GroupManagedServiceAccount) {
        Invoke-Native { sc.exe create $ServiceName binPath= "`"$exe`"" start= delayed-auto obj= $ServiceAccount DisplayName= 'MIM VNA Retrieval' } 'sc.exe create'
    } else {
        $cred = Get-Credential -UserName $ServiceAccount -Message 'Password for the service account'
        New-Service -Name $ServiceName -BinaryPathName "`"$exe`"" -DisplayName 'MIM VNA Retrieval' `
                    -StartupType Automatic -Credential $cred | Out-Null
    }
} else {
    # Re-run: apply a changed account. A gMSA needs no password; a normal account does, so only warn.
    $current = (Get-CimInstance Win32_Service -Filter "Name='$ServiceName'").StartName
    if ($current -ne $ServiceAccount) {
        if ($GroupManagedServiceAccount) {
            Invoke-Native { sc.exe config $ServiceName obj= $ServiceAccount } 'sc.exe config obj'
        } else {
            Write-Warning "The service runs as '$current', not '$ServiceAccount'. Change it in services.msc (a password is needed)."
        }
    }
}
# Same start type whichever way the service was created.
Invoke-Native { sc.exe config $ServiceName start= delayed-auto } 'sc.exe config start'
Invoke-Native { sc.exe description $ServiceName 'Processes .mimjob files: VNA -> MIM receiver -> destination patient list via the MIM Assistant API.' } 'sc.exe description'
Invoke-Native { sc.exe failure $ServiceName reset= 86400 actions= restart/60000/restart/60000/restart/300000 } 'sc.exe failure'
$previousWarning = Get-MimPreviousAccountWarning -Previous $previousAccount -ServiceAccount $ServiceAccount -RemovePrincipal $RemovePrincipal
if ($previousWarning) { Write-Warning $previousWarning }

# Documentation: user pages for the submitters, staff pages for administrators and the service account.
# Deployed last, after the service is registered, so a docs failure cannot leave the install half-done.
if ($DocsDir) {
    try {
        Publish-MimDocsFolder -Source (Join-Path $DocsDir 'user') -Destination (Join-Path $DataRoot 'Docs') `
            -ServiceAccount $ServiceAccount -SubmitterGroup $SubmitterGroup
        Publish-MimDocsFolder -Source (Join-Path $DocsDir 'staff') -Destination (Join-Path $InstallDir 'docs') `
            -ServiceAccount $ServiceAccount
    } catch {
        Write-Warning "Docs deployment failed: $($_.Exception.Message). The service itself is installed. Fix the cause and re-run with -DocsDir to deploy the docs."
    }
} else {
    Write-Warning 'Docs were not deployed (no -DocsDir). Re-run with -DocsDir <artifacts\docs> and -SubmitterGroup to deploy them.'
}

Write-Host "Installed. Next: review $settingsPath (SQL server, allow-lists), run SQL scripts 001 through 004 (upgrade: stop all workers, apply 002 through 004), run 'MimVnaRetrieval.exe protect-token', then Start-Service $ServiceName."
