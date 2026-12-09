BeforeAll {
    $script:RepoRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
    $script:InstallScript = Join-Path (Join-Path $script:RepoRoot "scripts") "Install-GlassworkSkill.ps1"

    function Invoke-GlassworkSkillInstaller {
        param([string[]]$Arguments)

        $output = & pwsh -NoProfile -File $script:InstallScript @Arguments 2>&1
        [pscustomobject]@{
            ExitCode = $LASTEXITCODE
            Output = $output | Out-String
        }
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

    It "deliberately installs and updates all compatibility entry points without overwriting by default" {
        $installation = Invoke-GlassworkSkillInstaller -Arguments @(
            "-Destination", $script:CanonicalDestination, "-IncludeCompatibility"
        )
        $installation.ExitCode | Should -Be 0

        $skillNames = @(
            "glasswork",
            "glasswork-start-work",
            "glasswork-resume",
            "glasswork-wrap-up",
            "plan-my-day",
            "glasswork-import-sprint"
        )
        foreach ($skillName in $skillNames) {
            $installed = Join-Path (Join-Path $script:DestinationRoot $skillName) "SKILL.md"
            $installed | Should -Exist
            $source = if ($skillName -eq "glasswork") {
                Join-Path (Join-Path (Join-Path (Join-Path $script:RepoRoot ".github") "skills") "glasswork") "SKILL.md"
            }
            else {
                Join-Path (Join-Path (Join-Path $script:RepoRoot "skills") $skillName) "SKILL.md"
            }
            (Get-Content $installed -Raw) | Should -Be (Get-Content $source -Raw)
        }

        $refusedUpdate = Invoke-GlassworkSkillInstaller -Arguments @(
            "-Destination", $script:CanonicalDestination, "-IncludeCompatibility"
        )
        $refusedUpdate.ExitCode | Should -Not -Be 0
        $refusedUpdate.Output | Should -Match "Pass -Force to update it deliberately"

        Set-Content -Path (Join-Path (Join-Path $script:DestinationRoot "plan-my-day") "SKILL.md") -Value "stale copy"
        $update = Invoke-GlassworkSkillInstaller -Arguments @(
            "-Destination", $script:CanonicalDestination, "-IncludeCompatibility", "-Force"
        )
        $update.ExitCode | Should -Be 0
        (Get-Content (Join-Path (Join-Path $script:DestinationRoot "plan-my-day") "SKILL.md") -Raw) |
            Should -Be (Get-Content (Join-Path (Join-Path (Join-Path $script:RepoRoot "skills") "plan-my-day") "SKILL.md") -Raw)
    }
}
