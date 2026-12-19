<#
.SYNOPSIS
  Verifies a Store build made from DirectStreamPackage.wapproj.

.DESCRIPTION
  Checks the single .msixupload and the sideload package in the *_Test folder.

  The .msixupload is SUPPOSED to contain plain IL: the Store compiles it with
  .NET Native. The sideload package is compiled locally, so that is where native
  code is checked. A passing run cannot prove the Store's own compile succeeds;
  install from a private flight to confirm that before a public release.

.EXAMPLE
  .\scripts\Test-StorePackage.ps1 -PackageDir .\artifacts\msix -ReleaseDir .\artifacts\release
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackageDir,
    # When set, receives a copy of the .msixupload plus SHA256SUMS.txt.
    [string]$ReleaseDir = ""
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression.FileSystem

[xml]$source = Get-Content (Join-Path $PSScriptRoot '..\DirectStreamPackage\Package.appxmanifest')
$expectedVersion = $source.Package.Identity.Version
$stage = Join-Path ([IO.Path]::GetTempPath()) ("verify-pkg-" + [guid]::NewGuid().ToString("N"))

function Expand-Package([string]$Path, [string]$Name) {
    $dest = Join-Path $stage $Name
    [IO.Compression.ZipFile]::ExtractToDirectory($Path, $dest)
    return $dest
}

function Expand-Bundle([string]$BundlePath, [string]$Name) {
    $dir = Expand-Package $BundlePath "$Name-bundle"
    $msix = @(Get-ChildItem $dir -Filter *.msix)
    if ($msix.Count -ne 1) { throw "Expected one .msix in $BundlePath; found $($msix.Count)." }
    return Expand-Package $msix[0].FullName $Name
}

function Test-Managed([string]$Path) {
    # True when the PE file has a CLR header (IL rather than native code).
    $b = [IO.File]::ReadAllBytes($Path)
    $opt = [BitConverter]::ToInt32($b, 0x3c) + 24
    $dirs = if ([BitConverter]::ToUInt16($b, $opt) -eq 0x20b) { 112 } else { 96 }
    return [BitConverter]::ToUInt32($b, $opt + $dirs + 14 * 8) -ne 0
}

function Test-Layout([string]$Dir, [string]$Label) {
    foreach ($f in 'DirectStreamWidget.exe', 'Microsoft.Gaming.XboxGameBar.dll',
                   'Microsoft.Gaming.XboxGameBar.winmd', 'GameBar\placeholder.txt',
                   'StreamerHost\StreamerHost.exe', 'StreamerHost\ffmpeg.exe',
                   'StreamerHost\LICENSE-ffmpeg.txt',
                   'StreamerHost\THIRD-PARTY-NOTICES.md') {
        if (-not (Test-Path (Join-Path $Dir $f))) { throw "$Label is missing $f." }
    }
    $ffmpeg = Get-Item (Join-Path $Dir 'StreamerHost\ffmpeg.exe')
    if ($ffmpeg.Length -lt 80MB) { throw "$Label has a truncated or wrong ffmpeg.exe." }

    $manifestPath = Join-Path $Dir 'AppxManifest.xml'
    [xml]$m = Get-Content $manifestPath
    $apps = @($m.Package.Applications.Application)
    if ($apps.Count -ne 1 -or $apps[0].Executable -ne 'DirectStreamWidget.exe' -or
        $apps[0].EntryPoint -ne 'DirectStreamWidget.App') {
        throw "$Label entry point is not the UWP widget (DirectStreamWidget.App)."
    }
    $host_ = $m.SelectSingleNode("//*[local-name()='Extension' and @Category='windows.fullTrustProcess']")
    if (-not $host_ -or -not (Test-Path (Join-Path $Dir $host_.Executable))) {
        throw "$Label full-trust host is missing or its path is wrong."
    }
    # Without this registration every Game Bar SDK class fails to activate.
    if (-not $m.SelectSingleNode("//*[local-name()='ActivatableClass' and @ActivatableClassId='Microsoft.Gaming.XboxGameBar.XboxGameBarWidget']")) {
        throw "$Label does not register the Xbox Game Bar SDK classes."
    }
    # Marks a packaging-project build, which the Store needs to compile the IL.
    if (-not $m.SelectSingleNode("//*[local-name()='Item' and @Name='Microsoft.Build.DesktopBridge.Tasks.dll']")) {
        throw "$Label was not built from DirectStreamPackage.wapproj."
    }
    if ($m.Package.Identity.Version -ne $expectedVersion) {
        throw "$Label is v$($m.Package.Identity.Version), but the source manifest is v$expectedVersion (stale build output?)."
    }
    Write-Host "$Label layout OK: v$expectedVersion"
}

try {
    New-Item -ItemType Directory -Force $stage | Out-Null

    $uploads = @(Get-ChildItem $PackageDir -Filter *.msixupload -Recurse)
    if ($uploads.Count -ne 1) { throw "Expected exactly one .msixupload; found $($uploads.Count)." }
    $upload = $uploads[0]
    $uploadDir = Expand-Package $upload.FullName 'upload'
    $bundle = @(Get-ChildItem $uploadDir -Filter *.msixbundle)
    if ($bundle.Count -ne 1) { throw "Expected one .msixbundle in the upload; found $($bundle.Count)." }
    $store = Expand-Bundle $bundle[0].FullName 'store'
    Test-Layout $store 'Store package'

    $test = @(Get-ChildItem $PackageDir -Filter *.msixbundle -Recurse)
    if ($test.Count -ne 1) { throw "Expected one sideload .msixbundle; found $($test.Count)." }
    $sideload = Expand-Bundle $test[0].FullName 'sideload'
    Test-Layout $sideload 'Sideload package'
    $hostHashes = @($store, $sideload | ForEach-Object { (Get-FileHash (Join-Path $_ 'StreamerHost\StreamerHost.exe')).Hash } | Select-Object -Unique)
    if ($hostHashes.Count -ne 1) { throw "The Store and sideload packages contain different StreamerHost.exe builds." }
    $native = Join-Path $sideload 'DirectStreamWidget.dll'
    if (-not (Test-Path $native) -or (Test-Managed $native)) {
        throw "The widget was not compiled with .NET Native; it would crash on launch."
    }
    Write-Host "Widget is .NET Native compiled ($([math]::Round((Get-Item $native).Length / 1MB, 1)) MB)."

    if (@(Get-ChildItem $PackageDir -Include *.pfx, *.cer -Recurse).Count -ne 0) {
        throw "Signing material must never ship in the Store artifact."
    }

    if ($ReleaseDir) {
        New-Item -ItemType Directory -Force $ReleaseDir | Out-Null
        Copy-Item $upload.FullName $ReleaseDir -Force
        $hash = (Get-FileHash $upload.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        $sums = Join-Path $ReleaseDir 'SHA256SUMS.txt'
        "$hash  $($upload.Name)" | Set-Content $sums -Encoding ascii
        Get-Content $sums
    }
    Write-Host "Verified: $($upload.Name) ($([math]::Round($upload.Length / 1MB, 1)) MB)"
}
finally {
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
}
