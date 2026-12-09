#Requires -Version 7.0

[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = "Medium")]
param(
    [string]$Destination = (Join-Path (Join-Path (Join-Path $HOME ".agents") "skills") "glasswork"),
    [switch]$Force,
    [switch]$IncludeCompatibility
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path $PSScriptRoot -Parent
$targetDirectory = [IO.Path]::GetFullPath($Destination)
$entries = [System.Collections.Generic.List[object]]::new()
$entries.Add([pscustomobject]@{
    Name = "glasswork"
    Source = Join-Path (Join-Path (Join-Path (Join-Path $repoRoot ".github") "skills") "glasswork") "SKILL.md"
    TargetDirectory = $targetDirectory
    Target = Join-Path $targetDirectory "SKILL.md"
})

if ($IncludeCompatibility) {
    $skillsDirectory = Split-Path $targetDirectory -Parent
    foreach ($name in @(
        "glasswork-start-work",
        "glasswork-resume",
        "glasswork-wrap-up",
        "plan-my-day",
        "glasswork-import-sprint"
    )) {
        $entries.Add([pscustomobject]@{
            Name = $name
            Source = Join-Path (Join-Path (Join-Path $repoRoot "skills") $name) "SKILL.md"
            TargetDirectory = Join-Path $skillsDirectory $name
            Target = Join-Path (Join-Path $skillsDirectory $name) "SKILL.md"
        })
    }
}

foreach ($entry in $entries) {
    if (-not (Test-Path $entry.Source -PathType Leaf)) {
        throw "Repository-owned skill '$($entry.Name)' was not found at '$($entry.Source)'."
    }
    if ((Test-Path $entry.Target -PathType Leaf) -and -not $Force) {
        throw "A Glasswork skill already exists at '$($entry.Target)'. Pass -Force to update it deliberately."
    }
}

foreach ($entry in $entries) {
    if ($PSCmdlet.ShouldProcess($entry.Target, "Install repository-owned '$($entry.Name)' skill")) {
        New-Item -ItemType Directory -Force -Path $entry.TargetDirectory | Out-Null
        Copy-Item -LiteralPath $entry.Source -Destination $entry.Target -Force
        Write-Output "Installed Glasswork skill at '$($entry.Target)'. It routes to guidance supplied by the installed CLI or MCP server."
    }
}
