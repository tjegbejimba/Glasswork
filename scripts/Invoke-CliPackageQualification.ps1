#Requires -Version 7.0

[CmdletBinding()]
param(
    [string]$ArtifactsPath = [IO.Path]::Combine(".artifacts", "cli-package-qualification")
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path $PSScriptRoot -Parent

function Join-PathSegments {
    param(
        [string]$BasePath,
        [string[]]$Segments
    )

    foreach ($segment in $Segments) {
        $BasePath = Join-Path $BasePath $segment
    }
    return $BasePath
}

$artifactsRoot = [IO.Path]::GetFullPath((Join-Path $repoRoot $ArtifactsPath))
$artifactsBase = [IO.Path]::GetFullPath((Join-Path $repoRoot ".artifacts")).TrimEnd(
    [IO.Path]::DirectorySeparatorChar,
    [IO.Path]::AltDirectorySeparatorChar)
$artifactsPrefix = $artifactsBase + [IO.Path]::DirectorySeparatorChar
$comparison = if ($IsWindows) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
if (-not $artifactsRoot.StartsWith($artifactsPrefix, $comparison)) {
    throw "ArtifactsPath must be a child of the repository-owned '.artifacts' directory."
}
$packagesPath = Join-Path $artifactsRoot "packages"
$toolsPath = Join-Path $artifactsRoot "tools"
$skillsPath = Join-PathSegments $artifactsRoot @("skills", "glasswork")

if (Test-Path $artifactsRoot) {
    Remove-Item $artifactsRoot -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $packagesPath, $toolsPath | Out-Null

$projectPath = Join-PathSegments $repoRoot @("src", "Glasswork.Cli", "Glasswork.Cli.csproj")
$project = [xml](Get-Content $projectPath -Raw)
$version = $project.Project.PropertyGroup.Version
if ([string]::IsNullOrWhiteSpace($version)) {
    throw "The CLI project does not declare a package version."
}

Push-Location $repoRoot
try {
    & dotnet pack $projectPath --configuration Release --output $packagesPath --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet pack failed with exit code $LASTEXITCODE."
    }

    & dotnet tool install --tool-path $toolsPath --add-source $packagesPath glasswork-cli --version $version --ignore-failed-sources
    if ($LASTEXITCODE -ne 0) {
        throw "Installing the locally packed glasswork-cli $version failed with exit code $LASTEXITCODE."
    }

    & pwsh -NoProfile -File (Join-Path $PSScriptRoot "Install-GlassworkSkill.ps1") `
        -Destination $skillsPath `
        -IncludeCompatibility
    if ($LASTEXITCODE -ne 0) {
        throw "Installing repository-owned skills into the isolated location failed with exit code $LASTEXITCODE."
    }
}
finally {
    Pop-Location
}

$toolPath = if ($IsWindows) {
    Join-Path $toolsPath "glasswork.exe"
}
else {
    Join-Path $toolsPath "glasswork"
}
if (-not (Test-Path $toolPath -PathType Leaf)) {
    throw "Installed CLI executable was not found at '$toolPath'."
}

function Invoke-InstalledCli {
    param([string[]]$Arguments)

    $output = & $script:toolPath @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Installed CLI command 'glasswork $($Arguments -join ' ')' failed with exit code $LASTEXITCODE."
    }
    return $output -join [Environment]::NewLine
}

$help = Invoke-InstalledCli -Arguments @("--help")
$versionOutput = Invoke-InstalledCli -Arguments @("--version")
if ($versionOutput.Trim() -ne $version) {
    throw "Installed CLI reported version '$($versionOutput.Trim())'; expected '$version'."
}
$manifestText = Invoke-InstalledCli -Arguments @("guide", "manifest")
$manifest = $manifestText | ConvertFrom-Json
$expectedGuides = @("bootstrap", "task-read-update", "task-start-resume", "wrap-up", "sprint-import", "plan-my-day")
if ($manifest.version -ne $version -or $manifest.provider -ne "glasswork-cli") {
    throw "The installed guide manifest does not identify this CLI package version."
}
foreach ($guideName in $expectedGuides) {
    if ($guideName -notin $manifest.guides) {
        throw "The installed CLI manifest does not advertise '$guideName'."
    }
    $installedGuide = Invoke-InstalledCli -Arguments @("guide", $guideName)
    $sourceGuide = Get-Content (Join-PathSegments $repoRoot @("guidance", "cli", "$guideName.md")) -Raw
    if (($installedGuide -replace "\r\n?", "`n").TrimEnd() -cne
        ($sourceGuide -replace "\r\n?", "`n").TrimEnd()) {
        throw "Installed guidance '$guideName' does not match the repository-owned source."
    }
}

