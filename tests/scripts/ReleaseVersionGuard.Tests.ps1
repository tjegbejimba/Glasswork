#Requires -Version 7.0

BeforeAll {
    $script:RepoRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
    . (Join-Path $script:RepoRoot "scripts\ReleaseVersionGuard.ps1")

    $script:AppProject = "src/Glasswork.App/Glasswork.csproj"
    $script:McpProject = "src/Glasswork.Mcp/Glasswork.Mcp.csproj"
    $script:McpChangelog = "src/Glasswork.Mcp/CHANGELOG.md"

    function New-AppProject {
        param([string]$Version = "1.5.6", [string]$Extra = "")
        @"
<Project>
  <PropertyGroup>
    <Version>$Version</Version>
    <AssemblyVersion>$Version.0</AssemblyVersion>
    <FileVersion>$Version.0</FileVersion>
    <InformationalVersion>$Version</InformationalVersion>$Extra
  </PropertyGroup>
</Project>
"@
    }

    function New-McpProject {
        param([string]$Version = "0.11.7", [string]$Extra = "")
        "<Project><PropertyGroup><Version>$Version</Version>$Extra</PropertyGroup></Project>"
    }

    function New-Files {
        param(
            [string]$App = (New-AppProject),
            [string]$Mcp = (New-McpProject),
            [string]$RootChangelog = "# Changelog`n`n## [Unreleased]`n`n## Mcp v0.11.7 — 2026-10-23`n",
            [string]$McpChangelog = "# Changelog`n`n## [0.11.7] — 2026-10-23`n"
        )
        @{
            $script:AppProject = $App
            $script:McpProject = $Mcp
            "CHANGELOG.md" = $RootChangelog
            $script:McpChangelog = $McpChangelog
        }
    }
}

Describe "Get-ReleaseVersionGuardViolations" {
    It "allows unrelated project, changelog, and Unreleased edits" {
        $head = New-Files `
            -App (New-AppProject -Extra "`n    <Nullable>enable</Nullable>") `
            -Mcp (New-McpProject -Extra "<PackAsTool>true</PackAsTool>") `
            -RootChangelog "# Changelog`n`n## [Unreleased]`n`n- New note.`n`n## Mcp v0.11.7 — 2026-10-23`n" `
            -McpChangelog "# Changelog`n`n## [0.11.7] — 2026-10-23`n`n- Reworded.`n"

        Get-ReleaseVersionGuardViolations -BaseFiles (New-Files) -HeadFiles $head |
            Should -BeNullOrEmpty
    }

    It "rejects the manual MCP bump and changelog section from PR #627" {
        $head = New-Files `
            -Mcp (New-McpProject -Version "0.12.0") `
            -McpChangelog "# Changelog`n`n## [0.12.0] — 2026-12-08`n`n## [0.11.7] — 2026-10-23`n"

        $violations = @(Get-ReleaseVersionGuardViolations -BaseFiles (New-Files) -HeadFiles $head)

        $violations.Count | Should -Be 2
        $violations[0] | Should -BeLike "*Glasswork.Mcp.csproj: <Version> changed from '0.11.7' to '0.12.0'*"
        $violations[1] | Should -Be "src/Glasswork.Mcp/CHANGELOG.md: adds versioned section '## [0.12.0]'."
    }

    It "rejects any single app version field change" {
        $head = New-Files -App ((New-AppProject) -replace '<FileVersion>[^<]+', '<FileVersion>1.5.7.0')

        $violations = @(Get-ReleaseVersionGuardViolations -BaseFiles (New-Files) -HeadFiles $head)

        $violations.Count | Should -Be 1
        $violations[0] | Should -BeLike "*Glasswork.csproj: <FileVersion>*"
    }

    It "rejects a new App or Mcp section in the root changelog" {
        $head = New-Files -RootChangelog (
            "# Changelog`n`n## [Unreleased]`n`n## App v1.5.7 — 2026-12-18`n`n## Mcp v0.11.7 — 2026-10-23`n")

        $violations = @(Get-ReleaseVersionGuardViolations -BaseFiles (New-Files) -HeadFiles $head)

        $violations | Should -Be @("CHANGELOG.md: adds versioned section '## App v1.5.7'.")
    }

    It "rejects adding a version element that did not exist" {
        $base = New-Files -Mcp "<Project><PropertyGroup /></Project>"

        @(Get-ReleaseVersionGuardViolations -BaseFiles $base -HeadFiles (New-Files)).Count |
            Should -Be 1
    }
}

