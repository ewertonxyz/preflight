<#
.SYNOPSIS
    Runs the test suite for one declared context instead of all of it.

.DESCRIPTION
    The whole suite is a few thousand tests in four projects, and the longest of
    the four takes six times as long as the other three put together. Work on
    the outcome cache has no reason to wait on the rule suite.

    The contexts live in tests/test-contexts.json and nowhere else. This script
    reads them, and a guard test refuses a source file or a test namespace that
    no context claims - so a new subsystem cannot be born with no context, and a
    context cannot quietly stop covering what it says it covers.

    What this is not: a replacement for the full run. The run that gates a pull
    request is scripts/verify.ps1 with no -Context, and coverage is only
    meaningful over the whole suite.

    Written for Windows PowerShell 5.1: no '&&', no ternary, no
    null-coalescing, and ASCII only. The file carries no byte-order mark, and
    5.1 reads a mark-less file in the system code page rather than as UTF-8, so
    an em dash written here reaches the reader as three wrong characters.

.PARAMETER Context
    The context to run, as tests/test-contexts.json names it. 'all' runs
    everything, which is the default.

.PARAMETER Changed
    Pick the contexts from what this working tree has changed - the uncommitted
    edits, the untracked files, and everything the current branch adds over
    'dev'. Overrides -Context.

.PARAMETER List
    Print the declared contexts and run nothing.

.PARAMETER Configuration
    Build configuration. Defaults to Release, so a narrow run and the full one
    measure the same binaries.

.PARAMETER NoBuild
    Skip the build. Only correct when the binaries are already current.

.EXAMPLE
    .\scripts\test.ps1 -List

.EXAMPLE
    .\scripts\test.ps1 -Context caching

.EXAMPLE
    .\scripts\test.ps1 -Changed