$capabilities = (Invoke-InstalledCli -Arguments @("capabilities", "--json")) | ConvertFrom-Json
$requiredGuarantees = @(
    "resource_revisions",
    "client_mutation_ids",
    "creation_if_absent",
    "guarded_updates",
    "idempotent_replay",
    "recoverable_atomic_commit",
    "vault_containment",
    "self_write_tracking",
    "authoritative_ado_reconciliation"
)
foreach ($guarantee in $requiredGuarantees) {
    if ($guarantee -notin $capabilities.managedWriteGuarantees) {
        throw "Installed capabilities omit required managed-write guarantee '$guarantee'."
    }
}

$helpPaths = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($line in ($help -split "\r?\n")) {
    if ($line -match '^\s+glasswork\s+(?<command>.+)$') {
        $command = $Matches.command -replace '\s*[<\[].*$', ""
        $helpPaths.Add($command.Trim()) | Out-Null
    }
}
$references = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($guideName in $expectedGuides) {
    $guideText = Get-Content (Join-PathSegments $repoRoot @("guidance", "cli", "$guideName.md")) -Raw
    foreach ($match in [regex]::Matches($guideText, 'glasswork(?:\s+[a-z][a-z0-9-]*){1,3}')) {
        $tokens = $match.Value -split '\s+'
        $command = if ($tokens[1] -in @("task", "artifact", "vault", "backlog", "my-day", "overdue")) {
            "$($tokens[1]) $($tokens[2])"
        }
        elseif ($tokens[1] -eq "guide" -and $tokens.Count -ge 3) {
            "guide"
        }
        else {
            $tokens[1]
        }
        $references.Add($command) | Out-Null
    }
}
foreach ($reference in $references) {
    if ($reference -notin $helpPaths) {
        throw "Packaged guidance references unsupported CLI command 'glasswork $reference'."
    }
}
$commandOperations = @{
    "backlog list" = "backlog.list"
    "my-day list" = "my-day.list"
    "overdue list" = "overdue.list"
    "task query" = "task.query"
    "task list" = "task.list"
    "task read" = "task.read"
    "task create" = "task.create"
    "task link-add" = "task.link.add"
    "task reconcile-ado" = "task.ado.reconcile"
    "task search" = "task.search"
    "task my-day-set" = "task.my-day.set"
    "task my-day-toggle" = "task.my-day.toggle"
    "task update" = "task.update"
    "task notes-update" = "task.notes.update"
    "task context" = "task.context.read"
    "task status-update" = "task.status.update"
    "task complete" = "task.complete"
    "task subtask-add" = "subtask.create"
    "task subtask-status" = "subtask.status.update"
    "artifact get" = "artifact.read"
    "artifact add" = "artifact.create"
    "vault resolve" = "vault.resolve"
}
foreach ($reference in $references) {
    if ($commandOperations.ContainsKey($reference) -and
        $commandOperations[$reference] -notin $capabilities.operations) {
        throw "Installed CLI help exposes '$reference', but capabilities omit '$($commandOperations[$reference])'."
    }
}
$skillNames = @(
    "glasswork",
    "glasswork-start-work",
    "glasswork-resume",
    "glasswork-wrap-up",
    "plan-my-day",
    "glasswork-import-sprint"
)
foreach ($skillName in $skillNames) {
    $installedSkill = if ($skillName -eq "glasswork") {
        Join-Path $skillsPath "SKILL.md"
    }
    else {
        Join-PathSegments (Split-Path $skillsPath -Parent) @($skillName, "SKILL.md")
    }
    if (-not (Test-Path $installedSkill -PathType Leaf)) {
        throw "Isolated skill installation did not produce '$installedSkill'."
    }
}

$evidence = [ordered]@{
    platform = [Runtime.InteropServices.RuntimeInformation]::OSDescription
    frameworkDescription = [Runtime.InteropServices.RuntimeInformation]::FrameworkDescription
    cliVersion = $version
    installedTool = $toolPath
    guidesRetrieved = $expectedGuides
    supportedCommandReferences = @($references | Sort-Object)
    operations = @($capabilities.operations)
    managedWriteGuarantees = @($capabilities.managedWriteGuarantees)
    installedSkills = $skillNames
}
$evidencePath = Join-Path $artifactsRoot "qualification.json"
$evidence | ConvertTo-Json -Depth 8 | Set-Content -Path $evidencePath -Encoding utf8
Write-Output "Qualified installed glasswork-cli ${version}: $($expectedGuides.Count) guides, $($references.Count) command references, $($skillNames.Count) skills."
Write-Output "Evidence: $evidencePath"
