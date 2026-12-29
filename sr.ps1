param(
    [Parameter(Position = 0)]
    [string]$Cmd = "dev",
    [Parameter(Position = 1, ValueFromRemainingArguments = $true)]
    [string[]]$Rest
)

$ErrorActionPreference = "Stop"
$r = $PSScriptRoot

switch -Regex ($Cmd.ToLower()) {
    "^(dev|run)$" {
        & "$r/scripts/ensure-pie.ps1" -RepoRoot $r | Out-Null
        & "$r/scripts/publish-dns-helper.ps1" -Configuration Debug
        $devBin = Join-Path $r "src/Stackroot.App/bin/Debug/net8.0-windows"
        $runningDev = Get-Process -Name Stackroot -ErrorAction SilentlyContinue |
            Where-Object { $_.Path -and $_.Path.StartsWith($devBin, [StringComparison]::OrdinalIgnoreCase) }
        if ($runningDev) {
            Write-Warning "Stackroot dev build is already running (PID $($runningDev.Id -join ', ')). Close it first or rebuild may fail."
        }

        dotnet run --project "$r/src/Stackroot.App/Stackroot.App.csproj"
        exit $LASTEXITCODE
    }
    "^(pack|release)$" {
        & "$r/scripts/pack-release.ps1"
        exit $LASTEXITCODE
    }
    "^(build|compile|sb)$" {
        & "$r/scripts/build.ps1" @Rest
        exit $LASTEXITCODE
    }
    "^stop-workers$" {
        & "$r/scripts/stop-build-workers.ps1"
        exit $LASTEXITCODE
    }
    "^push$" {
        $Arg = if ($Rest -and $Rest.Count -ge 1) { $Rest[0] } else { $null }
        $Flag = if ($Rest -and $Rest.Count -ge 2) { $Rest[1] } else { $null }
        if ([string]::IsNullOrWhiteSpace($Arg)) {
            Write-Host "Usage: ./sr push {version} [+]"
            Write-Host "Example: ./sr push 0.2.6      # csproj must already match"
            Write-Host "         ./sr push 0.2.6 +    # update csproj, commit, then push"
            exit 1
        }

        $bump = ($Flag -eq '+') -or ($Arg.TrimEnd() -match '\+$')
        $version = $Arg.Trim().TrimEnd('+').Trim()
        & "$r/scripts/push-release.ps1" -Version $version -BumpVersion:$bump
        exit $LASTEXITCODE
    }
    "^changelog$" {
        & "$r/scripts/merge-release-notes.ps1"
        exit $LASTEXITCODE
    }
    default {
        Write-Host "Usage: ./sr dev|build|pack|push {version} [+]|changelog|stop-workers"
        exit 1
    }
}
