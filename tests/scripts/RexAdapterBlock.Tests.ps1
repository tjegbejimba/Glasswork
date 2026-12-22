<#
.SYNOPSIS
    Behavioral test of rex-adapter\block.lua through a stubbed Rex API (python + lupa).
#>

BeforeDiscovery {
    $script:HasLupa = $false
    if (Get-Command python -ErrorAction SilentlyContinue) {
        python -c "import lupa" 2>$null
        $script:HasLupa = ($LASTEXITCODE -eq 0)
    }
}

Describe "Rex adapter block.lua" {
    It "completes the displayed Subtask and never retargets" -Skip:(-not $script:HasLupa) {
        $root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
        $output = python (Join-Path $PSScriptRoot "rex-adapter\block_lua_test.py") (Join-Path $root "rex-adapter\block.lua") 2>&1
        $LASTEXITCODE | Should -Be 0 -Because ($output -join "`n")
    }
}
