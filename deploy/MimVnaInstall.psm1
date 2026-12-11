# Helpers for install-service.ps1. Keep this file ASCII-only: Windows PowerShell 5.1 reads BOM-less files as
# Windows-1252, and a non-ASCII character can break parsing.

Set-StrictMode -Version 2.0

function Invoke-Native {
    <#
    .SYNOPSIS
      Runs a native command (icacls, sc.exe) and throws if it fails. $ErrorActionPreference = 'Stop' does not
      apply to native commands, so without this a failed ACL change would be silently ignored.
    #>
    param(
        [Parameter(Mandatory)] [scriptblock] $Command,
        [Parameter(Mandatory)] [string] $What
    )
    $output = & $Command 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "$What failed (exit code $LASTEXITCODE): $($output -join ' ')"
    }
}

function Assert-AccountResolves {
    <#
    .SYNOPSIS
      Throws unless the account or group name resolves to a SID, so a typo fails before any ACL is changed.
    #>
    param([Parameter(Mandatory)] [string] $Name)
    try {
        $null = ([System.Security.Principal.NTAccount] $Name).Translate([System.Security.Principal.SecurityIdentifier])
    } catch {
        throw "Account '$Name' could not be resolved. Check the spelling (DOMAIN\name, gMSA names end in '$')."
    }
}

function Set-MimDataRootPaths {
    <#
    .SYNOPSIS
      Points the data-folder settings and the token file in appsettings.json at DataRoot.
    .DESCRIPTION
      Rewrites only these keys, in place, so operator edits elsewhere in the file survive a reinstall:
        Service:InboxPath, ProcessingPath, CompletedPath, RejectedPath, ArchivePath and MimApi:TokenFile.
      A targeted text rewrite is used because ConvertTo-Json in PowerShell 5.1 truncates nested objects at
      depth 2. ArchivePath is added if the file predates it. Returns one "key: old -> new" line per change.
    #>
    param(
        [Parameter(Mandatory)] [string] $SettingsPath,
        [Parameter(Mandatory)] [string] $DataRoot
    )
    # Plain string joins, not Join-Path: Join-Path fails when the drive does not exist on the machine running this.
    $root = ($DataRoot -replace '/', '\').TrimEnd('\')
    $targets = [ordered]@{
        InboxPath      = $root + '\Inbox'
        ProcessingPath = $root + '\Processing'
        CompletedPath  = $root + '\Completed'
        RejectedPath   = $root + '\Rejected'
        ArchivePath    = $root + '\Archive'
        TokenFile      = $root + '\Secrets\mim-assistant-token.bin'
    }

    $text = [System.IO.File]::ReadAllText($SettingsPath)

    if ($text -notmatch '"ArchivePath"\s*:') {
        # Insert right after the RejectedPath value; whatever followed it (a comma or the closing brace) is kept.
        $m = [regex]::Match($text, '(?m)^(?<indent>[ \t]*)"RejectedPath"\s*:\s*"(?:[^"\\]|\\.)*"')
        if (-not $m.Success) { throw "RejectedPath not found in $SettingsPath; cannot add ArchivePath." }
        $newline = if ($text.Contains("`r`n")) { "`r`n" } else { "`n" }
        $text = $text.Insert($m.Index + $m.Length, ',' + $newline + $m.Groups['indent'].Value + '"ArchivePath": ""')
    }

    $changes = @()
    foreach ($key in $targets.Keys) {
        $pattern = '("' + $key + '"\s*:\s*")((?:[^"\\]|\\.)*)(")'
        $m = [regex]::Match($text, $pattern)
        if (-not $m.Success) { throw "Key '$key' not found in $SettingsPath." }
        $old = $m.Groups[2].Value -replace '\\\\', '\'
        $escaped = $targets[$key] -replace '\\', '\\'
        $text = $text.Remove($m.Groups[2].Index, $m.Groups[2].Length).Insert($m.Groups[2].Index, $escaped)
        if ($old -ne $targets[$key]) { $changes += "${key}: '$old' -> '$($targets[$key])'" }
    }

    # Write back as UTF-8 without BOM, like the published file.
    [System.IO.File]::WriteAllText($SettingsPath, $text, (New-Object System.Text.UTF8Encoding($false)))
    return $changes
}

function Assert-MimDocsDir {
    <#
    .SYNOPSIS
      Throws unless the built docs folder has both user\index.html and staff\index.html.
    #>
    param([Parameter(Mandatory)] [string] $DocsDir)
    foreach ($page in 'user\index.html', 'staff\index.html') {
        $path = Join-Path $DocsDir $page
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "-DocsDir '$DocsDir' is missing $page. Build the docs first (artifacts\docs)."
        }
    }
}

