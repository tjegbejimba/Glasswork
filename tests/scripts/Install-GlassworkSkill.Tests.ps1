BeforeAll {
    $script:RepoRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
    $script:InstallScript = Join-Path (Join-Path $script:RepoRoot "scripts") "Install-GlassworkSkill.ps1"
    $script:CanonicalSource = Join-Path (Join-Path (Join-Path $script:RepoRoot "skills") "glasswork") "SKILL.md"

    function Invoke-GlassworkSkillInstaller {
        param([string[]]$Arguments)

        $output = & pwsh -NoProfile -File $script:InstallScript @Arguments 2>&1
        [pscustomobject]@{
            ExitCode = $LASTEXITCODE
            Output = $output | Out-String
        }
    }

    function New-SkillFile {
        param([string]$Name, [string]$Content)

        $directory = Join-Path $script:DestinationRoot $Name
        New-Item -ItemType Directory -Force -Path $directory | Out-Null
        Set-Content -Path (Join-Path $directory "SKILL.md") -Value $Content
    }
}

Describe "Install-GlassworkSkill" {
    BeforeEach {
        $script:DestinationRoot = Join-Path (Join-Path (Join-Path $script:RepoRoot ".artifacts") "skill-install-tests") ([guid]::NewGuid().ToString('N'))
        $script:CanonicalDestination = Join-Path $script:DestinationRoot "glasswork"
    }

    AfterEach {
        if (Test-Path $script:DestinationRoot) {
            Remove-Item $script:DestinationRoot -Recurse -Force
        }
    }

    It "installs only the canonical skill and updates it deliberately" {
        $installation = Invoke-GlassworkSkillInstaller -Arguments @("-Destination", $script:CanonicalDestination)
        $installation.ExitCode | Should -Be 0
        (Get-Content (Join-Path $script:CanonicalDestination "SKILL.md") -Raw) | Should -Be (Get-Content $script:CanonicalSource -Raw)
        @(Get-ChildItem $script:DestinationRoot -Directory).Name | Should -Be @("glasswork")

        $refusedUpdate = Invoke-GlassworkSkillInstaller -Arguments @("-Destination", $script:CanonicalDestination)
        $refusedUpdate.ExitCode | Should -Not -Be 0
        $refusedUpdate.Output | Should -Match "Pass -Force to update it deliberately"

        Set-Content -Path (Join-Path $script:CanonicalDestination "SKILL.md") -Value "stale copy"
        $update = Invoke-GlassworkSkillInstaller -Arguments @("-Destination", $script:CanonicalDestination, "-Force")
        $update.ExitCode | Should -Be 0
        (Get-Content (Join-Path $script:CanonicalDestination "SKILL.md") -Raw) | Should -Be (Get-Content $script:CanonicalSource -Raw)
    }

    It "removes retired redirect entry points and preserves skills it does not own" {
        foreach ($name in @("glasswork-start-work", "glasswork-resume", "glasswork-wrap-up", "plan-my-day")) {
            New-SkillFile -Name $name -Content "This compatibility entry point preserves the trigger. Load the canonical ``glasswork`` skill."
        }
        New-SkillFile -Name "glasswork-import-sprint" -Content "Hand-written sprint import workflow with its own policy."
        New-SkillFile -Name "glasswork-release" -Content "Release the Glasswork app."

        $installation = Invoke-GlassworkSkillInstaller -Arguments @("-Destination", $script:CanonicalDestination)

        $installation.ExitCode | Should -Be 0
        foreach ($name in @("glasswork-start-work", "glasswork-resume", "glasswork-wrap-up", "plan-my-day")) {
            Join-Path $script:DestinationRoot $name | Should -Not -Exist
        }
        Join-Path (Join-Path $script:DestinationRoot "glasswork-import-sprint") "SKILL.md" | Should -Exist
        $installation.Output | Should -Match "glasswork-import-sprint.*not a Glasswork redirect"
        Join-Path (Join-Path $script:DestinationRoot "glasswork-release") "SKILL.md" | Should -Exist
    }
}
