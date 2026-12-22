. (Join-Path $PSScriptRoot "Install-CanvasExtension.ps1")

function Invoke-ReleaseUpdate {
    param(
        [Parameter(Mandatory = $true)]
        [int]$AppProcessId,

        [Parameter(Mandatory = $true)]
        [string]$InstallExePath,

        [Parameter(Mandatory = $true)]
        [string]$Version,

        [string]$MutexName = "Local\Glasswork.SelfUpdate",

        [string]$WorkDirectory = (Join-Path ([System.IO.Path]::GetTempPath()) "Glasswork\update-$([guid]::NewGuid())"),

        [scriptblock]$Downloader = {
            param($uri, $destination)
            Invoke-WebRequest -Uri $uri -OutFile $destination -UseBasicParsing
        },

        [scriptblock]$ProcessWaiter = {
            param($processId, $timeoutSec)
            try {
                $process = Get-Process -Id $processId -ErrorAction SilentlyContinue
                if ($process) {
                    $process | Wait-Process -Timeout $timeoutSec -ErrorAction Stop
                }
                return $true
            }
            catch {
                return $false
            }
        },

        [scriptblock]$MutexWaiter = {
            param($mutex, $timeoutMilliseconds)
            try {
                return $mutex.WaitOne($timeoutMilliseconds)
            }
            catch [System.Threading.AbandonedMutexException] {
                return $true
            }
        },

        [scriptblock]$Relauncher = {
            param($exe)
            if (Test-Path $exe) {
                Start-Process -FilePath $exe
            }
        },

        [scriptblock]$ReleasePageOpener = {
            param($uri)
            Start-Process $uri
        },

        [scriptblock]$ProgressReporter = {
            param($message, $percentage)
        },

        [bool]$ShowProgress = $true,

        [scriptblock]$HostDrainer = {
            param($installDir, $runtimeDir, $timeoutSec)
            $hostExe = Join-Path $installDir "Host\Glasswork.Host.exe"
            if (!(Test-Path $hostExe)) {
                return [pscustomobject]@{ Drained = $true; Message = "No Glasswork host is installed." }
            }

            # The host drains itself: it pauses writes, finishes accepted ones, then exits.
            # Nothing here ever kills a process, so a write is never cut off.
            $output = & $hostExe drain --install-dir $installDir --runtime-dir $runtimeDir --timeout-ms ($timeoutSec * 1000) 2>&1
            $exitCode = $LASTEXITCODE
            $message = ($output | Where-Object { $_ } | Select-Object -Last 1)
            try { $message = ($message | ConvertFrom-Json).message } catch { }
            if ($exitCode -ne 0) {
                return [pscustomobject]@{ Drained = $false; Message = "$message" }
            }

            # Rex bridges leave on their own once told the host is draining; wait for them.
            $deadline = (Get-Date).AddSeconds($timeoutSec)
            $prefix = [System.IO.Path]::GetFullPath($installDir).TrimEnd('\') + '\'
            while ($true) {
                $holding = @(Get-Process -ErrorAction SilentlyContinue | Where-Object {
                    $_.Id -ne $PID -and $_.Path -and $_.Path.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)
                })
                if ($holding.Count -eq 0) { break }
                if ((Get-Date) -ge $deadline) {
                    return [pscustomobject]@{
                        Drained = $false
                        Message = "Glasswork process(es) $($holding.Id -join ', ') are still running from the install directory."
                    }
                }
                Start-Sleep -Milliseconds 200
            }

            [pscustomobject]@{ Drained = $true; Message = "$message" }
        },

        [int]$HostDrainTimeoutSec = 60,

        [string]$RuntimeDirectory = $(
            if ($env:GLASSWORK_HOST_RUNTIME_DIR) { $env:GLASSWORK_HOST_RUNTIME_DIR }
            else { Join-Path $env:LOCALAPPDATA "Glasswork\host-runtime" }
        )
    )

    $ErrorActionPreference = "Stop"
    [Net.ServicePointManager]::SecurityProtocol =
        [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

    if ($Version -notmatch '^\d+\.\d+\.\d+$') {
        throw "Version must be in X.Y.Z form."
    }

    $installDirectory = Split-Path $InstallExePath -Parent
    $backupDirectory = "$installDirectory.update-backup"
    $archiveUri = "https://github.com/tjegbejimba/Glasswork/releases/download/v$Version/Glasswork-win-x64.zip"
    $checksumUri = "$archiveUri.sha256"
    $releasePageUri = "https://github.com/tjegbejimba/Glasswork/releases/tag/v$Version"
    $mutex = $null
    $mutexAcquired = $false
    $progressForm = $null
    $progressLabel = $null
    $progressBar = $null
    $installMoved = $false
    $appExited = $false
    $relaunchOnFailure = $false
    $stagingDirectory = "$installDirectory.update-staging"
    $updateLockPath = $null
    $ReleaseUpdateLock = {
        if ($updateLockPath) { Remove-Item -Force $updateLockPath -ErrorAction SilentlyContinue }
    }

    try {
        $mutex = New-Object System.Threading.Mutex($false, $MutexName)
        $mutexAcquired = & $MutexWaiter $mutex 0

        if (!$mutexAcquired) {
            if (!(& $ProcessWaiter $AppProcessId 60)) {
                throw "Glasswork did not exit within 60 seconds."
            }
            $appExited = $true

            $mutexAcquired = & $MutexWaiter $mutex 300000
            if (!$mutexAcquired) {
                throw "Another Glasswork update did not finish within 5 minutes."
            }

            $relaunchOnFailure = $true
            if (Test-Path $InstallExePath) {
                & $Relauncher $InstallExePath
            }
            return
        }
        $relaunchOnFailure = $true

        if (!(Test-Path $InstallExePath)) {
            throw "Installed executable was not found: $InstallExePath"
        }

        try {
            & $ReleasePageOpener $releasePageUri
        }
        catch {
            Write-Verbose "Could not open release notes: $_"
        }

        if (!(& $ProcessWaiter $AppProcessId 60)) {
            throw "Glasswork did not exit within 60 seconds."
        }
        $appExited = $true

        if ($ShowProgress -and [System.Environment]::OSVersion.Platform -eq 'Win32NT') {
            try {
                Add-Type -AssemblyName System.Windows.Forms -ErrorAction Stop
                $progressForm = New-Object System.Windows.Forms.Form
                $progressForm.Text = "Updating Glasswork..."
                $progressForm.Width = 320
                $progressForm.Height = 130
                $progressForm.StartPosition = 'CenterScreen'
                $progressForm.FormBorderStyle = 'FixedDialog'
                $progressForm.MaximizeBox = $false
                $progressForm.MinimizeBox = $false
                $progressForm.TopMost = $true

                $progressLabel = New-Object System.Windows.Forms.Label
                $progressLabel.Text = "Preparing Glasswork $Version..."
                $progressLabel.AutoSize = $true
                $progressLabel.Left = 12
                $progressLabel.Top = 20
                $progressForm.Controls.Add($progressLabel)

                $progressBar = New-Object System.Windows.Forms.ProgressBar
                $progressBar.Left = 12
                $progressBar.Top = 52
                $progressBar.Width = 280
                $progressBar.Height = 18
                $progressBar.Minimum = 0
                $progressBar.Maximum = 100
                $progressBar.Value = 0
                $progressBar.Style = 'Continuous'
                $progressForm.Controls.Add($progressBar)
                $progressForm.Show()
                [System.Windows.Forms.Application]::DoEvents()
            }
            catch {
                $progressForm = $null
            }
        }

        New-Item -ItemType Directory -Force -Path $WorkDirectory | Out-Null
        $archivePath = Join-Path $WorkDirectory "Glasswork-win-x64.zip"
        $checksumPath = "$archivePath.sha256"

        & $ProgressReporter "Downloading Glasswork $Version..." 25
        if ($progressLabel -and $progressBar) {
            $progressLabel.Text = "Downloading Glasswork $Version..."
            $progressBar.Value = 25
            [System.Windows.Forms.Application]::DoEvents()
        }
        & $Downloader $archiveUri $archivePath
        & $Downloader $checksumUri $checksumPath

        & $ProgressReporter "Verifying download..." 50
        if ($progressLabel -and $progressBar) {
            $progressLabel.Text = "Verifying download..."
            $progressBar.Value = 50
            [System.Windows.Forms.Application]::DoEvents()
        }
        $expectedHash = ((Get-Content $checksumPath -Raw).Trim() -split '\s+')[0]
        if ($expectedHash -notmatch '^[A-Fa-f0-9]{64}$') {
            throw "The release checksum file is invalid."
        }
        $actualHash = (Get-FileHash -Path $archivePath -Algorithm SHA256).Hash
        if ($actualHash -ne $expectedHash) {
            throw "The downloaded release failed SHA-256 verification."
        }

        if (Test-Path $stagingDirectory) {
            Remove-Item -Recurse -Force $stagingDirectory
        }
        & $ProgressReporter "Installing Glasswork $Version..." 75
        if ($progressLabel -and $progressBar) {
            $progressLabel.Text = "Installing Glasswork $Version..."
            $progressBar.Value = 75
            [System.Windows.Forms.Application]::DoEvents()
        }
        Expand-Archive -Path $archivePath -DestinationPath $stagingDirectory
        if (!(Test-Path (Join-Path $stagingDirectory "Glasswork.exe"))) {
            throw "The release archive does not contain Glasswork.exe."
        }

        if (Test-Path $backupDirectory) {
            Remove-Item -Recurse -Force $backupDirectory
        }

        # Raise the lock so nothing starts a host from this install while binaries move, then
        # let running hosts finish accepted writes and exit. A host that cannot drain in time
        # aborts the update with the install untouched.
        New-Item -ItemType Directory -Force -Path $RuntimeDirectory | Out-Null
        $updateLockPath = Join-Path $RuntimeDirectory "update.lock"
        Set-Content -Path $updateLockPath -Value "pid=$PID version=$Version"
        $drain = & $HostDrainer $installDirectory $RuntimeDirectory $HostDrainTimeoutSec
        if (!$drain -or !$drain.Drained) {
            throw "Glasswork host did not stop in time, so the update was not applied and your work is untouched: $($drain.Message)"
        }

        Move-Item -Path $installDirectory -Destination $backupDirectory
        $installMoved = $true
        Move-Item -Path $stagingDirectory -Destination $installDirectory
        $extensionBundle = Join-Path $installDirectory "CopilotExtensions\glasswork-task-viewer"
        if (Test-Path $extensionBundle) {
            # Canvas extension activation must never fail the app update: a
            # broken/incomplete bundle here must not roll back an otherwise
            # successful app install, so failures are only warned about.
            try {
                $canvasResult = Install-GlassworkCanvasExtension -SourcePath $extensionBundle
                if ($canvasResult.Status -eq "Failed") {
                    Write-Warning "Glasswork canvas extension activation failed: $($canvasResult.Message)"
                }
            }
            catch {
                Write-Warning "Glasswork canvas extension activation failed: $_"
            }
        }

        & $ProgressReporter "Restarting Glasswork..." 100
        if ($progressLabel -and $progressBar) {
            $progressLabel.Text = "Restarting Glasswork..."
            $progressBar.Value = 100
            [System.Windows.Forms.Application]::DoEvents()
        }
        & $ReleaseUpdateLock
        & $Relauncher $InstallExePath
        $installMoved = $false
        Remove-Item -Recurse -Force $backupDirectory -ErrorAction SilentlyContinue
    }
    catch {
        Write-Warning "Glasswork update failed: $_"

        if ($installMoved -and (Test-Path $backupDirectory)) {
            if (Test-Path $installDirectory) {
                Remove-Item -Recurse -Force $installDirectory
            }
            Move-Item -Path $backupDirectory -Destination $installDirectory
            $installMoved = $false
        }
        & $ReleaseUpdateLock

        if ($appExited -and $relaunchOnFailure -and (Test-Path $InstallExePath)) {
            & $Relauncher $InstallExePath
        }
    }
    finally {
        & $ReleaseUpdateLock
        if ($progressForm) {
            try { $progressForm.Close() } catch { }
            try { $progressForm.Dispose() } catch { }
        }
        if ($mutexAcquired -and $mutex) {
            try { $mutex.ReleaseMutex() } catch { }
        }
        if ($mutex) {
            try { $mutex.Dispose() } catch { }
        }
        if (Test-Path $WorkDirectory) {
            Remove-Item -Recurse -Force $WorkDirectory -ErrorAction SilentlyContinue
        }
        if (Test-Path $stagingDirectory) {
            Remove-Item -Recurse -Force $stagingDirectory -ErrorAction SilentlyContinue
        }
    }
}
