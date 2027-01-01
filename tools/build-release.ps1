#requires -Version 5.1
<#
.SYNOPSIS
    Build the self-contained release zip (Windows x64) and a checksum manifest.

.DESCRIPTION
    Outputs to <repo>\dist:
      OpenNvrViewer-<Version>-win-x64.zip       (self-contained app: .NET 8 + LibVLC included)
      OpenNvrViewer-<Version>-source.zip        (source tree without bin/obj/.git)
      SHA256SUMS                                (SHA-256 checksums of the zips)

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\build-release.ps1 -Version 1.4.15
#>
[CmdletBinding()]
param(
    [string]$Version = '1.4.15',
    [string]$Runtime = 'win-x64',
    [string]$Dotnet = 'dotnet',
    [switch]$SkipSourceZip
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'dist'
$name = "OpenNvrViewer-$Version-$Runtime"
$pub = Join-Path $dist $name
$zip = Join-Path $dist "$name.zip"

if (-not (Test-Path $dist)) { New-Item -ItemType Directory -Path $dist | Out-Null }
if (Test-Path $pub) { Remove-Item -Recurse -Force $pub }

$proj = Join-Path $root 'src\OpenNvrViewer.App\OpenNvrViewer.App.csproj'
Write-Host ">> dotnet publish ($Runtime, self-contained)"
& $Dotnet publish $proj -c Release -r $Runtime --self-contained true `
    "-p:Version=$Version" -p:DebugType=none -p:DebugSymbols=false -o $pub
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

foreach ($doc in @('LICENSE', 'THIRD-PARTY-NOTICES.md', 'PRIVACY.md', 'SECURITY.md', 'README.md', 'README.en.md')) {
    $src = Join-Path $root $doc
    if (Test-Path $src) { Copy-Item $src (Join-Path $pub $doc) -Force }
}
Get-ChildItem $pub -Recurse -File -Include *.pdb | Remove-Item -Force -ErrorAction SilentlyContinue

# VideoLAN.LibVLC.Windows ships all three architectures; keep only the target one and drop import libraries.
$ridArch = $Runtime -replace '^win-', ''
$libvlc = Join-Path $pub 'libvlc'
if (Test-Path $libvlc) {
    Get-ChildItem $libvlc -Directory | Where-Object { $_.Name -ne "win-$ridArch" } |
        Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
    Get-ChildItem $libvlc -Recurse -File -Include *.lib, *.exp, *.pdb |
        Remove-Item -Force -ErrorAction SilentlyContinue
}

# Tesseract.NET ships x86 and x64 native libraries plus a 15 MB "best" model folder that this app
# does not use. Keep only the x64 natives and the single bundled fast English model.
$x86Native = Join-Path $pub 'x86'
if (Test-Path $x86Native) { Remove-Item -Recurse -Force $x86Native }
$tessdata = Join-Path $pub 'tessdata'
if (Test-Path $tessdata) {
    Get-ChildItem $tessdata -File | Where-Object { $_.Name -ne 'eng.traineddata' } |
        Remove-Item -Force -ErrorAction SilentlyContinue
}
foreach ($needed in @('tessdata\eng.traineddata', 'x64\tesseract50.dll', 'x64\leptonica-1.82.0.dll')) {
    if (-not (Test-Path (Join-Path $pub $needed))) { throw "publish output is missing required file: $needed" }
}

function New-Zip([string]$ZipPath, [string]$SourceDir, [string]$TarDir) {
    if (Test-Path $ZipPath) { Remove-Item -Force $ZipPath }
    $tar = Get-Command tar.exe -ErrorAction SilentlyContinue
    if ($tar) {
        & $tar.Source -a -c -f $ZipPath -C $TarDir .
        if ($LASTEXITCODE -ne 0) { throw "tar.exe failed creating $ZipPath" }
    } else {
        Compress-Archive -Path (Join-Path $SourceDir '*') -DestinationPath $ZipPath -CompressionLevel Optimal
    }
}

Write-Host ">> packing $name.zip"
New-Zip $zip $pub $pub

$sums = New-Object System.Collections.Generic.List[string]
$sums.Add(((Get-FileHash $zip -Algorithm SHA256).Hash + '  ' + (Split-Path $zip -Leaf)))

if (-not $SkipSourceZip) {
    $srcZip = Join-Path $dist "OpenNvrViewer-$Version-source.zip"
    $staging = Join-Path $dist '_src_stage'
    if (Test-Path $staging) { Remove-Item -Recurse -Force $staging }
    $stageRoot = Join-Path $staging 'open-nvr-viewer'
    New-Item -ItemType Directory -Force -Path $stageRoot | Out-Null
    $hasRobocopy = Get-Command robocopy.exe -ErrorAction SilentlyContinue
    foreach ($item in Get-ChildItem $root -Force) {
        if ($item.Name -in @('dist', '.git', '.vs')) { continue }
        $dest = Join-Path $stageRoot $item.Name
        if ($item.PSIsContainer -and $hasRobocopy) {
            # robocopy handles long paths and lets us skip build output folders at copy time.
            & robocopy.exe $item.FullName $dest /E /XD bin obj /NFL /NDL /NJH /NJS /NP | Out-Null
        } else {
            Copy-Item $item.FullName $dest -Recurse -Force
        }
    }
    Get-ChildItem $stageRoot -Recurse -Directory -Force |
        Where-Object { $_.Name -in @('bin', 'obj') } |
        Sort-Object { $_.FullName.Length } -Descending |
        ForEach-Object { Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction SilentlyContinue }

    Write-Host ">> packing $(Split-Path $srcZip -Leaf)"
    if (Get-Command tar.exe -ErrorAction SilentlyContinue) {
        if (Test-Path $srcZip) { Remove-Item -Force $srcZip }
        & tar.exe -a -c -f $srcZip -C $staging 'open-nvr-viewer'
        if ($LASTEXITCODE -ne 0) { throw "tar.exe failed creating $srcZip" }
    } else {
        Compress-Archive -Path $stageRoot -DestinationPath $srcZip -CompressionLevel Optimal
    }
    Remove-Item -Recurse -Force $staging -ErrorAction SilentlyContinue
    $sums.Add(((Get-FileHash $srcZip -Algorithm SHA256).Hash + '  ' + (Split-Path $srcZip -Leaf)))
}

$sumsPath = Join-Path $dist 'SHA256SUMS'
Set-Content -LiteralPath $sumsPath -Value $sums -Encoding ASCII

$zipItem = Get-Item $zip
Write-Host ("Built {0} ({1:N1} MB)" -f $zipItem.FullName, ($zipItem.Length / 1MB))
Write-Host "SHA256SUMS:"
$sums | ForEach-Object { Write-Host "  $_" }
