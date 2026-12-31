# Removes DXVK 3.2 (d3d11.dll, dxgi.dll, dxvk.conf, and runtime *.dxvk-cache / *.log) recorded in dxvk-installs.json,
# AND prunes the removed entry from dxvk-installs.json so the Ultimate Control Center UI updates immediately.
#   .\Remove-Dxvk.ps1 -WhatIf           preview removal for all DXVK installs
#   .\Remove-Dxvk.ps1 -Game "Tropico 6" remove from one game
#   .\Remove-Dxvk.ps1                   remove from all games in dxvk-installs.json
param([string]$Game = '', [switch]$WhatIf)
$ErrorActionPreference = 'Stop'
$gt = Split-Path -Parent $MyInvocation.MyCommand.Path
$logPath = Join-Path $gt 'dxvk-installs.json'
if (-not (Test-Path -LiteralPath $logPath)) { Write-Host "No dxvk-installs.json found."; exit 0 }
$lines = @(Get-Content -LiteralPath $logPath | Where-Object { $_.Trim() -ne '' })
$kept = New-Object System.Collections.Generic.List[string]
$pruned = 0
$removedFiles = 0

foreach ($ln in $lines) {
    $rec = $ln | ConvertFrom-Json
    if ($Game -and $rec.game -notlike "*$Game*") {
        $kept.Add($ln)
        continue
    }
    Write-Host "=== $($rec.game) [$($rec.exe_dir)] ==="
    $stillPresent = $false
    foreach ($f in $rec.files_added) {
        if (Test-Path -LiteralPath $f -PathType Leaf) {
            $leaf = Split-Path -Leaf $f
            if ($leaf -ieq 'd3d11.dll' -and $rec.d3d11_sha256 -and (Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash.ToLowerInvariant() -ne $rec.d3d11_sha256) {
                Write-Warning "Skipping $f (SHA256 changed since install)"
                $stillPresent = $true
                continue
            }
            if ($leaf -ieq 'dxgi.dll' -and $rec.dxgi_sha256 -and (Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash.ToLowerInvariant() -ne $rec.dxgi_sha256) {
                Write-Warning "Skipping $f (SHA256 changed since install)"
                $stillPresent = $true
                continue
            }
            if ($WhatIf) {
                Write-Host "  WhatIf: remove $f"
                $stillPresent = $true
            } else {
                Remove-Item -LiteralPath $f -Force
                Write-Host "  Removed $f"
                $removedFiles++
            }
        }
    }
    # Clean leftover runtime DXVK cache/log files in exe_dir
    if ($rec.exe_dir -and (Test-Path -LiteralPath $rec.exe_dir)) {
        Get-ChildItem -LiteralPath $rec.exe_dir -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -like '*.dxvk-cache' -or $_.Name -like '*_d3d11.log' -or $_.Name -like '*_dxgi.log' } |
            ForEach-Object {
                if ($WhatIf) { Write-Host "  WhatIf: remove $($_.FullName)" }
                else { Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue; $removedFiles++ }
            }
    }

    if ($stillPresent) {
        $kept.Add($ln)
    } else {
        Write-Host "  Pruned $($rec.game) from dxvk-installs.json" -ForegroundColor Green
        $pruned++
    }
}

if (-not $WhatIf -and $pruned -gt 0) {
    [System.IO.File]::WriteAllLines($logPath, $kept, (New-Object System.Text.UTF8Encoding($false)))
}
Write-Host "DXVK removal complete: removedFiles=$removedFiles, prunedRecords=$pruned." -ForegroundColor Green
