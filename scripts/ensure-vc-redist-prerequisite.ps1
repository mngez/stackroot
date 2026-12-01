$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $repoRoot "installer/vc-redist-prereq.ps1")
. (Join-Path $PSScriptRoot "download-file.ps1")

$prereqDir = Join-Path $repoRoot "installer/prerequisites"
$destination = Join-Path $prereqDir $VcRedistInstallerFileName

New-Item -ItemType Directory -Path $prereqDir -Force | Out-Null

function Test-CachedRedistCurrent {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path) -or (Get-Item -LiteralPath $Path).Length -le 0) {
        return $false
    }

    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($Path)
    if ($info.FileMajorPart -le 0) {
        return $false
    }

    $version = [version]::new($info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart, $info.FilePrivatePart)
    return $version -ge $MinimumVcRedistVersion
}

if (Test-CachedRedistCurrent -Path $destination) {
    Write-Host "Visual C++ Redistributable prerequisite already cached: $destination"
    return $destination
}

Write-Host "Downloading Visual C++ Redistributable prerequisite for offline install (required for PHP)..."
Write-Host $VcRedistInstallerUrl
Download-FileWithRetry -Uri $VcRedistInstallerUrl -OutFile $destination

if (-not (Test-Path -LiteralPath $destination) -or (Get-Item -LiteralPath $destination).Length -eq 0) {
    throw "Downloaded Visual C++ prerequisite is missing or empty: $destination"
}

Write-Host "Cached: $destination"
return $destination
