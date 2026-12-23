<#
.SYNOPSIS
    Targeted xUnit test runner for Maswadda.

.DESCRIPTION
    Supports fast filtered and category-scoped test execution inspired by Idrak's IDRAK_FILTER workflow,
    along with live progress tracking (-Progress), failure-focused output (-FailuresOnly), and file
    reporting (-FailuresFile).

    Environment variable fallbacks:
      - MASWADDA_FILTER               -> -Filter
      - MASWADDA_TEST_PROGRESS=1      -> -Progress
      - MASWADDA_TEST_FAILURES_ONLY=1 -> -FailuresOnly
      - MASWADDA_TEST_FAILURES_FILE   -> -FailuresFile

    As Idrak's runner: a run needs -Filter or -Category (never the full suite; only the owner runs everything), and
    -RerunFailed runs every test the failures file lists as failed, together, by name, in one run.

.EXAMPLE
    .\scripts\test.ps1 -RerunFailed -FailuresOnly -FailuresFile .\test-output\fails.txt
.EXAMPLE
    .\scripts\test.ps1 -Category Domain
.EXAMPLE
    .\scripts\test.ps1 -Filter "CanvasItem|Sqlite" -Progress -FailuresOnly
.EXAMPLE
    .\scripts\test.ps1 -Category Infrastructure -FailuresOnly -FailuresFile .\artifacts\test-failures.log
