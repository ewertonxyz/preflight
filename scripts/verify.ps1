<#
.SYNOPSIS
    Runs the whole local check: format, build, test, coverage.

.DESCRIPTION
    One command, so there is nothing to remember and nothing to chain by hand.

    This exists because chaining the steps at the prompt is a trap in Windows
    PowerShell 5.1: `&&` is a PowerShell 7 operator and 5.1 rejects it outright
    with "The token '&&' is not a valid statement separator in this version".
    Separating with `;` is worse than useless here, because it runs every step
    regardless of whether the previous one failed, and the final summary then
    hides the failure that mattered.

    Every step below stops the run on failure, and the exit code is non-zero so
    the result is usable from another script.

    Written for Windows PowerShell 5.1: no `&&`, no ternary, no null-coalescing,
    and ASCII only. The file carries no byte-order mark, and 5.1 reads a
    mark-less file in the system code page rather than as UTF-8, so an em dash
    written here reaches the reader as three wrong characters.

.PARAMETER Configuration
    Build configuration. Defaults to Release.

.PARAMETER SkipCoverage
    Skip the coverage step. Useful in a tight edit-run loop, where instrumenting
    every assembly costs more than the number is worth.

.PARAMETER Context
    Run only one declared test context, as tests/test-contexts.json names it,
    instead of the whole suite. Restore, format and build are unaffected: those
    are whole-solution checks and narrowing them would mean a green run over a
    file that does not compile.

    Coverage is skipped whenever this is given anything but 'all', and the
    script says so. A percentage measured over part of a suite is not a smaller
    truth, it is a different number that looks like the one people quote - and
    this repository has already been bitten once by a coverage step that
    reported success having measured less than it appeared to.

    This is the tight loop, never the gate. A pull request is gated on this
    script with no -Context.

.EXAMPLE
    .\scripts\verify.ps1

.EXAMPLE
    .\scripts\verify.ps1 -SkipCoverage

.EXAMPLE
    .\scripts\verify.ps1 -Context caching
#>
[CmdletBinding()]
param(
    [string] $Configuration = 'Release',
    [switch] $SkipCoverage,
    [string] $Context = 'all'
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $repoRoot

$step = 0

function Invoke-Step {
    param(
        [string] $Name,
        [scriptblock] $Action
    )

    $script:step++
    Write-Host ''
    Write-Host "=== $script:step. $Name ===" -ForegroundColor Cyan

    # Cleared before the step, so that what is read after it belongs to this
    # step and not to the one before. $LASTEXITCODE is only ever written by a
    # native command or by a script that calls exit; a step doing neither used
    # to inherit whatever was left there, which is wrong in both directions - a
    # stale 0 reports a step that never ran as passed, and a stale non-zero
    # blames a step that did nothing wrong. A step that is pure PowerShell needs
    # no code of its own: ErrorActionPreference is Stop, so its failures arrive
    # as terminating errors and end the run before this line.
    #
    # Through $global: on both sides, and that is the part worth reading twice.
    # A bare '$LASTEXITCODE = 0' inside a function creates a local of that name,
    # and the read below then finds the local zero rather than the code the
    # native command wrote into the global scope - which does not weaken this
    # gate, it disables it. Confirmed by running both forms over a command that
    # exits 7: the scoped form catches it, the bare form calls the step passed.
    $global:LASTEXITCODE = 0

    & $Action

    $code = $global:LASTEXITCODE

    if ($code -ne 0) {
        Write-Host ''
        Write-Host "FAILED at step $script:step ($Name), exit code $code." -ForegroundColor Red
        exit $code
    }
}

Invoke-Step 'restore' { dotnet restore }

Invoke-Step 'format' {
    # .editorconfig is enforced at build time through EnforceCodeStyleInBuild, but
    # whitespace and using-ordering are not compiler diagnostics. This closes that
    # gap so style never becomes a code review topic.
    dotnet format --verify-no-changes --no-restore
}

Invoke-Step 'build' {
    # TreatWarningsAsErrors is set in Directory.Build.props; there is no separate
    # warning gate here.
    dotnet build --configuration $Configuration --no-restore
}

if ($Context -eq 'all') {
    Invoke-Step 'test' {
        # The runner is Microsoft.Testing.Platform, selected in global.json. A test
        # project containing zero tests fails with exit code 8, deliberately.
        dotnet test --configuration $Configuration --no-build
    }
}
else {
    Invoke-Step "test ($Context)" {
        # The context runner knows which projects and namespaces the context
        # names; it is given -NoBuild because the step above already built, and
        # building twice in one verification is how a run starts measuring a
        # binary nobody checked.
        & (Join-Path $PSScriptRoot 'test.ps1') -Context $Context -Configuration $Configuration -NoBuild
    }
}

if ($Context -ne 'all') {
    Write-Host ''
    Write-Host "Coverage skipped: a percentage over one context is not the number people quote." -ForegroundColor Yellow
    Write-Host 'Run this script with no -Context for the gate.' -ForegroundColor Yellow
}
elseif ($SkipCoverage) {
    Write-Host ''
    Write-Host 'Coverage skipped (-SkipCoverage).' -ForegroundColor Yellow
}
else {
    Invoke-Step 'coverage' { & (Join-Path $PSScriptRoot 'coverage.ps1') -Configuration $Configuration }
}

Write-Host ''
Write-Host 'All checks passed.' -ForegroundColor Green
