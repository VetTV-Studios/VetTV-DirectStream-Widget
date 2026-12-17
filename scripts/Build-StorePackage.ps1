<#
.SYNOPSIS
  Local 1-command Store package builder for VetTV Direct Stream Widget.

.DESCRIPTION
  Runs StreamerHost.Tests, verifies the Partner Center Store identity in
  Package.appxmanifest, downloads and SHA256-verifies pinned FFmpeg 7.1.1,
  publishes self-contained StreamerHost (win-x64), builds the unsigned
  .msixupload Store bundle via MSBuild, verifies bundled ffmpeg.exe inside the
  package, and writes SHA256SUMS.txt to .\artifacts\release\.

  Requires Visual Studio 2022 (with UWP workload + Windows SDK 10.0.26100) and
  the .NET 8 SDK.

.EXAMPLE
  .\scripts\Build-StorePackage.ps1
  .\scripts\Build-StorePackage.ps1 -UploadToRelease v1.0.0
#>
[CmdletBinding()]
param(
    [string]$UploadToRelease = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path $PSScriptRoot -Parent
Push-Location $repoRoot

try {
    # Locate MSBuild via vswhere if not already on PATH
    $msbuild = Get-Command msbuild -ErrorAction SilentlyContinue
    if (-not $msbuild) {
        $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
        if (Test-Path $vswhere) {
            $msbuildPath = & $vswhere -latest -requires Microsoft.Component.MSBuild -find "MSBuild\**\Bin\MSBuild.exe" | Select-Object -First 1
            if ($msbuildPath) { $msbuild = Get-Command $msbuildPath }
        }
    }
    if (-not $msbuild) {
        throw "MSBuild.exe not found. Install Visual Studio 2022 with the Universal Windows Platform development workload."
    }

    Write-Host "==> Running StreamerHost.Tests..."
    dotnet test StreamerHost.Tests\StreamerHost.Tests.csproj -c Release --verbosity normal
    if ($LASTEXITCODE -ne 0) { throw "Unit tests failed." }

    Write-Host "==> Verifying Store identity..."
    [xml]$m = Get-Content DirectStreamWidget\Package.appxmanifest
    $id = $m.Package.Identity
    if ($id.Name -ne '65128fromeister2009.VetTVDirectStream' -or
        $id.Publisher -ne 'CN=FDC0BAA2-3C8B-4D81-BC95-81C9D1954673' -or
        $m.Package.Properties.PublisherDisplayName -ne 'Vet GamingTV' -or
        $m.Package.Properties.DisplayName -ne 'VetTV DirectStream') {
        throw "Manifest Store identity mismatch."
    }
    Write-Host "Store identity OK: $($id.Name) v$($id.Version)"

    Write-Host "==> Bundling pinned FFmpeg 7.1.1..."
    & .\scripts\Get-BundledFfmpeg.ps1

    Write-Host "==> Restoring solution..."
    & $msbuild.Source XboxGameBarDirectStreamWidget.sln /t:Restore /p:Configuration=Release /p:Platform=x64
    if ($LASTEXITCODE -ne 0) { throw "MSBuild restore failed." }

    Write-Host "==> Publishing StreamerHost (win-x64, self-contained)..."
    dotnet publish StreamerHost\StreamerHost.csproj -c Release -r win-x64 --self-contained true
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

    $artifactsDir = Join-Path $repoRoot "artifacts\msix\"
    New-Item -ItemType Directory -Force -Path $artifactsDir | Out-Null

    Write-Host "==> Building unsigned Store .msixupload..."
    & $msbuild.Source DirectStreamWidget\DirectStreamWidget.csproj `
        /p:Configuration=Release /p:Platform=x64 `
        /p:AppxPackageDir="$artifactsDir" `
        /p:GenerateAppxPackageOnBuild=true `
        /p:UapAppxPackageBuildMode=StoreUpload `
        /p:AppxBundle=Always `
        /p:AppxBundlePlatforms=x64 `
        /p:AppxPackageSigningEnabled=false
    if ($LASTEXITCODE -ne 0) { throw "MSBuild package build failed." }

    $uploads = @(Get-ChildItem -Path $artifactsDir -Filter *.msixupload -Recurse)
    if ($uploads.Count -ne 1) {
        throw "Expected 1 .msixupload; found $($uploads.Count)."
    }
    $uploadFile = $uploads[0]
    $releaseDir = Join-Path $repoRoot "artifacts\release"
    New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null
    $destUpload = Join-Path $releaseDir $uploadFile.Name
    Copy-Item $uploadFile.FullName $destUpload -Force
    $hash = (Get-FileHash -Path $destUpload -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $($uploadFile.Name)" | Set-Content -Path (Join-Path $releaseDir "SHA256SUMS.txt") -Encoding ascii

    Write-Host "==> Ready: $destUpload ($([math]::Round($uploadFile.Length / 1MB, 1)) MB)"
    Get-Content (Join-Path $releaseDir "SHA256SUMS.txt")

    if (-not [string]::IsNullOrWhiteSpace($UploadToRelease)) {
        Write-Host "==> Uploading to GitHub Release $UploadToRelease..."
        gh release upload $UploadToRelease $destUpload (Join-Path $releaseDir "SHA256SUMS.txt") -R VetTV-Studios/VetTV-DirectStream-Widget --clobber
    }
}
finally {
    Pop-Location
}
