#requires -Version 7.0
# Run only from a reviewed Standard Edition source checkout.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
$Destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
Set-Location -LiteralPath $PSScriptRoot
if (Test-Path -LiteralPath $Destination) { throw 'Choose a new, empty build destination.' }
[void][IO.Directory]::CreateDirectory($Destination)
$env:CI = 'true'
$env:UCC_DEV_EDITION = '0'
$publish = Join-Path $Destination 'app'
$verified = Join-Path $Destination 'extracted'
$version = ([xml](Get-Content 'src/UltimateControlCenter.csproj' -Raw)).Project.PropertyGroup.Version | Where-Object { $_ }
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid release version.' }
function Invoke-UccTool([string]$Command, [string[]]$Arguments) {
    & $Command @Arguments
    if ($LASTEXITCODE) { throw "$Command failed with exit code $LASTEXITCODE." }
}
foreach ($project in 'ui-src','cloud-relay') {
    Invoke-UccTool 'npm.cmd' @('--prefix',$project,'ci','--no-fund','--no-audit')
}
Invoke-UccTool 'npm.cmd' @('--prefix','ui-src','run','lint')
Invoke-UccTool 'npm.cmd' @('--prefix','ui-src','run','build')
Invoke-UccTool 'npm.cmd' @('--prefix','cloud-relay','test')
Invoke-UccTool 'dotnet' @('test','--project','tests/UltimateControlCenter.Tests','-c','Release','--filter-not-method','*LiveHardware_*')
Invoke-UccTool 'dotnet' @('publish','src/UltimateControlCenter.csproj','-c','Release','-r','win-x64','--self-contained','true','-p:DebugType=none','-p:DebugSymbols=false','-o',$publish)
Invoke-UccTool 'pwsh' @('-NoProfile','-File','scripts/Test-ReleasePurity.ps1','-PublishedDir',$publish)
$exe = Join-Path $publish 'UltimateControlCenter.exe'
$meta = (Get-Item -LiteralPath $exe).VersionInfo
if ($meta.ProductName -ne 'Ultimate Control Center' -or $meta.FileVersion -ne "$version.0" -or $meta.ProductVersion -cne $version -or
    (Get-Content "$publish/wwwroot/ucc-edition.txt" -Raw).Trim() -ne 'Standard') { throw 'Edition or version mismatch.' }
$bad = Get-ChildItem -LiteralPath $publish -Recurse -File | Where-Object {
    $_.Name -match '\.(dpapi|pdb|log|sqlite|db)$|(^pc-profile|^user-customization|^bundled-friend-onboarding|^self-updater-config)\.json|^\.env' -or
    $_.FullName -match '[\\/]WebView2Data[^\\/]*[\\/]'
}
if ($bad) { throw 'Unexpected runtime data in the release.' }
Copy-Item -LiteralPath 'LICENSE' -Destination $publish
$dump = Join-Path $publish 'createdump.exe'
if (Test-Path -LiteralPath $dump) { Remove-Item -LiteralPath $dump }
$zipName = "UltimateControlCenter-v$version-Clean-Friend-Portable.zip"
$zip = Join-Path $Destination $zipName
[IO.Compression.ZipFile]::CreateFromDirectory($publish, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
[IO.Compression.ZipFile]::ExtractToDirectory($zip,$verified)
$exeHash = (Get-FileHash $exe).Hash.ToLowerInvariant()
if ((Get-FileHash "$verified/UltimateControlCenter.exe").Hash -ne $exeHash) { throw 'Archive integrity failure.' }
$zipHash = (Get-FileHash $zip).Hash.ToLowerInvariant()
@("$zipHash  $zipName", "$exeHash  UltimateControlCenter.exe") | Set-Content "$Destination/SHA256SUMS.txt" -Encoding ascii
$env:UCC_E2E_EXE_PATH = Join-Path $verified 'UltimateControlCenter.exe'
Invoke-UccTool 'npm.cmd' @('--prefix','ui-src','run','test:e2e')
Write-Host "Verified Standard Edition v$version · $zipHash"