#>
[CmdletBinding()]
param(
    [string]$Filter = $env:MASWADDA_FILTER,
    [string[]]$Category,
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [switch]$NoBuild,
    [switch]$Restore,
    [switch]$List,
    [switch]$Detailed,
    [switch]$Progress,
    [switch]$FailuresOnly,
    [string]$FailuresFile = $env:MASWADDA_TEST_FAILURES_FILE,
    [switch]$RerunFailed
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$useProgress = $Progress.IsPresent -or ($env:MASWADDA_TEST_PROGRESS -eq '1')
$useFailuresOnly = $FailuresOnly.IsPresent -or ($env:MASWADDA_TEST_FAILURES_ONLY -eq '1')
$hasFailuresFile = -not [string]::IsNullOrWhiteSpace($FailuresFile)
$streamMode = (-not $List.IsPresent) -and ($useProgress -or $useFailuresOnly -or $hasFailuresFile)

$repoRoot = Split-Path -Parent $PSScriptRoot
$testProject = Join-Path $repoRoot 'tests\Maswadda.Tests\Maswadda.Tests.csproj'
$assetsFile = Join-Path $repoRoot 'tests\Maswadda.Tests\obj\project.assets.json'

if (-not (Test-Path $testProject)) {
    throw "Test project not found at '$testProject'."
}

$filterClauses = New-Object System.Collections.Generic.List[string]

if ($null -ne $Category -and $Category.Length -gt 0) {
    $categoryTerms = @()
    foreach ($cat in $Category) {
        if (-not [string]::IsNullOrWhiteSpace($cat)) {
            $categoryTerms += "Category=$($cat.Trim())"
        }
    }

    if ($categoryTerms.Count -eq 1) {
        $filterClauses.Add($categoryTerms[0])
    } elseif ($categoryTerms.Count -gt 1) {
        $filterClauses.Add("($($categoryTerms -join '|'))")
    }
}

if (-not [string]::IsNullOrWhiteSpace($Filter)) {
    $rawParts = $Filter -split '\|'
    $nameTerms = @()
    foreach ($part in $rawParts) {
        $trimmed = $part.Trim()
        if ([string]::IsNullOrWhiteSpace($trimmed)) {
            continue
        }

        if ($trimmed -match '[=~]') {
            $nameTerms += $trimmed
        } else {
            $nameTerms += "FullyQualifiedName~$trimmed"
        }
    }

    if ($nameTerms.Count -eq 1) {
        $filterClauses.Add($nameTerms[0])
    } elseif ($nameTerms.Count -gt 1) {
        $filterClauses.Add("($($nameTerms -join '|'))")
    }
}

$combinedFilter = $null
if ($filterClauses.Count -eq 1) {
    $combinedFilter = $filterClauses[0]
} elseif ($filterClauses.Count -gt 1) {
    $combinedFilter = "($($filterClauses -join '&'))"
}

if ($RerunFailed.IsPresent) {
    if (-not $hasFailuresFile -or -not (Test-Path $FailuresFile)) {
        Write-Host '-RerunFailed needs the failures file of the earlier run: pass -FailuresFile (or set MASWADDA_TEST_FAILURES_FILE).' -ForegroundColor Red
        exit 2
    }
    $failedNames = @(Get-Content -Path $FailuresFile | ForEach-Object { if ($_ -match '^\s*Failed\s+([^\s(\[]+)') { $Matches[1] } } | Select-Object -Unique)
    if ($failedNames.Count -eq 0) {
        Write-Host "No failed tests in '$FailuresFile'."
        exit 0
    }
    $combinedFilter = ($failedNames | ForEach-Object { "FullyQualifiedName=$_" }) -join '|'
}

if (-not $combinedFilter -and -not $List.IsPresent) {
    Write-Host 'No -Filter or -Category: pass a test name or group (never the full suite; only the owner runs everything).' -ForegroundColor Red
    exit 2
}

$dotnetArgs = New-Object System.Collections.Generic.List[string]
$dotnetArgs.Add('test')
$dotnetArgs.Add($testProject)
$dotnetArgs.Add('--configuration')
$dotnetArgs.Add($Configuration)

if (-not $Restore.IsPresent -and (Test-Path $assetsFile)) {
    $dotnetArgs.Add('--no-restore')
}

if ($NoBuild.IsPresent) {
    $dotnetArgs.Add('--no-build')
}

if ($List.IsPresent) {
    $dotnetArgs.Add('--list-tests')
}

if ($Detailed.IsPresent -or $streamMode) {
    $dotnetArgs.Add('--verbosity')
    $dotnetArgs.Add('normal')
    $dotnetArgs.Add('--logger')
    $dotnetArgs.Add('console;verbosity=detailed')
}

if ($combinedFilter) {
    $dotnetArgs.Add('--filter')
    $dotnetArgs.Add($combinedFilter)
    Write-Host "Filter: $combinedFilter" -ForegroundColor Cyan
} else {
    Write-Host 'Filter: <all tests>' -ForegroundColor Yellow
}

Write-Host "Running: dotnet $($dotnetArgs -join ' ')" -ForegroundColor DarkGray

if (-not $streamMode) {
    & dotnet @dotnetArgs
    exit $LASTEXITCODE
}

$passedCount = 0
$failedCount = 0
$skippedCount = 0
$currentTest = 'Initializing...'
$inFailureBlock = $false
$inBuildErrors = $false

$currentBlockLines = New-Object System.Collections.Generic.List[string]
$failureBlocks = New-Object System.Collections.Generic.List[string]
$buildErrorLines = New-Object System.Collections.Generic.List[string]
$summaryLines = New-Object System.Collections.Generic.List[string]

function Flush-FailureBlock {
    if ($script:inFailureBlock -and $script:currentBlockLines.Count -gt 0) {
        $script:failureBlocks.Add(($script:currentBlockLines -join [Environment]::NewLine))
    }
    $script:currentBlockLines.Clear()
    $script:inFailureBlock = $false
}

function Update-TestProgress {
    param([string]$OperationName)
    if ($script:useProgress) {
        $status = "[Passed: $($script:passedCount) | Failed: $($script:failedCount)]"
        if ($script:skippedCount -gt 0) {
            $status = "$status (Skipped: $($script:skippedCount))"
        }
        Write-Progress -Id 1 -Activity 'Maswadda Tests' -Status $status -CurrentOperation $OperationName
    }
}

$exitCode = 0
$prevErrorAction = $ErrorActionPreference
$ErrorActionPreference = 'Continue'

try {
    Update-TestProgress -OperationName $currentTest

    & dotnet @dotnetArgs 2>&1 | ForEach-Object {
        $line = $_.ToString()

        if ($line -match '^\s*Passed\s+(.+?)(?:\s+\[[^\]]+\])?\s*$') {
            Flush-FailureBlock
            $inBuildErrors = $false
            $passedCount++
            $currentTest = $Matches[1].Trim()
            Update-TestProgress -OperationName $currentTest
            if (-not $useFailuresOnly) {
                Write-Host $line -ForegroundColor Green
            }
            return
        }

        if ($line -match '^\s*Failed\s+(.+?)(?:\s+\[[^\]]+\])?\s*$') {
            Flush-FailureBlock
            $inBuildErrors = $false
            $failedCount++
            $currentTest = $Matches[1].Trim()
            $inFailureBlock = $true
            $currentBlockLines.Add($line)
            Update-TestProgress -OperationName $currentTest
            Write-Host $line -ForegroundColor Red
            return
        }

        if ($line -match '^\s*Skipped\s+(.+?)(?:\s+\[[^\]]+\])?\s*$') {
            Flush-FailureBlock
            $inBuildErrors = $false
            $skippedCount++
            $currentTest = $Matches[1].Trim()
            $inFailureBlock = $true
            $currentBlockLines.Add($line)
            Update-TestProgress -OperationName $currentTest
            Write-Host $line -ForegroundColor Yellow
            return
        }

        if ($line -match '^\s*(Passed!|Failed!)\s*-\s*Failed:\s*\d+' -or
            $line -match '^\s*(Test Run (Successful|Failed)\.|Total tests:|Passed:|Failed:|Skipped:)') {
            Flush-FailureBlock
            $inBuildErrors = $false
            $summaryLines.Add($line)
            $summaryColor = if ($line -match 'Failed') { 'Red' } elseif ($line -match 'Passed|Successful') { 'Green' } else { 'Cyan' }
            Write-Host $line -ForegroundColor $summaryColor
            return
        }

        if ($line -match ':\s*(?:fatal\s+)?error\s+[A-Z0-9]+\s*:' -or
            $line -match '^\s*(?:fatal\s+)?error\s+[A-Z0-9]+\s*:' -or
            $line -match '^\s*Build FAILED\.' -or
            $line -match '^\s*MSBUILD\s*:\s*error') {
            Flush-FailureBlock
            $inBuildErrors = $true
            $buildErrorLines.Add($line)
            Write-Host $line -ForegroundColor Red
            return
        }

        if ($inFailureBlock) {
            if ($line -match '^\s*(Starting test execution|A total of \d+ test files|Results File:|Attachments:|\[xUnit\.net\b)') {
                Flush-FailureBlock
                if (-not $useFailuresOnly) {
                    Write-Host $line
                }
                return
            }

            $currentBlockLines.Add($line)
            Write-Host $line
            return
        }

        if ($inBuildErrors) {
            if ($line -match '^\s*Time Elapsed\b') {
                $inBuildErrors = $false
            }
            $buildErrorLines.Add($line)
            Write-Host $line -ForegroundColor Red
            return
        }

        if (-not $useFailuresOnly) {
            Write-Host $line
        }
    }

    $exitCode = $LASTEXITCODE
    Flush-FailureBlock
}
finally {
    $ErrorActionPreference = $prevErrorAction
    if ($useProgress) {
        Write-Progress -Id 1 -Activity 'Maswadda Tests' -Completed
    }
}

if ($hasFailuresFile) {
    $parentDir = Split-Path -Parent $FailuresFile
    if (-not [string]::IsNullOrWhiteSpace($parentDir)) {
        New-Item -ItemType Directory -Path $parentDir -Force | Out-Null
    }

    $filterLabel = if ($combinedFilter) { $combinedFilter } else { '<all tests>' }
    $reportLines = New-Object System.Collections.Generic.List[string]
    $reportLines.Add('# Maswadda Test Report')
    $reportLines.Add("Timestamp: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz')")
    $reportLines.Add("Configuration: $Configuration")
    $reportLines.Add("Filter: $filterLabel")
    $reportLines.Add("ExitCode: $exitCode")
    $reportLines.Add('')

    if ($buildErrorLines.Count -gt 0) {
        $reportLines.Add('## Build Errors')
        foreach ($errLine in $buildErrorLines) {
            $reportLines.Add($errLine)
        }
        $reportLines.Add('')
    }

    $reportLines.Add('## Failed / Skipped Tests')
    if ($failureBlocks.Count -gt 0) {
        foreach ($block in $failureBlocks) {
            $reportLines.Add($block)
            $reportLines.Add('')
        }
    } else {
        $reportLines.Add('None.')
        $reportLines.Add('')
    }

    if ($summaryLines.Count -gt 0) {
        $reportLines.Add('## Summary')
        foreach ($sumLine in $summaryLines) {
            $reportLines.Add($sumLine)
        }
    }

    Set-Content -Path $FailuresFile -Value $reportLines -Encoding UTF8
    Write-Host "Failure report written to: $FailuresFile" -ForegroundColor DarkCyan
}

exit $exitCode