Describe "Test-ReleasePullRequest" {
    It "accepts <Description>" -ForEach @(
        @{ Description = "the App automation branch"; HeadRef = "automation/release-app"; Title = "anything" }
        @{ Description = "the MCP automation branch"; HeadRef = "automation/release-mcp"; Title = "" }
        @{ Description = "a manual App Release PR title"; HeadRef = "rel"; Title = "Release Glasswork v1.5.7" }
        @{ Description = "a manual MCP Release PR title"; HeadRef = "rel"; Title = "Release Mcp v0.12.0" }
    ) {
        Test-ReleasePullRequest -HeadRef $HeadRef -Title $Title | Should -BeTrue
    }

    It "rejects <Description>" -ForEach @(
        @{ Description = "a feature PR"; HeadRef = "glasswork-cli-integration"; Title = "Consolidate Glasswork agent workflows" }
        @{ Description = "a lookalike branch"; HeadRef = "automation/release-app-fix"; Title = "" }
        @{ Description = "a title with trailing text"; HeadRef = "x"; Title = "Release Mcp v0.12.0 and more" }
        @{ Description = "a non-semver title"; HeadRef = "x"; Title = "Release App v1.5" }
    ) {
        Test-ReleasePullRequest -HeadRef $HeadRef -Title $Title | Should -BeFalse
    }
}

Describe "Invoke-ReleaseVersionGuard" {
    BeforeAll {
        $script:OriginalLocation = Get-Location
        $script:Repo = Join-Path ([System.IO.Path]::GetTempPath()) "release-version-guard-$([guid]::NewGuid().ToString('N'))"
        New-Item -ItemType Directory -Path $script:Repo | Out-Null
        Set-Location $script:Repo

        function Invoke-Git { & git @args; if ($LASTEXITCODE -ne 0) { throw "git $args failed" } }
        function Write-RepoFile {
            param([string]$Path, [string]$Content)
            $full = Join-Path $script:Repo $Path
            New-Item -ItemType Directory -Force -Path (Split-Path $full -Parent) | Out-Null
            Set-Content -Path $full -Value $Content -NoNewline
        }

        Invoke-Git init -q -b main
        Invoke-Git config user.email "guard@example.invalid"
        Invoke-Git config user.name "guard"
        Invoke-Git config commit.gpgsign false
        Write-RepoFile $script:McpProject (New-McpProject)
        Invoke-Git add -A
        Invoke-Git commit -q -m base
        $script:BaseSha = (& git rev-parse HEAD).Trim()

        Invoke-Git switch -q -c feature
        Write-RepoFile $script:McpProject (New-McpProject -Version "0.12.0")
        Invoke-Git commit -q -am bump
        $script:BumpSha = (& git rev-parse HEAD).Trim()

        Invoke-Git switch -q -c docs main
        Write-RepoFile "README.md" "docs"
        Invoke-Git add -A
        Invoke-Git commit -q -m docs
        $script:DocsSha = (& git rev-parse HEAD).Trim()
    }

    AfterAll {
        Set-Location $script:OriginalLocation
        Remove-Item -Recurse -Force $script:Repo -ErrorAction SilentlyContinue
    }

    It "fails a feature PR that bumps a release version" {
        { Invoke-ReleaseVersionGuard -BaseSha $script:BaseSha -HeadSha $script:BumpSha -HeadRef "feature" -Title "Feature" 6>$null } |
            Should -Throw "*only in a Release PR*"
    }

    It "passes the same bump in a Release PR" {
        { Invoke-ReleaseVersionGuard -BaseSha $script:BaseSha -HeadSha $script:BumpSha -HeadRef "automation/release-mcp" -Title "Release Mcp v0.12.0" 6>$null } |
            Should -Not -Throw
    }

    It "passes a PR without release version changes, including absent guarded files" {
        { Invoke-ReleaseVersionGuard -BaseSha $script:BaseSha -HeadSha $script:DocsSha -HeadRef "docs" -Title "Docs" 6>$null } |
            Should -Not -Throw
    }
}
