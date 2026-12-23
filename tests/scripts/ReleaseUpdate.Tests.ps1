BeforeAll {
    # Keep the update lock out of the real user profile for tests that don't pass a directory.
    $env:GLASSWORK_HOST_RUNTIME_DIR = Join-Path ([System.IO.Path]::GetTempPath()) "glasswork-host-runtime-tests-$([guid]::NewGuid())"
    $scriptRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
    . (Join-Path $scriptRoot "scripts\New-ReleasePackage.ps1")
    . (Join-Path $scriptRoot "scripts\Invoke-ReleaseUpdate.ps1")

    function New-TestReleasePackage {
        param($PublishDirectory, $OutputDirectory)

        $updaterDirectory = Join-Path $PublishDirectory "Updater"
        $mcpUpdaterDirectory = Join-Path $PublishDirectory "McpUpdater"
        New-Item -ItemType Directory -Path $updaterDirectory, $mcpUpdaterDirectory | Out-Null
        Set-Content -Path (Join-Path $updaterDirectory "release-update.ps1") -Value "wrapper"
        Set-Content -Path (Join-Path $updaterDirectory "Invoke-ReleaseUpdate.ps1") -Value "updater"
        Set-Content -Path (Join-Path $updaterDirectory "Show-UpdateProgress.ps1") -Value "progress"
        Set-Content -Path (Join-Path $updaterDirectory "Install-CanvasExtension.ps1") -Value "canvas installer"
        Set-Content -Path (Join-Path $mcpUpdaterDirectory "install-mcp.ps1") -Value "wrapper"
        Set-Content -Path (Join-Path $mcpUpdaterDirectory "Install-McpTool.ps1") -Value "installer"
        Set-Content -Path (Join-Path $mcpUpdaterDirectory "Validate-McpReleasePublication.ps1") -Value "validation"
        New-Item -ItemType Directory -Path (Join-Path $PublishDirectory "Host"), (Join-Path $PublishDirectory "RexAdapter") | Out-Null
        Set-Content -Path (Join-Path $PublishDirectory "Host\Glasswork.Host.exe") -Value "host"
        foreach ($adapterFile in "block.lua", "bridge.lua", "README.md") {
            Set-Content -Path (Join-Path $PublishDirectory "RexAdapter\$adapterFile") -Value "adapter"
        }
        New-ReleasePackage `
            -PublishDirectory $PublishDirectory `
            -OutputDirectory $OutputDirectory
    }
}

