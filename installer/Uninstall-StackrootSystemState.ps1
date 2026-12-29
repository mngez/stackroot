$ErrorActionPreference = 'SilentlyContinue'

$serviceName = 'StackrootDnsHelper'
$programDataDir = Join-Path $env:ProgramData 'Stackroot'

function Get-StackrootNrptRules {
    @(Get-DnsClientNrptRule -ErrorAction SilentlyContinue | Where-Object {
        $_.DisplayName -eq 'Stackroot .test DNS' -or $_.DisplayName -like 'Stackroot DNS*'
    })
}

$rules = Get-StackrootNrptRules
$service = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
$hasProgramData = Test-Path -LiteralPath $programDataDir

if ($rules.Count -eq 0 -and $null -eq $service -and -not $hasProgramData) {
    exit 0
}

$cleanupBlock = @"
Get-DnsClientNrptRule -ErrorAction SilentlyContinue |
    Where-Object { `$_.DisplayName -eq 'Stackroot .test DNS' -or `$_.DisplayName -like 'Stackroot DNS*' } |
    Remove-DnsClientNrptRule -Force -ErrorAction SilentlyContinue
`$svc = Get-Service -Name '$serviceName' -ErrorAction SilentlyContinue
if (`$null -ne `$svc) {
    Stop-Service -Name '$serviceName' -Force -ErrorAction SilentlyContinue
    for (`$i = 0; `$i -lt 10; `$i++) {
        `$s = Get-Service -Name '$serviceName' -ErrorAction SilentlyContinue
        if (`$null -eq `$s -or `$s.Status -eq 'Stopped') { break }
        Start-Sleep -Milliseconds 300
    }
    & "`$env:SystemRoot\System32\sc.exe" delete '$serviceName' | Out-Null
}
if (Test-Path -LiteralPath '$programDataDir') {
    Remove-Item -LiteralPath '$programDataDir' -Recurse -Force -ErrorAction SilentlyContinue
}
Clear-DnsClientCache -ErrorAction SilentlyContinue
"@

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)

if ($isAdmin) {
    Invoke-Expression $cleanupBlock
} else {
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($cleanupBlock))
    $psExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    if (-not (Test-Path -LiteralPath $psExe)) {
        $psExe = 'powershell.exe'
    }

    $proc = Start-Process -FilePath $psExe -Verb RunAs -WindowStyle Hidden -PassThru -ArgumentList @(
        '-NoProfile',
        '-ExecutionPolicy', 'Bypass',
        '-EncodedCommand', $encoded
    )
    if ($null -eq $proc) {
        # User declined UAC or elevation failed.
        exit 1
    }

    $proc.WaitForExit(30000) | Out-Null
}

$remainingRules = Get-StackrootNrptRules
$remainingSvc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($remainingRules.Count -gt 0 -or ($null -ne $remainingSvc -and $remainingSvc.Status -ne 'Stopped')) {
    exit 2
}

exit 0
