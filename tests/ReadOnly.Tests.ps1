#Requires -Version 5.1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
. "$root\engine\Actions.ps1"
. "$root\engine\Health.ps1"
$failures = @()
function Check($label, [scriptblock]$test) {
    try { if (& $test) { return } } catch { Write-Host $_ }
    Write-Host "FAIL $label"; $script:failures += $label
}
function Get-PSDrive { throw 'offline' }
function Get-CimInstance { throw 'offline' }
function Get-PhysicalDisk { throw 'offline' }
Check 'нет выдуманных 100% при ошибке' { $null -eq (Get-PckitMachineSummary).DiskFreePercent }
Check 'нет данных' { (Get-PckitDiskHealthFindings $null).Outcome -eq 'unknown' }
Check 'ошибка чтения' { (Get-PckitDiskHealthFindings (Get-PckitDiskHealthData)).Outcome -eq 'error' }
Check 'нет статуса' { (Get-PckitDiskHealthFindings ([pscustomobject]@{Disks=@([pscustomobject]@{ Health='Unknown' })})).Outcome -eq 'unknown' }
Check 'экономия' { (Get-PckitPlanFinding 'a1841308-3541-4fab-bc81-f71556f20b4a').Outcome -eq 'issue' }
Check 'свой план' { (Get-PckitPlanFinding 'custom').Outcome -eq 'unknown' }
Check 'высокая производительность' { (Get-PckitPlanFinding $script:PckitPerformancePowerPlans[1]).Outcome -eq 'ok' }
$bridge = Get-Content "$root\app\bridge.ps1" -Raw -Encoding UTF8
$scan = $bridge.Split([string[]]@("'scan' {"),0)[1].Split([string[]]@("'state' {"),0)[0]
Check 'проверка не меняет Windows или Dota' { $scan -and $scan -notmatch 'Repair-PckitBalloonTips|Remove-PckitDotaFpsCounter' -and $bridge -match 'Remove-PckitDotaFpsCounter -CheckOnly' -and $bridge -match 'Repair-PckitBalloonTips -CheckOnly' }
$core = Get-Content "$root\app\src\Core.cs" -Raw -Encoding UTF8
Check 'ожидание ограничено и до первой строки' { $core -match 'WaitForExit\(timeout' -and $core -notmatch 'p.StandardOutput.ReadLine\(' }
Check 'зависшая запись требует решения' { $core -match 'ConfirmStop' }
if ($failures.Count) { throw ($failures -join ', ') }
