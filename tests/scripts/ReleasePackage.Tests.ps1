BeforeAll {
    $scriptRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
    . (Join-Path $scriptRoot "scripts\New-ReleasePackage.ps1")
}

Describe "New-ReleasePackage" {
    It "Creates the stable-named Windows archive and matching SHA-256 sidecar" {
        $publishDirectory = Join-Path $TestDrive "publish"
        $outputDirectory = Join-Path $TestDrive "release"
        $updaterDirectory = Join-Path $publishDirectory "Updater"
        $mcpUpdaterDirectory = Join-Path $publishDirectory "McpUpdater"
        New-Item -ItemType Directory -Path $publishDirectory, $updaterDirectory, $mcpUpdaterDirectory | Out-Null
        Set-Content -Path (Join-Path $publishDirectory "Glasswork.exe") -Value "release binary"
        Set-Content -Path (Join-Path $updaterDirectory "release-update.ps1") -Value "wrapper"
        Set-Content -Path (Join-Path $updaterDirectory "Invoke-ReleaseUpdate.ps1") -Value "updater"
        Set-Content -Path (Join-Path $updaterDirectory "Show-UpdateProgress.ps1") -Value "progress"
        Set-Content -Path (Join-Path $updaterDirectory "Install-CanvasExtension.ps1") -Value "canvas installer"
        Set-Content -Path (Join-Path $mcpUpdaterDirectory "install-mcp.ps1") -Value "wrapper"
        Set-Content -Path (Join-Path $mcpUpdaterDirectory "Install-McpTool.ps1") -Value "installer"
        Set-Content -Path (Join-Path $mcpUpdaterDirectory "Validate-McpReleasePublication.ps1") -Value "validation"
        New-Item -ItemType Directory -Path (Join-Path $publishDirectory "Host"), (Join-Path $publishDirectory "RexAdapter") | Out-Null
        Set-Content -Path (Join-Path $publishDirectory "Host\Glasswork.Host.exe") -Value "host binary"
        foreach ($adapterFile in "block.lua", "bridge.lua", "README.md") {
            Set-Content -Path (Join-Path $publishDirectory "RexAdapter\$adapterFile") -Value "adapter"
        }

        $result = New-ReleasePackage `
            -PublishDirectory $publishDirectory `
            -OutputDirectory $outputDirectory

        $result.ArchivePath | Should -Be (Join-Path $outputDirectory "Glasswork-win-x64.zip")
        $result.ChecksumPath | Should -Be (Join-Path $outputDirectory "Glasswork-win-x64.zip.sha256")
        Test-Path $result.ArchivePath | Should -BeTrue
        (Get-Content $result.ChecksumPath -Raw).Trim() |
            Should -Match "^[A-F0-9]{64}  Glasswork-win-x64\.zip$"

        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [System.IO.Compression.ZipFile]::OpenRead($result.ArchivePath)
        try {
            $entries = $archive.Entries.FullName
            $entries | Should -Contain "Glasswork.exe"
            $entries | Should -Contain "Updater/release-update.ps1"
            $entries | Should -Contain "Updater/Invoke-ReleaseUpdate.ps1"
            $entries | Should -Contain "Updater/Show-UpdateProgress.ps1"
            $entries | Should -Contain "Updater/Install-CanvasExtension.ps1"
            $entries | Should -Contain "McpUpdater/install-mcp.ps1"
            $entries | Should -Contain "McpUpdater/Install-McpTool.ps1"
            $entries | Should -Contain "McpUpdater/Validate-McpReleasePublication.ps1"
            $entries | Should -Contain "Host/Glasswork.Host.exe"
            $entries | Should -Contain "RexAdapter/block.lua"
            $entries | Should -Contain "RexAdapter/bridge.lua"
        }
        finally {
            $archive.Dispose()
        }
    }

    It "Rejects a publish output without the bundled updater" {
        $publishDirectory = Join-Path $TestDrive "publish-missing-updater"
        New-Item -ItemType Directory -Path $publishDirectory | Out-Null
        Set-Content -Path (Join-Path $publishDirectory "Glasswork.exe") -Value "release binary"

        {
            New-ReleasePackage `
                -PublishDirectory $publishDirectory `
                -OutputDirectory (Join-Path $TestDrive "release-missing-updater")
        } | Should -Throw "*Updater*"
    }

    It "Rejects a publish output without the bundled MCP updater" {
        $publishDirectory = Join-Path $TestDrive "publish-missing-mcp-updater"
        $updaterDirectory = Join-Path $publishDirectory "Updater"
        New-Item -ItemType Directory -Path $publishDirectory, $updaterDirectory | Out-Null
        Set-Content -Path (Join-Path $publishDirectory "Glasswork.exe") -Value "release binary"
        Set-Content -Path (Join-Path $updaterDirectory "release-update.ps1") -Value "wrapper"
        Set-Content -Path (Join-Path $updaterDirectory "Invoke-ReleaseUpdate.ps1") -Value "updater"
        Set-Content -Path (Join-Path $updaterDirectory "Show-UpdateProgress.ps1") -Value "progress"
        Set-Content -Path (Join-Path $updaterDirectory "Install-CanvasExtension.ps1") -Value "canvas installer"

        {
            New-ReleasePackage `
                -PublishDirectory $publishDirectory `
                -OutputDirectory (Join-Path $TestDrive "release-missing-mcp-updater")
        } | Should -Throw "*McpUpdater*"
    }

    It "Rejects a publish output without the bundled shared host" {
        $publishDirectory = Join-Path $TestDrive "publish-missing-host"
        New-Item -ItemType Directory -Path (Join-Path $publishDirectory "Updater"), (Join-Path $publishDirectory "McpUpdater"), (Join-Path $publishDirectory "RexAdapter") | Out-Null
        Set-Content -Path (Join-Path $publishDirectory "Glasswork.exe") -Value "release binary"
        foreach ($file in "Updater\release-update.ps1", "Updater\Invoke-ReleaseUpdate.ps1", "Updater\Show-UpdateProgress.ps1", "Updater\Install-CanvasExtension.ps1", "McpUpdater\install-mcp.ps1", "McpUpdater\Install-McpTool.ps1", "McpUpdater\Validate-McpReleasePublication.ps1", "RexAdapter\block.lua", "RexAdapter\bridge.lua", "RexAdapter\README.md") {
            Set-Content -Path (Join-Path $publishDirectory $file) -Value "x"
        }

        {
            New-ReleasePackage `
                -PublishDirectory $publishDirectory `
                -OutputDirectory (Join-Path $TestDrive "release-missing-host")
        } | Should -Throw "*Host*"
    }
}

