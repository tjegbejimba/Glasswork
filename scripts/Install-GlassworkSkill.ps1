#Requires -Version 7.0

[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = "Medium")]
param(
    [string]$Destination = (Join-Path $HOME ".agents\skills\glasswork"),
    [switch]$Force
)

$ErrorActionPreference = "Stop"
$source = Join-Path (Split-Path $PSScriptRoot -Parent) ".github\skills\glasswork\SKILL.md"
$targetDirectory = [IO.Path]::GetFullPath($Destination)
$target = Join-Path $targetDirectory "SKILL.md"

if (-not (Test-Path $source -PathType Leaf)) {
    throw "Canonical Glasswork skill was not found at '$source'."
}
if ((Test-Path $target -PathType Leaf) -and -not $Force) {
    throw "A Glasswork skill already exists at '$target'. Pass -Force to update it deliberately."
}

if ($PSCmdlet.ShouldProcess($target, "Install the repository-owned Glasswork skill")) {
    New-Item -ItemType Directory -Force -Path $targetDirectory | Out-Null
    Copy-Item -LiteralPath $source -Destination $target -Force
    Write-Output "Installed Glasswork skill at '$target'. It routes to guidance supplied by the installed CLI or MCP server."
}
