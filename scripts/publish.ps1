<#
.SYNOPSIS
    Publishes Glasswork and installs shortcuts with proper icons + AUMID.
.DESCRIPTION
    Builds a self-contained Release publish, installs to a stable location,
    and creates Start Menu + Desktop shortcuts with correct identity.
#>
param(
    [string]$InstallDir = "$env:LOCALAPPDATA\Programs\Glasswork"
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path $PSScriptRoot -Parent
$AppProject = Join-Path $RepoRoot "src\Glasswork.App"

Write-Host "=== Glasswork Publish ===" -ForegroundColor Cyan

# 1. Stop the app, then drain the shared host (never kill it: an accepted write must finish)
. (Join-Path $PSScriptRoot "Publish-SharedHost.ps1")
$procs = @(Get-Process -Name Glasswork -ErrorAction SilentlyContinue)
foreach ($p in $procs) {
    Write-Host "Stopping running instance (PID $($p.Id))..."
    Stop-Process -Id $p.Id -Force
}
if ($procs) { Start-Sleep 2 }
Invoke-GlassworkHostDrain -InstallDir $InstallDir

# 2. Publish
Write-Host "Publishing Release build..."
dotnet publish $AppProject -c Release -p:Platform=x64 --self-contained -r win-x64 -o $InstallDir
if ($LASTEXITCODE -ne 0) { throw "Publish failed" }

Publish-GlassworkSharedHost -RepoRoot $RepoRoot -PublishDirectory $InstallDir

# Publish the user-scoped canvas extension beside the app release. The host is
# self-contained so opening a Task does not depend on the native app process or
# a separately installed .NET runtime.
$version = (Select-String -Path (Join-Path $AppProject "Glasswork.csproj") -Pattern '<Version>([^<]+)</Version>').Matches.Groups[1].Value
if ([string]::IsNullOrWhiteSpace($version)) { throw "Unable to determine the Glasswork version for the canvas host bundle." }
$sourceRevision = (& git -C $RepoRoot rev-parse HEAD 2>$null)
if ([string]::IsNullOrWhiteSpace($sourceRevision)) { $sourceRevision = "local" }

$canvasBundleStaging = Join-Path $env:TEMP "Glasswork-CanvasBundle-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Force -Path $canvasBundleStaging | Out-Null
try {
    Copy-Item (Join-Path $RepoRoot ".github\extensions\glasswork-task-viewer\extension.mjs") $canvasBundleStaging -Force
    $versionedHostStaging = Join-Path $canvasBundleStaging "host\$version"
    dotnet publish (Join-Path $RepoRoot "tools\Glasswork.CanvasHost\Glasswork.CanvasHost.csproj") `
        -c Release -r win-x64 --self-contained -o $versionedHostStaging `
        -p:Version=$version -p:RepositoryCommit=$sourceRevision `
        --nologo --verbosity minimal
    if ($LASTEXITCODE -ne 0) { throw "Canvas host publish failed" }
    Set-Content -Path (Join-Path $canvasBundleStaging "host\active.txt") -Value $version -Encoding ascii
    $canvasHostSha256 = (Get-FileHash -Algorithm SHA256 -Path (Join-Path $versionedHostStaging "Glasswork.CanvasHost.exe")).Hash.ToLowerInvariant()
    [ordered]@{
        version        = $version
        sourceRevision = $sourceRevision
        sha256         = $canvasHostSha256
    } | ConvertTo-Json | Set-Content -Path (Join-Path $canvasBundleStaging "manifest.json")

    . (Join-Path $RepoRoot "scripts\Install-CanvasExtension.ps1")
    $canvasInstallResult = Install-GlassworkCanvasExtension -SourcePath $canvasBundleStaging
    if ($canvasInstallResult.Status -eq "Failed") {
        Write-Warning "Canvas extension activation failed: $($canvasInstallResult.Message)"
    }
    else {
        Write-Host "  [OK] Canvas extension: $($canvasInstallResult.Status) v$($canvasInstallResult.Version)" -ForegroundColor Green
    }
}
finally {
    if (Test-Path $canvasBundleStaging) {
        Remove-Item -Recurse -Force $canvasBundleStaging -ErrorAction SilentlyContinue
    }
}

# 3. Verify critical files
$exe = Join-Path $InstallDir "Glasswork.exe"
$ico = Join-Path $InstallDir "Assets\AppIcon.ico"
$png = Join-Path $InstallDir "Assets\AppIcon.png"

$checks = @(
    @{ Path = $exe; Label = "Executable" }
    @{ Path = $ico; Label = "ICO icon" }
    @{ Path = $png; Label = "PNG icon" }
)

$allGood = $true
foreach ($check in $checks) {
    if (Test-Path $check.Path) {
        Write-Host "  [OK] $($check.Label)" -ForegroundColor Green
    } else {
        Write-Host "  [MISSING] $($check.Label): $($check.Path)" -ForegroundColor Red
        $allGood = $false
    }
}
if (-not $allGood) { throw "Critical files missing from publish output" }

# 4. Create shortcuts
$shell = New-Object -ComObject WScript.Shell

function New-GlassworkShortcut($Path) {
    $sc = $shell.CreateShortcut($Path)
    $sc.TargetPath = $exe
    $sc.WorkingDirectory = $InstallDir
    $sc.IconLocation = "$ico,0"
    $sc.Description = "Glasswork - Task Manager backed by Obsidian"
    $sc.Save()
    Write-Host "  Created: $Path" -ForegroundColor Green
}

$startMenu = [System.Environment]::GetFolderPath('StartMenu')
$desktop = [System.Environment]::GetFolderPath('Desktop')

Write-Host "Creating shortcuts..."
New-GlassworkShortcut (Join-Path $startMenu "Programs\Glasswork.lnk")
New-GlassworkShortcut (Join-Path $desktop "Glasswork.lnk")

# 5. Summary
Write-Host ""
Write-Host "=== Publish Complete ===" -ForegroundColor Cyan
Write-Host "Install dir: $InstallDir"
Write-Host "Launch from: Start Menu, Desktop, or $exe"

# 6. Install Copilot CLI skills (skills/ -> ~/.copilot/skills/)
$skillsSrc = Join-Path $RepoRoot "skills"
if (Test-Path $skillsSrc) {
    $skillsDest = Join-Path $env:USERPROFILE ".copilot\skills"
    Write-Host ""
    Write-Host "Installing Copilot CLI skills to $skillsDest ..." -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path $skillsDest | Out-Null

    $skillDirs = Get-ChildItem -Path $skillsSrc -Directory
    foreach ($skill in $skillDirs) {
        $destSkillDir = Join-Path $skillsDest $skill.Name
        if (Test-Path $destSkillDir) {
            Remove-Item -Recurse -Force $destSkillDir
        }
        Copy-Item -Recurse -Force -Path $skill.FullName -Destination $destSkillDir
        Write-Host "  [OK] $($skill.Name)" -ForegroundColor Green
    }
}

# 7. Stamp repo path into UI state for self-update
Write-Host ""
Write-Host "Stamping repo path into UI state..." -ForegroundColor Cyan
$stampScript = Join-Path $PSScriptRoot "Stamp-RepoPathToUiState.ps1"
. $stampScript
$uiStateFile = Join-Path $env:LOCALAPPDATA "Glasswork\ui-state.json"
Stamp-RepoPathToUiState -UiStateFilePath $uiStateFile -RepoPath $RepoRoot
Write-Host "  [OK] Repo path: $RepoRoot" -ForegroundColor Green

Write-Host ""
Write-Host "To update after code changes, run this script again." -ForegroundColor Yellow
