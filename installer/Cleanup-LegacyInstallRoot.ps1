# Removes 0.1/0.2 self-contained payload left in the install root after upgrading
# to the thin-launcher layout (root launcher + app\{version}\ payload).
# Leaving hostfxr.dll / coreclr.dll beside the new launcher breaks startup.
# Safe on shared directories (e.g. D:\Dev): never wildcard-deletes unknown folders or user files.

param(
    [Parameter(Mandatory = $true)]
    [string]$InstallDir
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    exit 0
}

$installRoot = [System.IO.Path]::GetFullPath($InstallDir).TrimEnd('\', '/')
if ([string]::IsNullOrWhiteSpace($installRoot) -or -not (Test-Path -LiteralPath $installRoot -PathType Container)) {
    exit 0
}

$pathRoot = [System.IO.Path]::GetPathRoot($installRoot)
if (-not [string]::IsNullOrWhiteSpace($pathRoot) -and
    $installRoot.Equals($pathRoot.TrimEnd('\', '/'), [StringComparison]::OrdinalIgnoreCase)) {
    exit 0
}

$protectedRoots = @(
    $env:SystemRoot,
    $env:ProgramFiles,
    ${env:ProgramFiles(x86)},
    $env:ProgramData,
    $env:USERPROFILE,
    $env:LOCALAPPDATA,
    $env:APPDATA
) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | ForEach-Object {
    [System.IO.Path]::GetFullPath($_).TrimEnd('\', '/')
}

foreach ($protected in $protectedRoots) {
    if ($installRoot.Equals($protected, [StringComparison]::OrdinalIgnoreCase)) {
        exit 0
    }
}

$leafName = [System.IO.Path]::GetFileName($installRoot)
$isDedicatedStackrootDir = $leafName.Equals('Stackroot', [StringComparison]::OrdinalIgnoreCase)

$depsJsonPath = Join-Path $installRoot 'Stackroot.deps.json'
$hasStackrootPayload = (Test-Path -LiteralPath (Join-Path $installRoot 'Stackroot.dll') -PathType Leaf) -or
                       (Test-Path -LiteralPath $depsJsonPath -PathType Leaf)
$hasDotNetHost = (Test-Path -LiteralPath (Join-Path $installRoot 'hostfxr.dll') -PathType Leaf) -or
                 (Test-Path -LiteralPath (Join-Path $installRoot 'coreclr.dll') -PathType Leaf) -or
                 (Test-Path -LiteralPath (Join-Path $installRoot 'Stackroot.runtimeconfig.json') -PathType Leaf)
$hasStackrootAnchor = (Test-Path -LiteralPath (Join-Path $installRoot 'Stackroot.exe') -PathType Leaf) -or
                      (Test-Path -LiteralPath (Join-Path $installRoot 'current.txt') -PathType Leaf) -or
                      (Test-Path -LiteralPath (Join-Path $installRoot 'app') -PathType Container)

$isLegacyInstallRoot = ($hasStackrootPayload -and $hasDotNetHost) -or
                       ($isDedicatedStackrootDir -and $hasStackrootAnchor -and ($hasStackrootPayload -or $hasDotNetHost))

if (-not $isLegacyInstallRoot) {
    exit 0
}

$keepFiles = [System.Collections.Generic.HashSet[string]]::new(
    [string[]]@('Stackroot.exe', 'current.txt', 'launcher.version', 'Uninstall.exe'),
    [StringComparer]::OrdinalIgnoreCase)

$knownLegacyFiles = [System.Collections.Generic.HashSet[string]]::new(
    [string[]]@(
        'Stackroot.dll',
        'Stackroot.pdb',
        'Stackroot.deps.json',
        'Stackroot.runtimeconfig.json',
        'hostfxr.dll',
        'hostpolicy.dll',
        'coreclr.dll',
        'clrjit.dll',
        'createdump.exe',
        'D3DCompiler_47_cor3.dll',
        'PenImc_cor3.dll',
        'PresentationNative_cor3.dll',
        'vcruntime140_cor3.dll',
        'wpfgfx_cor3.dll'
    ),
    [StringComparer]::OrdinalIgnoreCase)

if (Test-Path -LiteralPath $depsJsonPath -PathType Leaf) {
    try {
        $deps = Get-Content -LiteralPath $depsJsonPath -Raw | ConvertFrom-Json
        if ($null -ne $deps.targets) {
            foreach ($targetProp in $deps.targets.PSObject.Properties) {
                foreach ($pkgProp in $targetProp.Value.PSObject.Properties) {
                    foreach ($sectionName in @('runtime', 'native')) {
                        $section = $pkgProp.Value.$sectionName
                        if ($null -ne $section) {
                            foreach ($fileProp in $section.PSObject.Properties) {
                                $fileName = [System.IO.Path]::GetFileName($fileProp.Name)
                                if (-not [string]::IsNullOrWhiteSpace($fileName)) {
                                    [void]$knownLegacyFiles.Add($fileName)
                                }
                            }
                        }
                    }
                }
            }
        }
    } catch {
        # Best effort: fall back to explicit legacy file rules below.
    }
}

Write-Host "Legacy install root detected; cleaning legacy payload in $installRoot"

foreach ($file in Get-ChildItem -LiteralPath $installRoot -File -Force) {
    if ($keepFiles.Contains($file.Name)) {
        continue
    }

    $shouldDelete = $knownLegacyFiles.Contains($file.Name) -or
                    ($file.Name -like 'Stackroot.*.dll') -or
                    ($file.Name -like 'Stackroot.*.pdb') -or
                    ($file.Name -like 'Stackroot.*.json') -or
                    ($isDedicatedStackrootDir -and ($file.Extension -ieq '.dll' -or $file.Extension -ieq '.pdb'))

    if ($shouldDelete) {
        Remove-Item -LiteralPath $file.FullName -Force
    }
}

$satelliteCultures = [System.Collections.Generic.HashSet[string]]::new(
    [string[]]@('cs', 'de', 'es', 'fr', 'it', 'ja', 'ko', 'pl', 'pt-BR', 'ru', 'tr', 'zh-Hans', 'zh-Hant'),
    [StringComparer]::OrdinalIgnoreCase)

$dedicatedLegacyDirs = [System.Collections.Generic.HashSet[string]]::new(
    [string[]]@('assets', 'resources', 'runtimes', '.playwright'),
    [StringComparer]::OrdinalIgnoreCase)

foreach ($dir in Get-ChildItem -LiteralPath $installRoot -Directory -Force) {
    if ($satelliteCultures.Contains($dir.Name)) {
        $subDirs = @(Get-ChildItem -LiteralPath $dir.FullName -Directory -Force)
        $files = @(Get-ChildItem -LiteralPath $dir.FullName -File -Force)
        $allResourceDlls = $files.Count -gt 0 -and ($files | Where-Object { $_.Name -notlike '*.resources.dll' }).Count -eq 0
        if ($subDirs.Count -eq 0 -and $allResourceDlls) {
            Remove-Item -LiteralPath $dir.FullName -Recurse -Force
        }
        continue
    }

    if ($isDedicatedStackrootDir -and $dedicatedLegacyDirs.Contains($dir.Name)) {
        Remove-Item -LiteralPath $dir.FullName -Recurse -Force
    }
}

exit 0
