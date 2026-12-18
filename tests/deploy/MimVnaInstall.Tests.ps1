# Pester 3.4 tests for deploy/MimVnaInstall.psm1 and deploy/install-service.ps1 (R4).
# Run under Windows PowerShell 5.1:
#   powershell.exe -NoProfile -Command "Invoke-Pester -Path tests/deploy -EnableExit"
# Keep this file ASCII-only.

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$deploy = Join-Path $repo 'deploy'
Import-Module (Join-Path $deploy 'MimVnaInstall.psm1') -Force

Describe 'Set-MimDataRootPaths' {
    $source = Join-Path $repo 'src\MimVnaRetrieval\appsettings.json'

    It 'points every data path and the token file at the DataRoot without disturbing other settings' {
        $settings = Join-Path $TestDrive 'appsettings.json'
        Copy-Item $source $settings
        $before = Get-Content $settings -Raw | ConvertFrom-Json

        Set-MimDataRootPaths -SettingsPath $settings -DataRoot 'E:\Data Root\MVR' | Out-Null

        $after = Get-Content $settings -Raw | ConvertFrom-Json
        $after.Service.InboxPath      | Should Be 'E:\Data Root\MVR\Inbox'
        $after.Service.ProcessingPath | Should Be 'E:\Data Root\MVR\Processing'
        $after.Service.CompletedPath  | Should Be 'E:\Data Root\MVR\Completed'
        $after.Service.RejectedPath   | Should Be 'E:\Data Root\MVR\Rejected'
        $after.Service.ArchivePath    | Should Be 'E:\Data Root\MVR\Archive'
        $after.MimApi.TokenFile       | Should Be 'E:\Data Root\MVR\Secrets\mim-assistant-token.bin'
        $after.ConnectionStrings.MimVna          | Should Be $before.ConnectionStrings.MimVna
        $after.Logging.EventLog.LogLevel.Default | Should Be 'Information'
        ($after.Service.AllowedDestinations -join '|') | Should Be ($before.Service.AllowedDestinations -join '|')
    }

    It 'adds ArchivePath to a settings file preserved from an older install' {
        $settings = Join-Path $TestDrive 'old.json'
        (Get-Content $source -Raw) -replace '(?m)^\s*"ArchivePath".*\r?\n', '' | Set-Content $settings -Encoding UTF8
        (Get-Content $settings -Raw | ConvertFrom-Json).Service.ArchivePath | Should BeNullOrEmpty

        Set-MimDataRootPaths -SettingsPath $settings -DataRoot 'D:\MVR' | Out-Null

        (Get-Content $settings -Raw | ConvertFrom-Json).Service.ArchivePath | Should Be 'D:\MVR\Archive'
    }

    It 'fails when a required key is missing instead of silently leaving a default path' {
        $settings = Join-Path $TestDrive 'broken.json'
        (Get-Content $source -Raw) -replace '"InboxPath"', '"InboxPathX"' | Set-Content $settings -Encoding UTF8

        { Set-MimDataRootPaths -SettingsPath $settings -DataRoot 'D:\MVR' } | Should Throw
    }

    It 'writes the paths when the DataRoot drive does not exist on this machine' {
        $letter = [char[]](70..90) | Where-Object { -not (Test-Path ($_ + ':\')) } | Select-Object -First 1
        $letter | Should Not BeNullOrEmpty
        $settings = Join-Path $TestDrive 'nodrive.json'
        Copy-Item $source $settings

        Set-MimDataRootPaths -SettingsPath $settings -DataRoot ($letter + ':\Data Root\MVR\') | Out-Null

        $after = Get-Content $settings -Raw | ConvertFrom-Json
        $after.Service.InboxPath | Should Be ($letter + ':\Data Root\MVR\Inbox')
        $after.MimApi.TokenFile  | Should Be ($letter + ':\Data Root\MVR\Secrets\mim-assistant-token.bin')
    }

    It 'writes backslash paths for a DataRoot given with forward slashes' {
        $settings = Join-Path $TestDrive 'slashes.json'
        Copy-Item $source $settings

        Set-MimDataRootPaths -SettingsPath $settings -DataRoot 'C:/Data Root/MVR/' | Out-Null
        (Get-Content $settings -Raw | ConvertFrom-Json).Service.InboxPath | Should Be 'C:\Data Root\MVR\Inbox'
    }

    It 'writes backslash paths for a DataRoot given as a bare drive' {
        $settings = Join-Path $TestDrive 'baredrive.json'
        Copy-Item $source $settings

        Set-MimDataRootPaths -SettingsPath $settings -DataRoot 'C:' | Out-Null
        (Get-Content $settings -Raw | ConvertFrom-Json).Service.InboxPath | Should Be 'C:\Inbox'
    }
}

Describe 'Invoke-Native' {
    It 'throws when the native command exits non-zero' {
        { Invoke-Native { cmd.exe /c exit 5 } 'test command' } | Should Throw
    }
    It 'does not throw on success' {
        { Invoke-Native { cmd.exe /c exit 0 } 'test command' } | Should Not Throw
    }
}

Describe 'Assert-AccountResolves' {
    It 'accepts a well-known account' {
        { Assert-AccountResolves 'NT AUTHORITY\SYSTEM' } | Should Not Throw
    }
    It 'rejects an account that does not exist' {
        { Assert-AccountResolves 'NO-SUCH-DOMAIN\no-such-account-1f3a' } | Should Throw
    }
}

Describe 'install-service.ps1' {
    $files = @((Join-Path $deploy 'install-service.ps1'), (Join-Path $deploy 'MimVnaInstall.psm1'))

    It 'parses under Windows PowerShell 5.1 with no errors' {
        foreach ($f in $files) {
            $tokens = $null; $errors = $null
            [System.Management.Automation.Language.Parser]::ParseFile($f, [ref]$tokens, [ref]$errors) | Out-Null
            @($errors).Count | Should Be 0
        }
    }

    It 'is pure ASCII (PS 5.1 reads BOM-less files as Windows-1252)' {
        foreach ($f in $files) {
            @([System.IO.File]::ReadAllBytes($f) | Where-Object { $_ -gt 127 }).Count | Should Be 0
        }
    }

    It 'does not use New-EventLog, which PowerShell 7 removed' {
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($files[0], [ref]$null, [ref]$null)
        $calls = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -eq 'New-EventLog' }, $true)
        @($calls).Count | Should Be 0
    }

    It 'creates and locks down the Archive folder' {
        (Get-Content $files[0] -Raw) -match "'Archive'" | Should Be $true
    }

    It 'sets a consistent start type on every run, not only at creation' {
        (Get-Content $files[0] -Raw) -match 'sc\.exe config \$ServiceName start= delayed-auto' | Should Be $true
    }

    It 'applies a changed gMSA account when re-run' {
        (Get-Content $files[0] -Raw) -match 'sc\.exe config \$ServiceName obj= \$ServiceAccount' | Should Be $true
    }

    It 'tells the operator to run all recovery migrations' {
        (Get-Content $files[0] -Raw) -match '002_hardening\.sql' | Should Be $true
        (Get-Content $files[0] -Raw) -match '003_transfer_recovery\.sql' | Should Be $true
        (Get-Content $files[0] -Raw) -match '004_attempt_ledger\.sql' | Should Be $true
    }
}

Describe 'Assert-MimDocsDir' {
    function New-DocsSource([string] $Name, [string[]] $Pages) {
        $d = Join-Path $TestDrive $Name
        foreach ($pg in $Pages) {
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent (Join-Path $d $pg)) | Out-Null
            Set-Content (Join-Path $d $pg) '<html></html>'
        }
        return $d
    }

    It 'accepts a folder with user and staff index pages' {
        $d = New-DocsSource 'ok' @('user\index.html', 'staff\index.html')
        { Assert-MimDocsDir $d } | Should Not Throw
    }
    It 'throws when user\index.html is missing' {
        $d = New-DocsSource 'nouser' @('staff\index.html')
        { Assert-MimDocsDir $d } | Should Throw 'user'
    }
    It 'throws when staff\index.html is missing' {
        $d = New-DocsSource 'nostaff' @('user\index.html')
        { Assert-MimDocsDir $d } | Should Throw 'staff'
    }
    It 'throws when the folder does not exist' {
        { Assert-MimDocsDir (Join-Path $TestDrive 'does-not-exist') } | Should Throw
    }
}

Describe 'Assert-MimDocsArgs' {
    $d = Join-Path $TestDrive 'args-ok'
    foreach ($pg in 'user', 'staff') {
        New-Item -ItemType Directory -Force -Path (Join-Path $d $pg) | Out-Null
        Set-Content (Join-Path $d "$pg\index.html") '<html></html>'
    }

    It 'throws when -SubmitterGroup is not given' {
        { Assert-MimDocsArgs -DocsDir $d -SubmitterGroup '' } | Should Throw 'SubmitterGroup'
    }
    It 'throws when the docs folder is incomplete, even with a submitter group' {
        { Assert-MimDocsArgs -DocsDir (Join-Path $TestDrive 'nope') -SubmitterGroup 'DOM\grp' } | Should Throw
    }
    It 'passes with a complete folder and a submitter group' {
        { Assert-MimDocsArgs -DocsDir $d -SubmitterGroup 'DOM\grp' } | Should Not Throw
    }
    It 'throws when InstallDir and DataRoot are the same folder (staff docs would replace user docs)' {
        { Assert-MimDocsArgs -DocsDir $d -SubmitterGroup 'DOM\grp' -InstallDir 'D:\Mvr' -DataRoot 'd:\mvr\' } | Should Throw 'overlap'
    }
    It 'throws when one docs folder is inside the other' {
        { Assert-MimDocsArgs -DocsDir $d -SubmitterGroup 'DOM\grp' -InstallDir 'D:\Mvr' -DataRoot 'D:\Mvr\docs' } | Should Throw 'overlap'
    }
    It 'passes with separate InstallDir and DataRoot' {
        { Assert-MimDocsArgs -DocsDir $d -SubmitterGroup 'DOM\grp' -InstallDir 'C:\Program Files\Mvr' -DataRoot 'D:\Mvr' } | Should Not Throw
    }
}

Describe 'Assert-MimOutsideDataRoot' {
    # Issue #22: DataRoot\Docs is the repo's docs folder on Windows when the repo sits in DataRoot.
    It 'throws when the repository root is the DataRoot (case and trailing slash ignored)' {
        { Assert-MimOutsideDataRoot -DataRoot 'E:\Mvr' -RepoRoot 'e:\mvr\' } | Should Throw 'repository'
    }
    It 'throws when the repository root is inside the DataRoot' {
        { Assert-MimOutsideDataRoot -DataRoot 'E:\Mvr' -RepoRoot 'E:\Mvr\src\repo' } | Should Throw 'repository'
    }
    It 'throws when -PublishDir is inside the DataRoot' {
        { Assert-MimOutsideDataRoot -DataRoot 'E:\Mvr' -RepoRoot 'C:\src\repo' -PublishDir 'E:\Mvr\publish' } | Should Throw 'PublishDir'
    }
    It 'throws when -DocsDir is inside the DataRoot' {
        { Assert-MimOutsideDataRoot -DataRoot 'E:\Mvr' -RepoRoot 'C:\src\repo' -DocsDir 'E:\Mvr\artifacts\docs' } | Should Throw 'DocsDir'
    }
    It 'resolves a relative path against the current location' {
        $root = Join-Path $TestDrive 'dr'
        New-Item -ItemType Directory -Force -Path $root | Out-Null
        Push-Location $root
        try {
            { Assert-MimOutsideDataRoot -DataRoot $root -RepoRoot 'C:\src\repo' -PublishDir '.\publish' } | Should Throw 'PublishDir'
        } finally { Pop-Location }
    }
    It 'names the conflict and suggests a separate folder' {
        { Assert-MimOutsideDataRoot -DataRoot 'E:\Mvr' -RepoRoot 'E:\Mvr' } | Should Throw 'outside'
    }
    It 'passes when everything is outside the DataRoot, including a sibling with a common prefix' {
        { Assert-MimOutsideDataRoot -DataRoot 'E:\Mvr' -RepoRoot 'E:\Mvr2\repo' -PublishDir 'E:\Mvr-publish' -DocsDir 'C:\src\repo\artifacts\docs' } | Should Not Throw
    }
    It 'compares paths on a drive that does not exist on this machine' {
        $used = @(Get-PSDrive -PSProvider FileSystem | ForEach-Object { $_.Name })
        $free = [char[]]'QRSTJKMNOPGH' | Where-Object { $used -notcontains [string]$_ } | Select-Object -First 1
        { Assert-MimOutsideDataRoot -DataRoot "${free}:\Mvr" -RepoRoot 'C:\src\repo' } | Should Not Throw
        { Assert-MimOutsideDataRoot -DataRoot "${free}:\Mvr" -RepoRoot "${free}:\Mvr\repo" } | Should Throw 'repository'
    }
    It 'passes when -PublishDir and -DocsDir are not given' {
        { Assert-MimOutsideDataRoot -DataRoot 'E:\Mvr' -RepoRoot 'C:\src\repo' } | Should Not Throw
    }
}

Describe 'install-service.ps1 DataRoot check' {
    $text = Get-Content (Join-Path $deploy 'install-service.ps1') -Raw

    It 'checks the repository root, -PublishDir and -DocsDir against -DataRoot before Stop-Service and the first copy' {
        $text -match 'Assert-MimOutsideDataRoot[^\r\n]*-DataRoot \$DataRoot[^\r\n]*-RepoRoot[^\r\n]*\$PSScriptRoot[^\r\n]*-PublishDir \$PublishDir[^\r\n]*-DocsDir \$DocsDir' | Should Be $true
        $v = $text.IndexOf('Assert-MimOutsideDataRoot')
        $v | Should BeGreaterThan -1
        $v | Should BeLessThan $text.IndexOf('Stop-Service $ServiceName')
        $v | Should BeLessThan $text.IndexOf('Copy-Item')
    }
}

Describe 'Assert-MimRemovePrincipal' {
    # Well-known accounts stand in for domain ones: NETWORK SERVICE as the service account, Guests as the group.
    $svc = 'NT AUTHORITY\NETWORK SERVICE'
    $grp = 'BUILTIN\Guests'

    It 'passes with no principals to remove' {
        { Assert-MimRemovePrincipal -ServiceAccount $svc -SubmitterGroup $grp } | Should Not Throw
    }
    It 'passes for an account name and for a *SID' {
        { Assert-MimRemovePrincipal -RemovePrincipal 'BUILTIN\Users', '*S-1-5-19' -ServiceAccount $svc -SubmitterGroup $grp } | Should Not Throw
    }
    It 'throws for an account that does not resolve, before anything is changed' {
        { Assert-MimRemovePrincipal -RemovePrincipal 'NO-SUCH-DOMAIN\no-such-account-1f3a' -ServiceAccount $svc } | Should Throw 'resolve'
    }
    It 'throws for a malformed *SID' {
        { Assert-MimRemovePrincipal -RemovePrincipal '*S-1-not-a-sid' -ServiceAccount $svc } | Should Throw 'resolve'
    }
    It 'throws when asked to remove the new service account (compared by SID)' {
        { Assert-MimRemovePrincipal -RemovePrincipal '*S-1-5-20' -ServiceAccount $svc -SubmitterGroup $grp } | Should Throw 'service account'
    }
    It 'throws when asked to remove the new submitter group' {
        { Assert-MimRemovePrincipal -RemovePrincipal 'builtin\guests' -ServiceAccount $svc -SubmitterGroup $grp } | Should Throw 'submitter group'
    }
    It 'throws when asked to remove Administrators or SYSTEM' {
        { Assert-MimRemovePrincipal -RemovePrincipal 'BUILTIN\Administrators' -ServiceAccount $svc } | Should Throw 'Administrators'
        { Assert-MimRemovePrincipal -RemovePrincipal 'NT AUTHORITY\SYSTEM' -ServiceAccount $svc } | Should Throw 'SYSTEM'
    }
}

Describe 'Remove-MimFolderGrants' {
    Context 'arguments' {
        Mock Invoke-MimIcacls {} -ModuleName MimVnaInstall
        It 'removes the grants of each principal from the folder and everything below it' {
            $global:MimIcaclsCalls = @()
            Mock Invoke-MimIcacls { $global:MimIcaclsCalls += "$Path|$($AclArgs -join ' ')" } -ModuleName MimVnaInstall
            Remove-MimFolderGrants -Path 'D:\Mvr\Inbox' -Principal 'DOM\old.user', '*S-1-5-21-1-2-3-500'
            $global:MimIcaclsCalls.Count | Should Be 2
            $global:MimIcaclsCalls[0] | Should Be 'D:\Mvr\Inbox|/remove:g DOM\old.user /T'
            $global:MimIcaclsCalls[1] | Should Be 'D:\Mvr\Inbox|/remove:g *S-1-5-21-1-2-3-500 /T'
        }
    }
    Context 'nothing to remove' {
        Mock Invoke-MimIcacls {} -ModuleName MimVnaInstall
        It 'runs no icacls when no principal is given' {
            Remove-MimFolderGrants -Path 'D:\Mvr\Inbox'
            Assert-MockCalled Invoke-MimIcacls -Exactly 0 -ModuleName MimVnaInstall
        }
    }
    Context 'failure' {
        Mock Invoke-Native { throw 'icacls failed (exit code 5)' } -ModuleName MimVnaInstall
        It 'surfaces a failing icacls as an error' {
            { Remove-MimFolderGrants -Path 'D:\Mvr\Inbox' -Principal 'DOM\old.user' } | Should Throw 'icacls'
        }
    }
}

Describe 'Get-MimPreviousAccountWarning' {
    $svc = 'NT AUTHORITY\NETWORK SERVICE'

    It 'warns when the service account changes and the previous one is not removed' {
        $w = Get-MimPreviousAccountWarning -Previous 'BUILTIN\Users' -ServiceAccount $svc
        $w | Should Match 'BUILTIN\\Users'
        $w | Should Match "-RemovePrincipal 'BUILTIN\\Users'"
    }
    It 'says nothing when the previous account is listed in -RemovePrincipal (by name or SID)' {
        Get-MimPreviousAccountWarning -Previous 'BUILTIN\Users' -ServiceAccount $svc -RemovePrincipal 'builtin\users' | Should BeNullOrEmpty
        Get-MimPreviousAccountWarning -Previous 'BUILTIN\Users' -ServiceAccount $svc -RemovePrincipal '*S-1-5-32-545' | Should BeNullOrEmpty
    }
    It 'says nothing when the account is unchanged (compared by SID) or there was no service' {
        Get-MimPreviousAccountWarning -Previous 'NT AUTHORITY\NetworkService' -ServiceAccount $svc | Should BeNullOrEmpty
        Get-MimPreviousAccountWarning -Previous '' -ServiceAccount $svc | Should BeNullOrEmpty
    }
    It 'still warns, by name, when the previous account no longer resolves' {
        Get-MimPreviousAccountWarning -Previous 'NO-SUCH-DOMAIN\gone-1f3a' -ServiceAccount $svc | Should Match 'gone-1f3a'
    }
}

Describe 'install-service.ps1 -RemovePrincipal' {
    $scriptPath = Join-Path $deploy 'install-service.ps1'
    $text = Get-Content $scriptPath -Raw

    It 'declares an optional string array -RemovePrincipal parameter' {
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($scriptPath, [ref]$null, [ref]$null)
        $p = $ast.ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -eq 'RemovePrincipal' }
        $p | Should Not BeNullOrEmpty
        $p.StaticType.Name | Should Be 'String[]'
        @($p.Attributes | Where-Object { $_.TypeName.Name -eq 'Parameter' }).Count | Should Be 0
    }
    It 'checks the principals before Stop-Service and the first copy' {
        $text -match 'Assert-MimRemovePrincipal[^\r\n]*-RemovePrincipal \$RemovePrincipal[^\r\n]*-ServiceAccount \$ServiceAccount[^\r\n]*-SubmitterGroup \$SubmitterGroup' | Should Be $true
        $v = $text.IndexOf('Assert-MimRemovePrincipal')
        $v | Should BeLessThan $text.IndexOf('Stop-Service $ServiceName')
        $v | Should BeLessThan $text.IndexOf('Copy-Item')
    }
    It 'removes the grants from every data folder and Secrets, after the new grants are applied' {
        $text -match 'foreach \(\$d in \$dataFolders \+ ''Secrets''\) \{\s*Remove-MimFolderGrants -Path \(Join-Path \$DataRoot \$d\) -Principal \$RemovePrincipal' | Should Be $true
        $text.IndexOf('Remove-MimFolderGrants') | Should BeGreaterThan $text.IndexOf('icacls on $secrets')
    }
    It 'reads the previous account before the service is changed and warns after the install' {
        $prev = $text.IndexOf('$previousAccount =')
        $prev | Should BeGreaterThan -1
        $prev | Should BeLessThan $text.IndexOf('Stop-Service $ServiceName')
        $text -match 'Get-MimPreviousAccountWarning -Previous \$previousAccount -ServiceAccount \$ServiceAccount -RemovePrincipal \$RemovePrincipal' | Should Be $true
        $text.IndexOf('Get-MimPreviousAccountWarning') | Should BeGreaterThan $text.IndexOf('sc.exe failure')
    }
}

Describe 'Get-MimDocsAclArguments' {
    It 'builds the Docs share-folder ACL: inheritance removed, admins and SYSTEM full, service read, submitters RX' {
        $a = Get-MimDocsAclArguments -ServiceAccount 'DOM\svc$' -SubmitterGroup 'DOM\submitters'
        $a[0] | Should Be '/inheritance:r'
        $a[1] | Should Be '/grant:r'
        @($a[2..($a.Count - 1)]) -join '|' | Should Be '*S-1-5-32-544:(OI)(CI)F|*S-1-5-18:(OI)(CI)F|DOM\svc$:(OI)(CI)R|DOM\submitters:(OI)(CI)RX'
    }
    It 'builds the install docs ACL without a submitter group and without Users' {
        $a = Get-MimDocsAclArguments -ServiceAccount 'DOM\svc$'
        $a -join ' ' | Should Be '/inheritance:r /grant:r *S-1-5-32-544:(OI)(CI)F *S-1-5-18:(OI)(CI)F DOM\svc$:(OI)(CI)R'
        ($a -join ' ') -match 'Users|S-1-5-32-545' | Should Be $false
    }
}

Describe 'Set-MimDocsFolderAcl' {
    # Pester 3 scopes a Mock to its Context, so each mock gets its own.
    Context 'arguments' {
        Mock Invoke-MimIcacls {} -ModuleName MimVnaInstall
        It 'resets explicit ACEs first (so a hand-added Users grant cannot survive), then applies the built arguments' {
            $global:MimIcaclsCalls = @()
            Mock Invoke-MimIcacls { $global:MimIcaclsCalls += ($AclArgs -join ' ') } -ModuleName MimVnaInstall
            Set-MimDocsFolderAcl -Path 'C:\x\Docs' -ServiceAccount 'DOM\svc$' -SubmitterGroup 'DOM\g'
            $global:MimIcaclsCalls.Count | Should Be 2
            $global:MimIcaclsCalls[0] | Should Be '/reset'
            Assert-MockCalled Invoke-MimIcacls -Exactly 1 -ModuleName MimVnaInstall -ParameterFilter {
                $Path -eq 'C:\x\Docs' -and ($AclArgs -join ' ') -eq '/inheritance:r /grant:r *S-1-5-32-544:(OI)(CI)F *S-1-5-18:(OI)(CI)F DOM\svc$:(OI)(CI)R DOM\g:(OI)(CI)RX'
            }
        }
    }
    Context 'failure' {
        Mock Invoke-Native { throw 'icacls failed (exit code 5)' } -ModuleName MimVnaInstall
        It 'surfaces a failing icacls (non-zero exit) as an error' {
            { Set-MimDocsFolderAcl -Path 'C:\x\Docs' -ServiceAccount 'DOM\svc$' } | Should Throw 'icacls'
        }
    }
}

Describe 'Publish-MimDocsFolder' {
    function New-Tree([string] $Root, [hashtable] $Files) {
        foreach ($k in $Files.Keys) {
            $f = Join-Path $Root $k
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $f) | Out-Null
            Set-Content $f $Files[$k]
        }
    }

    It 'creates the destination when missing, applies the ACL, and copies the pages' {
        $src = Join-Path $TestDrive 'p1-src'; $dst = Join-Path $TestDrive 'p1-dst\Docs'
        New-Tree $src @{ 'index.html' = 'new'; 'assets\docs.css' = 'css' }
        Mock Set-MimDocsFolderAcl {} -ModuleName MimVnaInstall
        Publish-MimDocsFolder -Source $src -Destination $dst -ServiceAccount 'DOM\svc$' -SubmitterGroup 'DOM\g'
        Get-Content (Join-Path $dst 'index.html') | Should Be 'new'
        Get-Content (Join-Path $dst 'assets\docs.css') | Should Be 'css'
        Assert-MockCalled Set-MimDocsFolderAcl -Exactly 1 -ModuleName MimVnaInstall -ParameterFilter {
            $Path -like '*p1-dst*Docs' -and $ServiceAccount -eq 'DOM\svc$' -and $SubmitterGroup -eq 'DOM\g'
        }
    }

    It 'sets the ACL BEFORE any file is removed or copied' {
        $src = Join-Path $TestDrive 'p2-src'; $dst = Join-Path $TestDrive 'p2-dst\Docs'
        New-Tree $src @{ 'index.html' = 'new' }
        New-Tree $dst @{ 'old.html' = 'old' }
        $global:MimTestSeen = $null
        Mock Set-MimDocsFolderAcl {
            $global:MimTestSeen = @{
                OldStillThere = (Test-Path (Join-Path $Path 'old.html'))
                NewCopied     = (Test-Path (Join-Path $Path 'index.html'))
            }
        } -ModuleName MimVnaInstall
        Publish-MimDocsFolder -Source $src -Destination $dst -ServiceAccount 'DOM\svc$'
        $global:MimTestSeen.OldStillThere | Should Be $true
        $global:MimTestSeen.NewCopied | Should Be $false
        Test-Path (Join-Path $dst 'index.html') | Should Be $true
    }

    It 'replaces the contents: old files and folders are removed, the folder itself is kept' {
        $src = Join-Path $TestDrive 'p3-src'; $dst = Join-Path $TestDrive 'p3-dst\Docs'
        New-Tree $src @{ 'index.html' = 'new'; 'sub\a.html' = 'a' }
        New-Tree $dst @{ 'old.html' = 'old'; 'oldsub\b.html' = 'b'; 'index.html' = 'stale' }
        $before = (Get-Item $dst).CreationTimeUtc
        Mock Set-MimDocsFolderAcl {} -ModuleName MimVnaInstall
        Publish-MimDocsFolder -Source $src -Destination $dst -ServiceAccount 'DOM\svc$'
        Test-Path (Join-Path $dst 'old.html') | Should Be $false
        Test-Path (Join-Path $dst 'oldsub') | Should Be $false
        Get-Content (Join-Path $dst 'index.html') | Should Be 'new'
        Get-Content (Join-Path $dst 'sub\a.html') | Should Be 'a'
        (Get-Item $dst).CreationTimeUtc | Should Be $before
    }

    It 'treats bracketed paths literally: only the target folder is emptied' {
        $src = Join-Path $TestDrive 'p5[x]-src'; $dst = Join-Path $TestDrive 'p5[x]\Docs'
        $sibling = Join-Path $TestDrive 'p5x\Docs'
        New-Item -ItemType Directory -Force -Path $src | Out-Null
        Set-Content -LiteralPath (Join-Path $src 'index.html') 'new'
        New-Item -ItemType Directory -Force -Path $dst | Out-Null
        Set-Content -LiteralPath (Join-Path $dst 'old.html') 'old'
        New-Tree $sibling @{ 'keep.html' = 'keep' }
        Mock Set-MimDocsFolderAcl {} -ModuleName MimVnaInstall
        Publish-MimDocsFolder -Source $src -Destination $dst -ServiceAccount 'DOM\svc$'
        Test-Path -LiteralPath (Join-Path $sibling 'keep.html') | Should Be $true
        Test-Path -LiteralPath (Join-Path $dst 'old.html') | Should Be $false
        Get-Content -LiteralPath (Join-Path $dst 'index.html') | Should Be 'new'
    }

    It 'refuses a destination whose folder name is not docs' {
        $src = Join-Path $TestDrive 'p6-src'; $dst = Join-Path $TestDrive 'p6-dst\Data'
        New-Tree $src @{ 'index.html' = 'new' }
        Mock Set-MimDocsFolderAcl {} -ModuleName MimVnaInstall
        { Publish-MimDocsFolder -Source $src -Destination $dst -ServiceAccount 'DOM\svc$' } | Should Throw 'docs'
    }

    It 'handles an empty existing destination' {
        $src = Join-Path $TestDrive 'p4-src'; $dst = Join-Path $TestDrive 'p4-dst\Docs'
        New-Tree $src @{ 'index.html' = 'new' }
        New-Item -ItemType Directory -Path $dst | Out-Null
        Mock Set-MimDocsFolderAcl {} -ModuleName MimVnaInstall
        { Publish-MimDocsFolder -Source $src -Destination $dst -ServiceAccount 'DOM\svc$' } | Should Not Throw
        Test-Path (Join-Path $dst 'index.html') | Should Be $true
    }
}

Describe 'install-service.ps1 -DocsDir' {
    $scriptPath = Join-Path $deploy 'install-service.ps1'
    $text = Get-Content $scriptPath -Raw

    It 'declares an optional -DocsDir string parameter' {
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($scriptPath, [ref]$null, [ref]$null)
        $p = $ast.ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -eq 'DocsDir' }
        $p | Should Not BeNullOrEmpty
        $p.StaticType.Name | Should Be 'String'
        @($p.Attributes | Where-Object { $_.TypeName.Name -eq 'Parameter' }).Count | Should Be 0
    }

    It 'validates the docs arguments before Stop-Service and before the first copy' {
        $v = $text.IndexOf('Assert-MimDocsArgs')
        $v | Should BeGreaterThan -1
        $v | Should BeLessThan $text.IndexOf('Stop-Service $ServiceName')
        $v | Should BeLessThan $text.IndexOf('Copy-Item')
    }

    It 'deploys user pages to DataRoot\Docs and staff pages to InstallDir\docs after the install copy' {
        $copy = $text.IndexOf('Copy-Item (Join-Path $PublishDir')
        $u = $text.IndexOf("Publish-MimDocsFolder -Source (Join-Path `$DocsDir 'user')")
        $s = $text.IndexOf("Publish-MimDocsFolder -Source (Join-Path `$DocsDir 'staff')")
        $u | Should BeGreaterThan $copy
        $s | Should BeGreaterThan $copy
        $text -match 'Join-Path \$DataRoot ''Docs''' | Should Be $true
        $text -match 'Join-Path \$InstallDir ''docs''' | Should Be $true
    }

    It 'passes InstallDir and DataRoot to the docs argument check' {
        $text -match 'Assert-MimDocsArgs[^\r\n]*-InstallDir \$InstallDir[^\r\n]*-DataRoot \$DataRoot' | Should Be $true
    }

    It 'deploys the docs only after the service is registered, and turns a docs failure into a warning' {
        $s = $text.IndexOf("Publish-MimDocsFolder -Source (Join-Path `$DocsDir 'staff')")
        $s | Should BeGreaterThan $text.IndexOf('sc.exe failure')
        $s | Should BeGreaterThan $text.IndexOf('Set-MimDataRootPaths -SettingsPath')
        $text -match 'Write-Warning "Docs deployment failed' | Should Be $true
    }

    It 'warns and continues when -DocsDir is not given' {
        $text -match 'Write-Warning[^\r\n]*[Dd]ocs[^\r\n]*not deployed' | Should Be $true
    }

    It 'documents -DocsDir and the manual SMB share step in the comment help' {
        $help = $text.Substring(0, $text.IndexOf('#>'))
        $help -match 'DocsDir' | Should Be $true
        $help -match 'SMB' | Should Be $true
    }
}