function Assert-MimOutsideDataRoot {
    <#
    .SYNOPSIS
      Throws when the repository root, -PublishDir or -DocsDir is -DataRoot or inside it. Run before anything is changed.
    .DESCRIPTION
      The user docs are deployed to DataRoot\Docs. Windows folder names ignore case, so with the repository inside
      DataRoot that is the repository's own docs folder, and the deploy empties it. The repository files would also
      sit next to the data folders, on the share the submitters use. Relative paths are resolved against the current
      location; case and a trailing backslash are ignored.
    #>
    param(
        [Parameter(Mandatory)] [string] $DataRoot,
        [string] $RepoRoot = '',
        [string] $PublishDir = '',
        [string] $DocsDir = ''
    )
    # GetFullPath, not the PowerShell provider: it also works for a drive that is not mapped (yet).
    $here = (Get-Location -PSProvider FileSystem).ProviderPath
    $resolve = { param($p) [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($here, $p)).TrimEnd('\') + '\' }
    $root = & $resolve $DataRoot
    $checks = @(
        @{ Name = 'The repository (the folder install-service.ps1 is run from)'; Path = $RepoRoot },
        @{ Name = '-PublishDir'; Path = $PublishDir },
        @{ Name = '-DocsDir'; Path = $DocsDir }
    )
    foreach ($c in $checks) {
        if (-not $c.Path) { continue }
        $full = & $resolve $c.Path
        if ($full.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw ("{0} ({1}) is -DataRoot ({2}) or inside it. The docs deploy would overwrite DataRoot\Docs and the files would be on the submitters' share. Place the repository, publish and docs folders outside -DataRoot and run the script from there." -f $c.Name, $full.TrimEnd('\'), $root.TrimEnd('\'))
        }
    }
}

function ConvertTo-MimSid {
    # DOMAIN\name or *S-1-... to a SecurityIdentifier; $null when it does not resolve.
    param([Parameter(Mandatory)] [string] $Name)
    try {
        if ($Name.StartsWith('*')) { return New-Object System.Security.Principal.SecurityIdentifier ($Name.Substring(1)) }
        return ([System.Security.Principal.NTAccount] $Name).Translate([System.Security.Principal.SecurityIdentifier])
    } catch {
        return $null
    }
}

function Assert-MimRemovePrincipal {
    <#
    .SYNOPSIS
      Validates -RemovePrincipal for install-service.ps1. Run before anything is changed.
    .DESCRIPTION
      Each entry must resolve to a SID (DOMAIN\name, or *S-1-... for an account that was deleted) and must not be
      the new service account, the new submitter group, Administrators or SYSTEM: removing one of those would cut
      the access the install has just granted. Compared by SID, so a different spelling cannot slip through.
    #>
    param(
        [string[]] $RemovePrincipal = @(),
        [Parameter(Mandatory)] [string] $ServiceAccount,
        [string] $SubmitterGroup = ''
    )
    $keep = @(
        @{ What = 'Administrators'; Sid = 'S-1-5-32-544' },
        @{ What = 'SYSTEM'; Sid = 'S-1-5-18' }
    )
    $svcSid = ConvertTo-MimSid $ServiceAccount
    if ($svcSid) { $keep += @{ What = 'the new service account'; Sid = $svcSid.Value } }
    if ($SubmitterGroup) {
        $grpSid = ConvertTo-MimSid $SubmitterGroup
        if ($grpSid) { $keep += @{ What = 'the new submitter group'; Sid = $grpSid.Value } }
    }
    foreach ($p in $RemovePrincipal) {
        if (-not $p) { continue }
        $sid = ConvertTo-MimSid $p
        if (-not $sid) {
            throw "-RemovePrincipal '$p' could not be resolved. Use DOMAIN\name, or *S-1-... for an account that no longer exists."
        }
        foreach ($k in $keep) {
            if ($sid.Value -eq $k.Sid) {
                throw "-RemovePrincipal '$p' is $($k.What). It must keep its access to the data folders."
            }
        }
    }
}

function Remove-MimFolderGrants {
    <#
    .SYNOPSIS
      Removes every grant of each principal from a folder and everything below it (icacls /remove:g ... /T).
    .DESCRIPTION
      /grant:r only replaces the entries of the accounts it names, so a previous service account or submitter
      group keeps its access to the data folders unless it is removed. /T also reaches files with explicit
      entries, such as a job file that kept its ACL when it was moved between folders.
    #>
    param(
        [Parameter(Mandatory)] [string] $Path,
        [string[]] $Principal = @()
    )
    foreach ($p in $Principal) {
        if (-not $p) { continue }
        Invoke-MimIcacls -Path $Path -AclArgs @('/remove:g', $p, '/T')
    }
}

function Get-MimPreviousAccountWarning {
    <#
    .SYNOPSIS
      Returns a warning when the service account changed and the previous one is not in -RemovePrincipal, else $null.
    #>
    param(
        [string] $Previous = '',
        [Parameter(Mandatory)] [string] $ServiceAccount,
        [string[]] $RemovePrincipal = @()
    )
    if (-not $Previous) { return $null }
    $prevSid = ConvertTo-MimSid $Previous
    $same = {
        param($a, $b)
        $sa = ConvertTo-MimSid $b
        if ($prevSid -and $sa) { return $prevSid.Value -eq $sa.Value }
        return [string]::Equals($a, $b, [System.StringComparison]::OrdinalIgnoreCase)
    }
    if (& $same $Previous $ServiceAccount) { return $null }
    foreach ($p in $RemovePrincipal) {
        if ($p -and (& $same $Previous $p)) { return $null }
    }
    return "The service ran as '$Previous' before. That account still has access to the data folders and Secrets. Re-run with -RemovePrincipal '$Previous' to remove it."
}

function Assert-MimDocsArgs {
    <#
    .SYNOPSIS
      Validates -DocsDir and -SubmitterGroup for install-service.ps1. Run before anything is changed.
    .DESCRIPTION
      The user docs are shared with the submitter group, so -SubmitterGroup is required with -DocsDir.
      With -InstallDir and -DataRoot it also refuses destinations that overlap: user pages go to
      DataRoot\Docs and staff pages to InstallDir\docs, and if those are the same folder (or one is inside the
      other) the staff publish would replace the user pages and lock the submitters out.
    #>
    param(
        [Parameter(Mandatory)] [string] $DocsDir,
        [string] $SubmitterGroup = '',
        [string] $InstallDir = '',
        [string] $DataRoot = ''
    )
    Assert-MimDocsDir $DocsDir
    if (-not $SubmitterGroup) {
        throw '-SubmitterGroup is required with -DocsDir (the user docs are shared with the submitter group).'
    }
    if ($InstallDir -and $DataRoot) {
        $userDocs  = [System.IO.Path]::GetFullPath((Join-Path $DataRoot 'Docs')).TrimEnd('\') + '\'
        $staffDocs = [System.IO.Path]::GetFullPath((Join-Path $InstallDir 'docs')).TrimEnd('\') + '\'
        if ($userDocs.StartsWith($staffDocs, [System.StringComparison]::OrdinalIgnoreCase) -or
            $staffDocs.StartsWith($userDocs, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw ("The user docs folder ({0}) and the staff docs folder ({1}) overlap. Use a -DataRoot whose Docs folder is separate from -InstallDir\docs." -f $userDocs.TrimEnd('\'), $staffDocs.TrimEnd('\'))
        }
    }
}

function Get-MimDocsAclArguments {
    <#
    .SYNOPSIS
      Builds the icacls arguments (after the path) for a docs folder.
    .DESCRIPTION
      Inheritance removed; Administrators and SYSTEM full control; the service account read; and, when
      -SubmitterGroup is given, that group read and execute. All with (OI)(CI) so copied files inherit.
      No other principal (in particular not Users) is granted, so none can have access.
    #>
    param(
        [Parameter(Mandatory)] [string] $ServiceAccount,
        [string] $SubmitterGroup = ''
    )
    $a = @('/inheritance:r', '/grant:r',
           '*S-1-5-32-544:(OI)(CI)F',
           '*S-1-5-18:(OI)(CI)F',
           "${ServiceAccount}:(OI)(CI)R")
    if ($SubmitterGroup) { $a += "${SubmitterGroup}:(OI)(CI)RX" }
    return $a
}

function Invoke-MimIcacls {
    <#
    .SYNOPSIS
      Runs icacls on a path through Invoke-Native, so a non-zero exit code throws.
    #>
    param(
        [Parameter(Mandatory)] [string] $Path,
        [Parameter(Mandatory)] [string[]] $AclArgs
    )
    Invoke-Native { icacls $Path @AclArgs } "icacls on $Path"
}

function Set-MimDocsFolderAcl {
    <#
    .SYNOPSIS
      Applies the docs-folder ACL (see Get-MimDocsAclArguments) to a folder.
    #>
    param(
        [Parameter(Mandatory)] [string] $Path,
        [Parameter(Mandatory)] [string] $ServiceAccount,
        [string] $SubmitterGroup = ''
    )
    # /reset first drops explicit ACEs added by hand (e.g. a Users grant on a pre-existing folder); the second
    # call then removes the inherited ACEs and grants only the listed principals.
    Invoke-MimIcacls -Path $Path -AclArgs @('/reset')
    Invoke-MimIcacls -Path $Path -AclArgs (Get-MimDocsAclArguments -ServiceAccount $ServiceAccount -SubmitterGroup $SubmitterGroup)
}

function Publish-MimDocsFolder {
    <#
    .SYNOPSIS
      Replaces the contents of a docs folder with the contents of a built docs folder.
    .DESCRIPTION
      Creates the destination if missing, sets its ACL BEFORE any file is copied (so copied files inherit
      it), removes the old contents (the folder itself is kept, so its ACL stays), then copies the new ones.
    #>
    param(
        [Parameter(Mandatory)] [string] $Source,
        [Parameter(Mandatory)] [string] $Destination,
        [Parameter(Mandatory)] [string] $ServiceAccount,
        [string] $SubmitterGroup = ''
    )
    # Guard: this function empties $Destination, so it may only ever touch a folder named docs.
    if ((Split-Path -Leaf $Destination) -ne 'docs') {
        throw "Refusing to replace '$Destination': the folder name must be docs."
    }
    # Literal paths: Remove-Item/Get-ChildItem -Path would read a [ in DataRoot or InstallDir as a wildcard, which could
    # match, and empty, a different folder.
    if (-not (Test-Path -LiteralPath $Destination)) {
        New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    }
    Set-MimDocsFolderAcl -Path $Destination -ServiceAccount $ServiceAccount -SubmitterGroup $SubmitterGroup
    Get-ChildItem -LiteralPath $Destination -Force | Remove-Item -Recurse -Force
    Get-ChildItem -LiteralPath $Source -Force | Copy-Item -Destination $Destination -Recurse -Force
}

Export-ModuleMember -Function Invoke-Native, Assert-AccountResolves, Set-MimDataRootPaths, Assert-MimDocsDir, Assert-MimOutsideDataRoot, Assert-MimRemovePrincipal, Remove-MimFolderGrants, Get-MimPreviousAccountWarning, Assert-MimDocsArgs, Get-MimDocsAclArguments, Invoke-MimIcacls, Set-MimDocsFolderAcl, Publish-MimDocsFolder