#>
[CmdletBinding()]
param(
    [string] $Context = 'all',
    [switch] $Changed,
    [switch] $List,
    [string] $Configuration = 'Release',
    [switch] $NoBuild
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $repoRoot

$manifestPath = Join-Path $repoRoot 'tests/test-contexts.json'
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json

function Get-ProjectDirectory {
    <#
        .SYNOPSIS
            The project directory a test namespace belongs to.

        .DESCRIPTION
            By longest matching prefix, so that 'Preflight.Core.Tests.Policy'
            resolves to the core test project and not to a shorter name that
            happens to also prefix it. The manifest's project map is the only
            place the pairing is written; the alternative - counting namespace
            segments - breaks on Preflight.Specs, whose namespace root is two
            segments rather than three.
    #>
    param([string] $Namespace)

    $best = ''
    $directory = ''

    foreach ($entry in $manifest.projects.PSObject.Properties) {
        if ($Namespace -eq $entry.Name -or $Namespace.StartsWith($entry.Name + '.')) {
            if ($entry.Name.Length -gt $best.Length) {
                $best = $entry.Name
                $directory = $entry.Value
            }
        }
    }

    if ($directory -eq '') {
        throw "No project in tests/test-contexts.json owns the namespace '$Namespace'."
    }

    return $directory
}

function Get-ChangedPaths {
    <#
        .SYNOPSIS
            Every repository path this working tree has touched.

        .DESCRIPTION
            Three sources, because any one of them alone misses a case somebody
            will hit: the unstaged and staged edits, the files not yet added,
            and what the branch has already committed on top of 'dev'. The last
            one is what makes a second run on the same branch pick the same
            contexts as the first.
    #>
    $paths = New-Object System.Collections.Generic.List[string]

    foreach ($line in (& git diff --name-only HEAD)) { $paths.Add($line) }
    foreach ($line in (& git ls-files --others --exclude-standard)) { $paths.Add($line) }

    $branch = (& git rev-parse --abbrev-ref HEAD).Trim()

    if ($branch -ne 'dev') {
        & git rev-parse --verify --quiet dev | Out-Null

        if ($global:LASTEXITCODE -eq 0) {
            foreach ($line in (& git diff --name-only dev...HEAD)) { $paths.Add($line) }
        }
    }

    return $paths | Where-Object { $_ -ne '' } | Sort-Object -Unique
}

function Get-ContextsForPaths {
    <#
        .SYNOPSIS
            The contexts that claim any of the given paths.

        .DESCRIPTION
            A production file is claimed through a context's source prefixes. A
            test file is claimed through its namespace, which this repository
            spells as its folders - so a change in Reporting/ selects the
            context that runs Preflight.Cli.Tests.Reporting and not every
            context that happens to run something in that project.

            A path nothing claims is printed rather than ignored. Silently
            running fewer tests than the change needed is the one failure mode
            of this whole mechanism that matters, and the honest answer to a
            path nobody declared is to say so and let somebody run everything.
    #>
    param([string[]] $Paths)

    $selected = New-Object System.Collections.Generic.List[string]
    $unclaimed = New-Object System.Collections.Generic.List[string]

    foreach ($path in $Paths) {
        $normalised = $path.Replace('\', '/')
        $claimed = $false
        $namespace = Get-NamespaceOfTestPath $normalised

        foreach ($declared in $manifest.contexts) {
            foreach ($prefix in $declared.sources) {
                if ($normalised.StartsWith($prefix)) {
                    $selected.Add($declared.name)
                    $claimed = $true
                }
            }

            if ($namespace -ne '' -and $declared.namespaces -contains $namespace) {
                $selected.Add($declared.name)
                $claimed = $true
            }
        }

        if (-not $claimed -and ($normalised.StartsWith('src/') -or $normalised.StartsWith('tests/') -or $normalised.StartsWith('samples/'))) {
            $unclaimed.Add($normalised)
        }
    }

    if ($unclaimed.Count -gt 0) {
        Write-Host ''
        Write-Host 'No context claims these changed paths:' -ForegroundColor Yellow

        foreach ($path in ($unclaimed | Sort-Object -Unique)) {
            Write-Host "  $path" -ForegroundColor Yellow
        }

        Write-Host 'Shared test helpers and build files belong to every context at once,' -ForegroundColor Yellow
        Write-Host 'so there is nothing narrow to run for them: run the full suite.' -ForegroundColor Yellow
    }

    return $selected | Sort-Object -Unique
}

function Get-NamespaceOfTestPath {
    <#
        .SYNOPSIS
            The namespace a test file declares, read off its path.

        .DESCRIPTION
            Empty for anything that is not a C# file inside a declared test
            project. The folders are the namespace segments in this repository,
            and a guard test asserts that every declared namespace has tests
            behind it - so this derivation is checked rather than assumed.
    #>
    param([string] $Path)

    if (-not $Path.EndsWith('.cs')) {
        return ''
    }

    foreach ($entry in $manifest.projects.PSObject.Properties) {
        $folder = $entry.Value + '/'

        if (-not $Path.StartsWith($folder)) {
            continue
        }

        $relative = $Path.Substring($folder.Length)
        $segments = $relative.Split('/')

        if ($segments.Length -eq 1) {
            return $entry.Name
        }

        return $entry.Name + '.' + (($segments[0..($segments.Length - 2)]) -join '.')
    }

    return ''
}

function Invoke-Project {
    <#
        .SYNOPSIS
            Runs one test project, optionally narrowed to a set of namespaces.

        .DESCRIPTION
            One invocation per project rather than one over the solution with
            the filters combined, and the reason is the zero-tests gate: a
            filter that matches nothing in a project makes that project exit 8,
            and over the solution every project a context does not name would
            do exactly that. Per project, an exit 8 means what it should - a
            declared namespace with no tests behind it.
    #>
    param(
        [string] $Directory,
        [string[]] $Namespaces
    )

    $arguments = @('test', '--project', $Directory, '--configuration', $Configuration, '--no-build')

    if ($Namespaces.Count -gt 0) {
        $arguments += '--'

        foreach ($namespace in $Namespaces) {
            $arguments += '--filter-namespace'
            $arguments += $namespace
        }
    }

    Write-Host ''

    if ($Namespaces.Count -gt 0) {
        Write-Host "=== $Directory ($($Namespaces -join ', ')) ===" -ForegroundColor Cyan
    }
    else {
        Write-Host "=== $Directory ===" -ForegroundColor Cyan
    }

    $global:LASTEXITCODE = 0

    & dotnet @arguments

    $code = $global:LASTEXITCODE

    if ($code -ne 0) {
        Write-Host ''
        Write-Host "FAILED in $Directory, exit code $code." -ForegroundColor Red

        if ($code -eq 8) {
            Write-Host 'Exit code 8 is the zero-tests gate: the filter matched nothing.' -ForegroundColor Red
        }

        exit $code
    }
}

if ($List) {
    Write-Host ''
    Write-Host 'Declared contexts:' -ForegroundColor Cyan

    foreach ($declared in $manifest.contexts) {
        $projects = New-Object System.Collections.Generic.List[string]

        foreach ($namespace in $declared.namespaces) {
            $projects.Add((Get-ProjectDirectory $namespace))
        }

        if ($declared.specs) {
            $projects.Add($manifest.projects.'Preflight.Specs')
        }

        $where = ($projects | Sort-Object -Unique) -join ', '

        if ($where -eq '') { $where = 'nothing' }

        Write-Host ''
        Write-Host ("  {0}" -f $declared.name) -ForegroundColor Green
        Write-Host ("    {0}" -f $declared.covers)
        Write-Host ("    runs: {0}" -f $where) -ForegroundColor DarkGray
    }

    Write-Host ''
    Write-Host '  all' -ForegroundColor Green
    Write-Host '    Every test in every project. What a pull request is gated on.'
    exit 0
}

$names = @()

if ($Changed) {
    $names = @(Get-ContextsForPaths (Get-ChangedPaths))

    if ($names.Count -eq 0) {
        Write-Host ''
        Write-Host 'Nothing changed that any context claims. Running nothing.' -ForegroundColor Yellow
        exit 0
    }

    Write-Host ''
    Write-Host ("Contexts picked from the working tree: {0}" -f ($names -join ', ')) -ForegroundColor Cyan
}
elseif ($Context -ne 'all') {
    $names = @($Context)
}

if (-not $NoBuild) {
    Write-Host ''
    Write-Host '=== build ===' -ForegroundColor Cyan

    $global:LASTEXITCODE = 0
    & dotnet build --configuration $Configuration

    if ($global:LASTEXITCODE -ne 0) {
        exit $global:LASTEXITCODE
    }
}

if ($names.Count -eq 0) {
    # The whole suite, as one invocation over the solution, so that the four
    # projects run in parallel the way verify.ps1 runs them.
    $global:LASTEXITCODE = 0
    Write-Host ''
    Write-Host '=== all ===' -ForegroundColor Cyan

    & dotnet test --configuration $Configuration --no-build

    if ($global:LASTEXITCODE -ne 0) {
        exit $global:LASTEXITCODE
    }

    Write-Host ''
    Write-Host 'Whole suite passed.' -ForegroundColor Green
    exit 0
}

# A namespace claimed by two of the chosen contexts is run once, and the
# projects are visited in the manifest's own order so that two runs of the same
# context read the same way.
$byProject = New-Object 'System.Collections.Specialized.OrderedDictionary'
$runSpecs = $false

foreach ($name in $names) {
    $chosen = $manifest.contexts | Where-Object { $_.name -eq $name }

    if ($null -eq $chosen) {
        $known = ($manifest.contexts | ForEach-Object { $_.name }) -join ', '
        Write-Host ''
        Write-Host "No context named '$name'. Declared: $known, all." -ForegroundColor Red
        exit 2
    }

    foreach ($namespace in $chosen.namespaces) {
        $directory = Get-ProjectDirectory $namespace

        if (-not $byProject.Contains($directory)) {
            $byProject.Add($directory, (New-Object System.Collections.Generic.List[string]))
        }

        if (-not $byProject[$directory].Contains($namespace)) {
            $byProject[$directory].Add($namespace)
        }
    }

    if ($chosen.specs) {
        $runSpecs = $true
    }
}

$specsDirectory = $manifest.projects.'Preflight.Specs'

foreach ($directory in @($byProject.Keys)) {
    if ($directory -eq $specsDirectory) {
        continue
    }

    Invoke-Project -Directory $directory -Namespaces @($byProject[$directory])
}

if ($runSpecs) {
    Invoke-Project -Directory $specsDirectory -Namespaces @()
}

Write-Host ''
Write-Host ("Passed: {0}." -f ($names -join ', ')) -ForegroundColor Green
