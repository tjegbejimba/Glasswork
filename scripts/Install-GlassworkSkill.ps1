#Requires -Version 7.0

[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = "Medium")]
param(
    [string]$Destination = (Join-Path (Join-Path (Join-Path $HOME ".agents") "skills") "glasswork"),
    [switch]$Force
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path $PSScriptRoot -Parent
$source = Join-Path (Join-Path (Join-Path $repoRoot "skills") "glasswork") "SKILL.md"
$targetDirectory = [IO.Path]::GetFullPath($Destination)
$target = Join-Path $targetDirectory "SKILL.md"

if (-not (Test-Path $source -PathType Leaf)) {
    throw "Repository-owned skill 'glasswork' was not found at '$source'."
}
if ((Test-Path $target -PathType Leaf) -and -not $Force) {
    throw "A Glasswork skill already exists at '$target'. Pass -Force to update it deliberately."
}

if ($PSCmdlet.ShouldProcess($target, "Install repository-owned 'glasswork' skill")) {
    New-Item -ItemType Directory -Force -Path $targetDirectory | Out-Null
    Copy-Item -LiteralPath $source -Destination $target -Force
    Write-Output "Installed Glasswork skill at '$target'. It routes to guidance supplied by the installed CLI or MCP server."
}

# The canonical skill now carries these triggers; a leftover redirect would compete with it for the same prompts.
$skillsDirectory = Split-Path $targetDirectory -Parent
foreach ($name in @("glasswork-start-work", "glasswork-resume", "glasswork-wrap-up", "plan-my-day", "glasswork-import-sprint")) {
    $retiredDirectory = Join-Path $skillsDirectory $name
    $retiredSkill = Join-Path $retiredDirectory "SKILL.md"
    if (-not (Test-Path $retiredSkill -PathType Leaf)) {
        continue
    }
    $content = Get-Content -LiteralPath $retiredSkill -Raw
    $isRedirect = $content -match "compatibility entry ?point" -and $content -match "canonical ``glasswork`` skill"
    if (-not $isRedirect) {
        Write-Warning "Left '$retiredDirectory' in place: it is not a Glasswork redirect. Remove it if it duplicates the 'glasswork' skill."
        continue
    }
    if ($PSCmdlet.ShouldProcess($retiredDirectory, "Remove retired Glasswork redirect skill")) {
        Remove-Item -LiteralPath $retiredDirectory -Recurse -Force
        Write-Output "Removed retired redirect skill '$retiredDirectory'; the 'glasswork' skill handles its triggers."
    }
}
