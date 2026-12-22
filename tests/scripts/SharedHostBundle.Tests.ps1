BeforeAll {
    $script:repoRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
}

Describe "BundleSharedHost target" {
    # Merge-evidence builds redirect every project's output with --artifacts-path, so the host's
    # output is not under src\Glasswork.Host\bin.
    It "bundles Host\Glasswork.Host.exe when outputs are redirected with --artifacts-path" {
        $artifacts = Join-Path $TestDrive "artifacts"
        dotnet build (Join-Path $script:repoRoot "src\Glasswork.App\Glasswork.csproj") `
            -c Debug -p:Platform=x64 --artifacts-path $artifacts --nologo -v quiet -tl:off | Out-Null
        $LASTEXITCODE | Should -Be 0

        $appExe = Get-ChildItem $artifacts -Recurse -Filter Glasswork.exe | Select-Object -First 1
        $appExe | Should -Not -BeNullOrEmpty
        Test-Path (Join-Path $appExe.DirectoryName "Host\Glasswork.Host.exe") | Should -BeTrue
    }
}