Describe "Invoke-ReleaseUpdate" {
    It "Downloads, verifies, installs, opens release notes, and relaunches the new version" {
        $installDirectory = Join-Path $TestDrive "install"
        $packageDirectory = Join-Path $TestDrive "package"
        $releaseDirectory = Join-Path $TestDrive "release"
        $workDirectory = Join-Path $TestDrive "work"
        New-Item -ItemType Directory -Path $installDirectory, $packageDirectory | Out-Null
        Set-Content -Path (Join-Path $installDirectory "Glasswork.exe") -Value "old version"
        Set-Content -Path (Join-Path $packageDirectory "Glasswork.exe") -Value "new version"
        $release = New-TestReleasePackage `
            -PublishDirectory $packageDirectory `
            -OutputDirectory $releaseDirectory

        $script:CallLog = @()
        $downloader = {
            param($uri, $destination)
            $script:CallLog += "download-$uri"
            $source = if ($uri.EndsWith(".sha256")) {
                $release.ChecksumPath
            }
            else {
                $release.ArchivePath
            }
            Copy-Item $source $destination
        }
        $relauncher = {
            param($exe)
            $script:CallLog += "relaunch-$exe"
        }
        $releasePageOpener = {
            param($uri)
            $script:CallLog += "release-page-$uri"
        }
        $progressReporter = {
            param($message, $percentage)
            $script:CallLog += "progress-$percentage-$message"
        }

        Invoke-ReleaseUpdate `
            -AppProcessId 1234 `
            -InstallExePath (Join-Path $installDirectory "Glasswork.exe") `
            -Version "1.5.0" `
            -MutexName "Local\Glasswork.ReleaseUpdateTest.$([guid]::NewGuid())" `
            -WorkDirectory $workDirectory `
            -Downloader $downloader `
            -ProcessWaiter { return $true } `
            -Relauncher $relauncher `
            -ReleasePageOpener $releasePageOpener `
            -ProgressReporter $progressReporter `
            -ShowProgress $false

        (Get-Content (Join-Path $installDirectory "Glasswork.exe") -Raw).Trim() |
            Should -Be "new version"
        $script:CallLog | Should -Contain "download-https://github.com/tjegbejimba/Glasswork/releases/download/v1.5.0/Glasswork-win-x64.zip"
        $script:CallLog | Should -Contain "download-https://github.com/tjegbejimba/Glasswork/releases/download/v1.5.0/Glasswork-win-x64.zip.sha256"
        $script:CallLog | Should -Contain "release-page-https://github.com/tjegbejimba/Glasswork/releases/tag/v1.5.0"
        $script:CallLog | Should -Contain "relaunch-$(Join-Path $installDirectory "Glasswork.exe")"
        $script:CallLog | Should -Contain "progress-25-Downloading Glasswork 1.5.0..."
        $script:CallLog | Should -Contain "progress-50-Verifying download..."
        $script:CallLog | Should -Contain "progress-75-Installing Glasswork 1.5.0..."
        $script:CallLog | Should -Contain "progress-100-Restarting Glasswork..."
    }

    It "Keeps and relaunches the installed version when checksum verification fails" {
        $installDirectory = Join-Path $TestDrive "install-corrupt"
        $packageDirectory = Join-Path $TestDrive "package-corrupt"
        $releaseDirectory = Join-Path $TestDrive "release-corrupt"
        New-Item -ItemType Directory -Path $installDirectory, $packageDirectory | Out-Null
        Set-Content -Path (Join-Path $installDirectory "Glasswork.exe") -Value "old version"
        Set-Content -Path (Join-Path $packageDirectory "Glasswork.exe") -Value "new version"
        $release = New-TestReleasePackage `
            -PublishDirectory $packageDirectory `
            -OutputDirectory $releaseDirectory

        $script:Relaunched = $null
        $downloader = {
            param($uri, $destination)
            if ($uri.EndsWith(".sha256")) {
                Set-Content $destination ("0" * 64 + "  Glasswork-win-x64.zip")
            }
            else {
                Copy-Item $release.ArchivePath $destination
            }
        }

        Invoke-ReleaseUpdate `
            -AppProcessId 1234 `
            -InstallExePath (Join-Path $installDirectory "Glasswork.exe") `
            -Version "1.5.0" `
            -MutexName "Local\Glasswork.ReleaseUpdateTest.$([guid]::NewGuid())" `
            -WorkDirectory (Join-Path $TestDrive "corrupt-work") `
            -Downloader $downloader `
            -ProcessWaiter { return $true } `
            -Relauncher { param($exe) $script:Relaunched = $exe } `
            -ReleasePageOpener { } `
            -ShowProgress $false `
            -WarningAction SilentlyContinue

        (Get-Content (Join-Path $installDirectory "Glasswork.exe") -Raw).Trim() |
            Should -Be "old version"
        $script:Relaunched | Should -Be (Join-Path $installDirectory "Glasswork.exe")
    }

    It "Restores the installed version when the new version cannot be launched" {
        $installDirectory = Join-Path $TestDrive "install-launch-failure"
        $packageDirectory = Join-Path $TestDrive "package-launch-failure"
        $releaseDirectory = Join-Path $TestDrive "release-launch-failure"
        New-Item -ItemType Directory -Path $installDirectory, $packageDirectory | Out-Null
        Set-Content -Path (Join-Path $installDirectory "Glasswork.exe") -Value "old version"
        Set-Content -Path (Join-Path $packageDirectory "Glasswork.exe") -Value "new version"
        $release = New-TestReleasePackage `
            -PublishDirectory $packageDirectory `
            -OutputDirectory $releaseDirectory

        $downloader = {
            param($uri, $destination)
            $source = if ($uri.EndsWith(".sha256")) {
                $release.ChecksumPath
            }
            else {
                $release.ArchivePath
            }
            Copy-Item $source $destination
        }
        $script:RelaunchAttempts = 0
        $relauncher = {
            param($exe)
            $script:RelaunchAttempts++
            if ($script:RelaunchAttempts -eq 1) {
                throw "new version failed to launch"
            }
        }

        Invoke-ReleaseUpdate `
            -AppProcessId 1234 `
            -InstallExePath (Join-Path $installDirectory "Glasswork.exe") `
            -Version "1.5.0" `
            -MutexName "Local\Glasswork.ReleaseUpdateTest.$([guid]::NewGuid())" `
            -WorkDirectory (Join-Path $TestDrive "launch-failure-work") `
            -Downloader $downloader `
            -ProcessWaiter { return $true } `
            -Relauncher $relauncher `
            -ReleasePageOpener { } `
            -ShowProgress $false `
            -WarningAction SilentlyContinue

        (Get-Content (Join-Path $installDirectory "Glasswork.exe") -Raw).Trim() |
            Should -Be "old version"
        $script:RelaunchAttempts | Should -Be 2
    }

    It "Drains running hosts under the update lock after verification and before replacing any binary" {
        $installDirectory = Join-Path $TestDrive "install-drain"
        $packageDirectory = Join-Path $TestDrive "package-drain"
        $releaseDirectory = Join-Path $TestDrive "release-drain"
        $runtimeDirectory = Join-Path $TestDrive "runtime-drain"
        New-Item -ItemType Directory -Path $installDirectory, $packageDirectory | Out-Null
        Set-Content -Path (Join-Path $installDirectory "Glasswork.exe") -Value "old version"
        Set-Content -Path (Join-Path $packageDirectory "Glasswork.exe") -Value "new version"
        $release = New-TestReleasePackage -PublishDirectory $packageDirectory -OutputDirectory $releaseDirectory

        $script:Seen = $null
        $drainer = {
            param($installDir, $runtimeDir, $timeoutSec)
            $script:Seen = [pscustomobject]@{
                InstallDir = $installDir
                TimeoutSec = $timeoutSec
                InstalledStillOld = ((Get-Content (Join-Path $installDir "Glasswork.exe") -Raw).Trim() -eq "old version")
                LockHeld = (Test-Path (Join-Path $runtimeDir "update.lock"))
            }
            [pscustomobject]@{ Drained = $true; Message = "drained" }
        }

        Invoke-ReleaseUpdate `
            -AppProcessId 1234 `
            -InstallExePath (Join-Path $installDirectory "Glasswork.exe") `
            -Version "1.5.0" `
            -MutexName "Local\Glasswork.ReleaseUpdateTest.$([guid]::NewGuid())" `
            -WorkDirectory (Join-Path $TestDrive "drain-work") `
            -Downloader {
                param($uri, $destination)
                Copy-Item $(if ($uri.EndsWith(".sha256")) { $release.ChecksumPath } else { $release.ArchivePath }) $destination
            } `
            -ProcessWaiter { return $true } `
            -Relauncher { } `
            -ReleasePageOpener { } `
            -HostDrainer $drainer `
            -HostDrainTimeoutSec 7 `
            -RuntimeDirectory $runtimeDirectory `
            -ShowProgress $false

        $script:Seen.InstallDir | Should -Be $installDirectory
        $script:Seen.TimeoutSec | Should -Be 7
        $script:Seen.InstalledStillOld | Should -BeTrue
        $script:Seen.LockHeld | Should -BeTrue
        (Get-Content (Join-Path $installDirectory "Glasswork.exe") -Raw).Trim() | Should -Be "new version"
        Test-Path (Join-Path $runtimeDirectory "update.lock") | Should -BeFalse
    }

    It "Leaves the install untouched, reports why, and relaunches the old app when a host cannot drain" {
        $installDirectory = Join-Path $TestDrive "install-drain-timeout"
        $packageDirectory = Join-Path $TestDrive "package-drain-timeout"
        $releaseDirectory = Join-Path $TestDrive "release-drain-timeout"
        $runtimeDirectory = Join-Path $TestDrive "runtime-drain-timeout"
        New-Item -ItemType Directory -Path $installDirectory, $packageDirectory | Out-Null
        Set-Content -Path (Join-Path $installDirectory "Glasswork.exe") -Value "old version"
        Set-Content -Path (Join-Path $packageDirectory "Glasswork.exe") -Value "new version"
        $release = New-TestReleasePackage -PublishDirectory $packageDirectory -OutputDirectory $releaseDirectory
        $script:Relaunched = $null

        Invoke-ReleaseUpdate `
            -AppProcessId 1234 `
            -InstallExePath (Join-Path $installDirectory "Glasswork.exe") `
            -Version "1.5.0" `
            -MutexName "Local\Glasswork.ReleaseUpdateTest.$([guid]::NewGuid())" `
            -WorkDirectory (Join-Path $TestDrive "drain-timeout-work") `
            -Downloader {
                param($uri, $destination)
                Copy-Item $(if ($uri.EndsWith(".sha256")) { $release.ChecksumPath } else { $release.ArchivePath }) $destination
            } `
            -ProcessWaiter { return $true } `
            -Relauncher { param($exe) $script:Relaunched = $exe } `
            -ReleasePageOpener { } `
            -HostDrainer { [pscustomobject]@{ Drained = $false; Message = "Glasswork host 4242 did not drain: 1 accepted write(s) still in flight" } } `
            -RuntimeDirectory $runtimeDirectory `
            -ShowProgress $false `
            -WarningVariable drainWarnings `
            -WarningAction SilentlyContinue

        (Get-Content (Join-Path $installDirectory "Glasswork.exe") -Raw).Trim() | Should -Be "old version"
        Test-Path "$installDirectory.update-backup" | Should -BeFalse
        $script:Relaunched | Should -Be (Join-Path $installDirectory "Glasswork.exe")
        ($drainWarnings -join " ") | Should -Match "still in flight"
        Test-Path (Join-Path $runtimeDirectory "update.lock") | Should -BeFalse
    }

    It "Releases the update lock when the new version cannot be launched and the install is restored" {
        $installDirectory = Join-Path $TestDrive "install-drain-rollback"
        $packageDirectory = Join-Path $TestDrive "package-drain-rollback"
        $releaseDirectory = Join-Path $TestDrive "release-drain-rollback"
        $runtimeDirectory = Join-Path $TestDrive "runtime-drain-rollback"
        New-Item -ItemType Directory -Path $installDirectory, $packageDirectory | Out-Null
        Set-Content -Path (Join-Path $installDirectory "Glasswork.exe") -Value "old version"
        Set-Content -Path (Join-Path $packageDirectory "Glasswork.exe") -Value "new version"
        $release = New-TestReleasePackage -PublishDirectory $packageDirectory -OutputDirectory $releaseDirectory
        $script:Attempts = 0

        Invoke-ReleaseUpdate `
            -AppProcessId 1234 `
            -InstallExePath (Join-Path $installDirectory "Glasswork.exe") `
            -Version "1.5.0" `
            -MutexName "Local\Glasswork.ReleaseUpdateTest.$([guid]::NewGuid())" `
            -WorkDirectory (Join-Path $TestDrive "drain-rollback-work") `
            -Downloader {
                param($uri, $destination)
                Copy-Item $(if ($uri.EndsWith(".sha256")) { $release.ChecksumPath } else { $release.ArchivePath }) $destination
            } `
            -ProcessWaiter { return $true } `
            -Relauncher { $script:Attempts++; if ($script:Attempts -eq 1) { throw "cannot launch" } } `
            -ReleasePageOpener { } `
            -HostDrainer { [pscustomobject]@{ Drained = $true; Message = "ok" } } `
            -RuntimeDirectory $runtimeDirectory `
            -ShowProgress $false `
            -WarningAction SilentlyContinue

        (Get-Content (Join-Path $installDirectory "Glasswork.exe") -Raw).Trim() | Should -Be "old version"
        Test-Path (Join-Path $runtimeDirectory "update.lock") | Should -BeFalse
    }

    It "Does not relaunch while the original app is still running" {
        $installDirectory = Join-Path $TestDrive "install-timeout"
        New-Item -ItemType Directory -Path $installDirectory | Out-Null
        Set-Content -Path (Join-Path $installDirectory "Glasswork.exe") -Value "old version"
        $script:Relaunched = $false

        Invoke-ReleaseUpdate `
            -AppProcessId 1234 `
            -InstallExePath (Join-Path $installDirectory "Glasswork.exe") `
            -Version "1.5.0" `
            -MutexName "Local\Glasswork.ReleaseUpdateTest.$([guid]::NewGuid())" `
            -WorkDirectory (Join-Path $TestDrive "timeout-work") `
            -Downloader { throw "Should not download" } `
            -ProcessWaiter { return $false } `
            -Relauncher { $script:Relaunched = $true } `
            -ReleasePageOpener { } `
            -ShowProgress $false `
            -WarningAction SilentlyContinue

        $script:Relaunched | Should -BeFalse
    }

    It "Waits for an active updater and relaunches the installed version" {
        $installDirectory = Join-Path $TestDrive "install-active-updater"
        New-Item -ItemType Directory -Path $installDirectory | Out-Null
        Set-Content -Path (Join-Path $installDirectory "Glasswork.exe") -Value "old version"
        $script:MutexWaitCount = 0
        $script:Relaunched = $false

        Invoke-ReleaseUpdate `
            -AppProcessId 1234 `
            -InstallExePath (Join-Path $installDirectory "Glasswork.exe") `
            -Version "1.5.0" `
            -MutexName "Local\Glasswork.ReleaseUpdateTest.$([guid]::NewGuid())" `
            -WorkDirectory (Join-Path $TestDrive "active-updater-work") `
            -Downloader { throw "Should not download" } `
            -ProcessWaiter { return $true } `
            -MutexWaiter {
                param($mutex, $timeoutMilliseconds)
                $script:MutexWaitCount++
                return $script:MutexWaitCount -gt 1
            } `
            -Relauncher { $script:Relaunched = $true } `
            -ReleasePageOpener { } `
            -ShowProgress $false

        $script:MutexWaitCount | Should -Be 2
        $script:Relaunched | Should -BeTrue
    }

    It "Runs from and removes a temporary updater directory under Windows PowerShell" {
        $updaterDirectory = Join-Path $TestDrive "copied-updater"
        New-Item -ItemType Directory -Path $updaterDirectory | Out-Null
        Copy-Item (Join-Path $scriptRoot "scripts\release-update.ps1") $updaterDirectory
        Copy-Item (Join-Path $scriptRoot "scripts\Invoke-ReleaseUpdate.ps1") $updaterDirectory
        Copy-Item (Join-Path $scriptRoot "scripts\Show-UpdateProgress.ps1") $updaterDirectory
        Copy-Item (Join-Path $scriptRoot "scripts\Install-CanvasExtension.ps1") $updaterDirectory
        $powershell = Join-Path $env:SystemRoot "System32\WindowsPowerShell\v1.0\powershell.exe"

        & $powershell `
            -NoProfile `
            -ExecutionPolicy Bypass `
            -File (Join-Path $updaterDirectory "release-update.ps1") `
            -AppProcessId 1234 `
            -InstallExePath (Join-Path $TestDrive "missing\Glasswork.exe") `
            -Version "1.5.0" `
            -CleanupDirectory $updaterDirectory `
            -NoProgress

        $LASTEXITCODE | Should -Be 0
        Test-Path $updaterDirectory | Should -BeFalse
    }

    It "Reports progress successfully from the wrapper under Windows PowerShell" {
        $updaterDirectory = Join-Path $TestDrive "progress-updater"
        $capturedStatusPath = Join-Path $TestDrive "captured-status.txt"
        New-Item -ItemType Directory -Path $updaterDirectory | Out-Null
        Copy-Item (Join-Path $scriptRoot "scripts\release-update.ps1") $updaterDirectory
        $escapedCapturePath = $capturedStatusPath.Replace("'", "''")
        @"
function Invoke-ReleaseUpdate {
    param(
        [int]`$AppProcessId,
        [string]`$InstallExePath,
        [string]`$Version,
        [scriptblock]`$ProgressReporter,
        [bool]`$ShowProgress
    )
    & `$ProgressReporter "Downloading Glasswork `$Version..." 25
    [System.IO.File]::ReadAllText(
        (Join-Path `$PSScriptRoot "update-status.txt")) |
        Set-Content -Path '$escapedCapturePath'
}
"@ | Set-Content (Join-Path $updaterDirectory "Invoke-ReleaseUpdate.ps1")
        $powershell = Join-Path $env:SystemRoot "System32\WindowsPowerShell\v1.0\powershell.exe"

        & $powershell `
            -NoProfile `
            -ExecutionPolicy Bypass `
            -File (Join-Path $updaterDirectory "release-update.ps1") `
            -AppProcessId 1234 `
            -InstallExePath (Join-Path $TestDrive "install\Glasswork.exe") `
            -Version "1.5.0" `
            -CleanupDirectory $updaterDirectory `
            -NoProgress

        $LASTEXITCODE | Should -Be 0
        (Get-Content $capturedStatusPath -Raw).Trim() |
            Should -Be "25|Downloading Glasswork 1.5.0..."
        Test-Path $updaterDirectory | Should -BeFalse
    }

    It "Launches the separate progress process under Windows PowerShell" {
        $updaterDirectory = Join-Path $TestDrive "progress-process-updater"
        $progressMarkerPath = Join-Path $TestDrive "progress-process.txt"
        New-Item -ItemType Directory -Path $updaterDirectory | Out-Null
        Copy-Item (Join-Path $scriptRoot "scripts\release-update.ps1") $updaterDirectory
        @'
function Invoke-ReleaseUpdate {
    param(
        [int]$AppProcessId,
        [string]$InstallExePath,
        [string]$Version,
        [scriptblock]$ProgressReporter,
        [bool]$ShowProgress
    )
}
'@ | Set-Content (Join-Path $updaterDirectory "Invoke-ReleaseUpdate.ps1")
        $escapedMarkerPath = $progressMarkerPath.Replace("'", "''")
        @"
param(
    [string]`$StatusPath,
    [int]`$ParentProcessId,
    [string]`$Version
)
Set-Content -Path '$escapedMarkerPath' -Value (
    "`$(`$PSVersionTable.PSVersion.Major):`$Version")
"@ | Set-Content (Join-Path $updaterDirectory "Show-UpdateProgress.ps1")
        $powershell = Join-Path $env:SystemRoot "System32\WindowsPowerShell\v1.0\powershell.exe"

        & $powershell `
            -NoProfile `
            -ExecutionPolicy Bypass `
            -File (Join-Path $updaterDirectory "release-update.ps1") `
            -AppProcessId 1234 `
            -InstallExePath (Join-Path $TestDrive "install\Glasswork.exe") `
            -Version "1.5.0" `
            -CleanupDirectory $updaterDirectory

        $LASTEXITCODE | Should -Be 0
        (Get-Content $progressMarkerPath -Raw).Trim() | Should -Be "5:1.5.0"
        Test-Path $updaterDirectory | Should -BeFalse
    }

    It "Keeps the progress-window script compatible with Windows PowerShell" {
        $progressScript = Get-Content (
            Join-Path $scriptRoot "scripts\Show-UpdateProgress.ps1") -Raw

        $progressScript | Should -Not -Match '#Requires\s+-Version\s+7'
    }

    It "Enables visual styles before creating the progress bar" {
        $progressScript = Get-Content (
            Join-Path $scriptRoot "scripts\Show-UpdateProgress.ps1") -Raw

        $enableVisualStylesIndex = $progressScript.IndexOf(
            '[System.Windows.Forms.Application]::EnableVisualStyles()')
        $progressBarIndex = $progressScript.IndexOf(
            '$progress = [System.Windows.Forms.ProgressBar]::new()')

        $enableVisualStylesIndex | Should -BeGreaterOrEqual 0
        $enableVisualStylesIndex | Should -BeLessThan $progressBarIndex
    }

    It "Renders reported milestones as a determinate 0 to 100 progress bar" {
        $progressScript = Get-Content (
            Join-Path $scriptRoot "scripts\Show-UpdateProgress.ps1") -Raw

        $progressScript | Should -Match '\$progress\.Minimum\s*=\s*0'
        $progressScript | Should -Match '\$progress\.Maximum\s*=\s*100'
        $progressScript | Should -Match '\$progress\.Style\s*=\s*"Continuous"'
        $progressScript | Should -Match '\$progress\.Value\s*=\s*\$percentage'
    }
}
