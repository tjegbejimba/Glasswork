function Add-GlassworkRexAdapter {
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$PublishDirectory
    )

    $ErrorActionPreference = "Stop"
    $destination = Join-Path $PublishDirectory "RexAdapter"
    New-Item -ItemType Directory -Force -Path $destination | Out-Null
    Copy-Item -Path (Join-Path $RepoRoot "rex-adapter\*") -Destination $destination -Force
}

# Publishes the self-contained shared host beside the app and bundles the opt-in Rex adapter
# files. Packaging only copies files; it never edits any Rex configuration (ADR 0029).
function Publish-GlassworkSharedHost {
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$PublishDirectory
    )

    $ErrorActionPreference = "Stop"
    dotnet publish (Join-Path $RepoRoot "src\Glasswork.Host\Glasswork.Host.csproj") `
        -c Release -r win-x64 --self-contained `
        -o (Join-Path $PublishDirectory "Host") `
        --nologo --verbosity minimal
    if ($LASTEXITCODE -ne 0) { throw "Shared host publish failed" }
    Add-GlassworkRexAdapter -RepoRoot $RepoRoot -PublishDirectory $PublishDirectory
}
