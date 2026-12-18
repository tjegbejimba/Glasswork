#Requires -Version 7.0

# Release automation plans the next version from the latest immutable tag and
# fails closed when a committed version has no tag (see blocker #630). Only
# Release PRs may change release versions or add versioned changelog sections.

$script:ReleaseVersionGuardProjects = [ordered]@{
    "src/Glasswork.App/Glasswork.csproj" = @(
        "Version",
        "AssemblyVersion",
        "FileVersion",
        "InformationalVersion"
    )
    "src/Glasswork.Mcp/Glasswork.Mcp.csproj" = @("Version")
}

$script:ReleaseVersionGuardChangelogs = @(
    "CHANGELOG.md",
    "src/Glasswork.Mcp/CHANGELOG.md"
)

$script:ReleaseVersionPattern = '(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)'

function Get-ReleaseVersionGuardPaths {
    return @($script:ReleaseVersionGuardProjects.Keys) +
        @($script:ReleaseVersionGuardChangelogs)
}

function Test-ReleasePullRequest {
    param(
        [AllowEmptyString()]
        [AllowNull()]
        [string]$HeadRef,

        [AllowEmptyString()]
        [AllowNull()]
        [string]$Title
    )

    if ($HeadRef -cmatch '^automation/release-(app|mcp)$') {
        return $true
    }

    return $Title -cmatch "^Release (App|Mcp|Glasswork) v$script:ReleaseVersionPattern$"
}

function Get-ProjectVersionElements {
    param(
        [AllowEmptyString()]
        [string]$Content,

        [Parameter(Mandatory = $true)]
        [string]$Element
    )

    return @(
        [regex]::Matches(
            $Content,
            "<$Element(?:\s[^>]*)?>\s*([^<]*?)\s*</$Element>") |
            ForEach-Object { $_.Groups[1].Value }
    )
}

function Get-VersionedChangelogHeadings {
    param(
        [AllowEmptyString()]
        [string]$Content
    )

    $pattern = "(?m)^##\s+(\[$script:ReleaseVersionPattern\]|(?:App|Mcp)\s+v$script:ReleaseVersionPattern)"
    return @(
        [regex]::Matches($Content, $pattern) |
            ForEach-Object { $_.Groups[1].Value -replace '\s+', ' ' }
    )
}

function Get-ReleaseVersionGuardViolations {
    param(
        [Parameter(Mandatory = $true)]
        [hashtable]$BaseFiles,

        [Parameter(Mandatory = $true)]
        [hashtable]$HeadFiles
    )

    $violations = [System.Collections.Generic.List[string]]::new()

    foreach ($project in $script:ReleaseVersionGuardProjects.GetEnumerator()) {
        $baseContent = [string]$BaseFiles[$project.Key]
        $headContent = [string]$HeadFiles[$project.Key]
        foreach ($element in $project.Value) {
            $before = @(Get-ProjectVersionElements -Content $baseContent -Element $element)
            $after = @(Get-ProjectVersionElements -Content $headContent -Element $element)
            if (($before -join "`n") -cne ($after -join "`n")) {
                $violations.Add(
                    "$($project.Key): <$element> changed from '$($before -join ', ')' to '$($after -join ', ')'.")
            }
        }
    }

    foreach ($changelog in $script:ReleaseVersionGuardChangelogs) {
        $before = [System.Collections.Generic.HashSet[string]]::new(
            [string[]]@(Get-VersionedChangelogHeadings -Content ([string]$BaseFiles[$changelog])),
            [System.StringComparer]::Ordinal)
        foreach ($heading in Get-VersionedChangelogHeadings -Content ([string]$HeadFiles[$changelog])) {
            if (-not $before.Contains($heading)) {
                $violations.Add("${changelog}: adds versioned section '## $heading'.")
            }
        }
    }

    return $violations.ToArray()
}

function Get-GitFileContent {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Revision,

        [Parameter(Mandatory = $true)]
        [string]$Path
    )

    & git cat-file -e "${Revision}:$Path" 2>$null
    if ($LASTEXITCODE -ne 0) {
        return ""
    }

    $content = & git show "${Revision}:$Path"
    if ($LASTEXITCODE -ne 0) {
        throw "Unable to read '$Path' at '$Revision'."
    }
    return ($content -join "`n")
}

function Invoke-ReleaseVersionGuard {
    param(
        [Parameter(Mandatory = $true)]
        [string]$BaseSha,

        [Parameter(Mandatory = $true)]
        [string]$HeadSha,

        [AllowEmptyString()]
        [string]$HeadRef = "",

        [AllowEmptyString()]
        [string]$Title = ""
    )

    if (Test-ReleasePullRequest -HeadRef $HeadRef -Title $Title) {
        Write-Host "Release PR detected; release version changes are allowed."
        return
    }

    $mergeBase = (& git merge-base $BaseSha $HeadSha)
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($mergeBase)) {
        throw "Unable to resolve the merge base of '$BaseSha' and '$HeadSha'."
    }
    $mergeBase = $mergeBase.Trim()

    $baseFiles = @{}
    $headFiles = @{}
    foreach ($path in Get-ReleaseVersionGuardPaths) {
        $baseFiles[$path] = Get-GitFileContent -Revision $mergeBase -Path $path
        $headFiles[$path] = Get-GitFileContent -Revision $HeadSha -Path $path
    }

    $violations = @(Get-ReleaseVersionGuardViolations -BaseFiles $baseFiles -HeadFiles $headFiles)
    if ($violations.Count -eq 0) {
        Write-Host "No release version changes outside a Release PR."
        return
    }

    foreach ($violation in $violations) {
        Write-Host "::error::$violation"
    }
    throw ("Release versions and versioned changelog sections may change only in a Release PR " +
        "(head branch 'automation/release-app|mcp' or title 'Release App|Mcp|Glasswork vX.Y.Z'). " +
        "Let the Release evaluator bump versions; use semver:* labels to choose the bump.")
}
