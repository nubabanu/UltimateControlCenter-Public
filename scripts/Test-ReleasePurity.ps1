# Fail-Closed Release Purity Gate (PS 5.1 & pwsh 7 compatible)
# Guarantees zero Dev Studio bundles, endpoints, or :4177 references leak into friend/portable Release builds.
param(
    [Parameter(Mandatory = $true)][string]$PublishedDir,
    [switch]$AllowNoDll
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path $PublishedDir)) {
    throw "FAIL-CLOSED: Published directory not found: $PublishedDir"
}

$leaks = New-Object System.Collections.Generic.List[string]

$jsMarkers = @(
    'DevStudioView',
    'DevInspectorOverlay',
    'MaintainerJobsPanel',
    '/api/devops/job/',
    'ship_release_to_friends',
    '/api/dev-studio',
    '127.0.0.1:4177',
    'tab-dev-studio'
)

$wwwRootDir = Join-Path $PublishedDir 'wwwroot'
if (Test-Path $wwwRootDir) {
    foreach ($f in (Get-ChildItem -Path $wwwRootDir -Recurse -File -ErrorAction SilentlyContinue)) {
        if ($f.Name -match '(?i)DevStudio|DevInspector|MaintainerJobsPanel') {
            [void]$leaks.Add("Forbidden dev asset file: $($f.Name)")
        }
        if ($f.Extension -in @('.js', '.mjs', '.css', '.html')) {
            $text = Get-Content -Path $f.FullName -Raw -ErrorAction SilentlyContinue
            if ($null -ne $text) {
                foreach ($m in $jsMarkers) {
                    if ($text.IndexOf($m, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) {
                        [void]$leaks.Add("Forbidden dev marker '$m' found in $($f.Name)")
                    }
                }
            }
        }
    }
}

$dllPath = Join-Path $PublishedDir 'UltimateControlCenter.dll'
if (-not (Test-Path $dllPath)) {
    if (-not $AllowNoDll) {
        [void]$leaks.Add("FAIL-CLOSED: Expected UltimateControlCenter.dll not found in '$PublishedDir' (pass -AllowNoDll only for ui-src-only scans).")
    }
} else {
    $bytes = [System.IO.File]::ReadAllBytes($dllPath)
    $ascii = [System.Text.Encoding]::ASCII.GetString($bytes)
    $utf16 = [System.Text.Encoding]::Unicode.GetString($bytes)
    $dllMarkers = @(
        'DevStudioBridgeEndpoints',
        'StartMaintainerJob',
        'RunMaintainerJobCoreAsync',
        'ResolveMaintainerRepoRoot',
        '/api/dev-studio/context',
        'DevStudioRuntimeOptions',
        '127.0.0.1:4177',
        'UCC_DEV_STUDIO_TOKEN',
        '--dev-ui-url',
        '--dev-studio-url',
        'dev_edition_protected',
        'IsLoopbackDevUrl'
    )
    foreach ($m in $dllMarkers) {
        if ($ascii.IndexOf($m, [System.StringComparison]::Ordinal) -ge 0 -or $utf16.IndexOf($m, [System.StringComparison]::Ordinal) -ge 0) {
            [void]$leaks.Add("Forbidden dev symbol '$m' found in UltimateControlCenter.dll")
        }
    }
}

if ($leaks.Count -gt 0) {
    foreach ($l in $leaks) {
        Write-Error "RELEASE PURITY LEAK: $l"
    }
    exit 1
}

Write-Host "RELEASE PURITY PASS: 0 dev-edition symbols or bundles in $PublishedDir" -ForegroundColor Green
exit 0
