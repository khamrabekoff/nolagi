#Requires -Version 5.1
# Настоящая смена DNS на одноразовой Windows через мост: выбор адаптера, запись в журнал, переименование, возврат.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Только для одноразовой Windows в GitHub Actions.' }
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$payload = Join-Path $repo 'app\obj\payload'
foreach ($f in Get-ChildItem "$payload\engine" -Filter *.ps1) { . $f.FullName }
function Invoke-Bridge([string]$Cmd, [string[]]$Ids) {
    $file = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N') + '.json')
    [IO.File]::WriteAllText($file, (ConvertTo-Json -InputObject @($Ids) -Compress))
    $lines = @(Invoke-PckitNative { & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$payload\app\bridge.ps1" -Cmd $Cmd -IdsFile $file })
    $last = @($lines | Where-Object { $_ -like '{*' } | ForEach-Object { ConvertFrom-Json $_ })[-1]
    Write-Host ("{0}: {1}" -f $Cmd, ($last | ConvertTo-Json -Depth 5 -Compress))
    return $last
}
# у части виртуальных адаптеров раннера нет IPv4: для них строка пустая
function Get-Dns([int]$Index) { @(Get-DnsClientServerAddress -InterfaceIndex $Index -AddressFamily IPv4 -ErrorAction SilentlyContinue).ServerAddresses -join ',' }

$route = Get-NetRoute -DestinationPrefix '0.0.0.0/0' | Sort-Object RouteMetric | Select-Object -First 1
$nic = Get-NetAdapter -InterfaceIndex $route.InterfaceIndex
$id = ([guid]$nic.InterfaceGuid).ToString('D')
$original = Get-Dns $nic.InterfaceIndex
$others = @(Get-NetAdapter | Where-Object InterfaceIndex -ne $nic.InterfaceIndex)
$othersBefore = @($others | ForEach-Object { Get-Dns $_.InterfaceIndex }) -join '|'
$name = $nic.Name
try {
    $row = @((Invoke-Bridge 'dns-adapters' @()).items | Where-Object id -eq $id)[0]
    if (-not $row.ready -or $row.undoable) { throw 'Рабочий адаптер должен быть в списке без кнопки возврата' }
    $bad = Invoke-Bridge 'dns-set' @($id, 'cloudflare', 'static:10.9.9.9')
    if ($bad.t -ne 'error' -or (Get-Dns $nic.InterfaceIndex) -ne $original) { throw 'Адреса изменились с момента показа — менять нельзя' }
    $bad = Invoke-Bridge 'dns-set' @('cloudflare')
    if ($bad.t -ne 'error' -or (Get-Dns $nic.InterfaceIndex) -ne $original) { throw 'Без выбора адаптера менять нельзя' }

    $set = Invoke-Bridge 'dns-set' @($id, 'cloudflare', (Get-PckitDnsAdapter $id).Snapshot, 'doh')
    if ($set.t -ne 'result' -or $set.failed -or (Get-Dns $nic.InterfaceIndex) -ne '1.1.1.1,1.0.0.1') { throw 'DNS не изменился' }
    if ((@($others | ForEach-Object { Get-Dns $_.InterfaceIndex }) -join '|') -ne $othersBefore) { throw 'Изменён чужой адаптер' }
    if (-not @((Invoke-Bridge 'dns-adapters' @()).items | Where-Object id -eq $id)[0].undoable) { throw 'Нет возврата прежнего DNS' }

    # переименованный адаптер находится по GUID
    Rename-NetAdapter -Name $name -NewName 'Nolagi test'
    $back = Invoke-Bridge 'undo' @('dns.' + $id)
    if ($back.t -ne 'result' -or $back.failed -or $back.conflicts -or $back.undoCount) { throw 'Возврат не завершён' }
    Clear-DnsClientCache
    if ((Get-Dns $nic.InterfaceIndex) -ne $original) { throw "Было $original, стало $(Get-Dns $nic.InterfaceIndex)" }
} finally {
    if (Get-NetAdapter -Name 'Nolagi test' -ErrorAction SilentlyContinue) { Rename-NetAdapter -Name 'Nolagi test' -NewName $name }
    if ((Get-Dns $nic.InterfaceIndex) -ne $original) { Set-DnsClientServerAddress -InterfaceIndex $nic.InterfaceIndex -ResetServerAddresses }
}
Write-Host 'PASS  DNS: выбор адаптера, запись, возврат после переименования'
