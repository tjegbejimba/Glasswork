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
# Asks the installed host to drain (pause writes, finish accepted ones, exit) so publishing can
# replace its binaries. It never kills the host: a host that cannot drain fails the publish.
function Invoke-GlassworkHostDrain {
    param(
        [Parameter(Mandatory = $true)][string]$InstallDir,
        [string]$RuntimeDirectory = $(
            if ($env:GLASSWORK_HOST_RUNTIME_DIR) { $env:GLASSWORK_HOST_RUNTIME_DIR }
            else { Join-Path $env:LOCALAPPDATA "Glasswork\host-runtime" }
        ),
        [int]$TimeoutSec = 60,
        [scriptblock]$Drain = {
            param($hostExe, $installDir, $runtimeDir, $timeoutMs)
            $output = & $hostExe drain --install-dir $installDir --runtime-dir $runtimeDir --timeout-ms $timeoutMs 2>&1
            [pscustomobject]@{ ExitCode = $LASTEXITCODE; Message = "$($output | Where-Object { $_ } | Select-Object -Last 1)" }
        }
    )

    $ErrorActionPreference = "Stop"
    $hostExe = Join-Path $InstallDir "Host\Glasswork.Host.exe"
    if (!(Test-Path $hostExe)) { return }
    $result = & $Drain $hostExe $InstallDir $RuntimeDirectory ($TimeoutSec * 1000)
    if ($result.ExitCode -ne 0) {
        throw "The running Glasswork host did not drain, so it was left running and nothing was replaced: $($result.Message)"
    }
}