Describe "Add-GlassworkRexAdapter" {
    BeforeAll {
        $scriptRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
        . (Join-Path $scriptRoot "scripts\Publish-SharedHost.ps1")
    }

    It "bundles the opt-in adapter files without touching the user's Rex config" {
        $repoRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
        $rexConfigDirectory = Join-Path $TestDrive "appdata\rex"
        New-Item -ItemType Directory -Path $rexConfigDirectory | Out-Null
        $rexConfig = Join-Path $rexConfigDirectory "init.lua"
        Set-Content -Path $rexConfig -Value "-- user config"
        $before = (Get-FileHash $rexConfig -Algorithm SHA256).Hash
        $publishDirectory = Join-Path $TestDrive "publish"
        New-Item -ItemType Directory -Path $publishDirectory | Out-Null

        $previous = $env:APPDATA
        $env:APPDATA = Join-Path $TestDrive "appdata"
        try {
            Add-GlassworkRexAdapter -RepoRoot $repoRoot -PublishDirectory $publishDirectory
        }
        finally {
            $env:APPDATA = $previous
        }

        foreach ($file in "block.lua", "bridge.lua", "README.md") {
            Test-Path (Join-Path $publishDirectory "RexAdapter\$file") | Should -BeTrue
        }
        (Get-FileHash $rexConfig -Algorithm SHA256).Hash | Should -Be $before
        Get-ChildItem $rexConfigDirectory | Should -HaveCount 1
    }

    It "drains the installed host before publishing and never kills it" {
        $installDir = Join-Path $TestDrive "install"
        New-Item -ItemType Directory -Path (Join-Path $installDir "Host") -Force | Out-Null
        Set-Content -Path (Join-Path $installDir "Host\Glasswork.Host.exe") -Value "host"
        $script:calls = @()

        Invoke-GlassworkHostDrain -InstallDir $installDir -RuntimeDirectory "rt" -TimeoutSec 7 -Drain {
            param($hostExe, $install, $runtime, $timeoutMs)
            $script:calls += "$runtime|$timeoutMs"
            [pscustomobject]@{ ExitCode = 0; Message = "drained" }
        }

        $script:calls | Should -Be @("rt|7000")
        Get-Content (Join-Path $scriptRoot "scripts\publish.ps1") -Raw | Should -Not -Match "Get-Process -Name Glasswork,\s*Glasswork\.Host"
    }

    It "fails the publish when the host cannot drain instead of replacing a running host" {
        $installDir = Join-Path $TestDrive "install-busy"
        New-Item -ItemType Directory -Path (Join-Path $installDir "Host") -Force | Out-Null
        Set-Content -Path (Join-Path $installDir "Host\Glasswork.Host.exe") -Value "host"

        {
            Invoke-GlassworkHostDrain -InstallDir $installDir -Drain {
                [pscustomobject]@{ ExitCode = 1; Message = "1 accepted write(s) still in flight" }
            }
        } | Should -Throw "*did not drain*"
    }

    It "does nothing when no host is installed" {
        $script:calls = @()
        Invoke-GlassworkHostDrain -InstallDir (Join-Path $TestDrive "fresh") -Drain { $script:calls += "called" }
        $script:calls | Should -HaveCount 0
    }

    It "never writes the Rex config from any packaging script" {
        $scriptRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
        foreach ($script in "publish.ps1", "Publish-SharedHost.ps1", "New-ReleasePackage.ps1") {
            Get-Content (Join-Path $scriptRoot "scripts\$script") -Raw | Should -Not -Match "init\.lua|\\rex\\"
        }
    }
}
