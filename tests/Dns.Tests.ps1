#Requires -Version 5.1
# Сетевых и системных вызовов нет. Подменены и старый, и новый способ записи.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $root 'engine\Tools.ps1')
$script:bad = @()
function Check($Title, [scriptblock]$Test) {
    try { if (& $Test) { return } } catch { Write-Host $_.Exception.Message }
    Write-Host "FAIL $Title"; $script:bad += $Title
}
$first = '11000000-0000-0000-0000-000000000001'
$second = '22000000-0000-0000-0000-000000000002'
$script:adapters = @(
    [pscustomobject]@{ Name='Дом'; InterfaceGuid=$first; InterfaceIndex=5; Status='Up' },
    [pscustomobject]@{ Name='Офис'; InterfaceGuid=$second; InterfaceIndex=7; Status='Up' }
)
$script:active = @{ 5='10.0.0.1'; 7='192.168.1.1,192.168.1.2' }
$script:mode = 'normal'; $script:changes = @(); $script:dohWrites = @{}
$script:events = @(); $journal = [pscustomobject]@{ commands = [Collections.ArrayList]::new() }
function Get-NetAdapter { $script:adapters }
function Get-NetIPConfiguration {
    foreach ($a in $script:adapters) {
        [pscustomobject]@{ IPv4DefaultGateway=1; NetAdapter=$a; InterfaceIndex=$a.InterfaceIndex; InterfaceAlias=$a.Name }
    }
}
function Get-ItemProperty($LiteralPath, $Name) {
    if ($script:mode -eq 'registry') { throw 'Нет доступа' }
    $index = if ($LiteralPath -like "*$first*") {5} else {7}
    $manual = if ($index -eq 5) { '' } else { $script:active[$index] }
    if ($script:mode -eq 'stale') { $manual = '172.18.1.1' }
    [pscustomobject]@{ NameServer=$manual; DhcpNameServer=$script:active[$index] }
}
function Get-DnsClientServerAddress($InterfaceIndex, $AddressFamily) {
    if ($script:mode -eq 'cim') { throw 'Адреса не читаются' }
    $ips = @($script:active[[int]$InterfaceIndex] -split ',')
    if ($script:mode -eq 'empty') { $ips = @() }
    [pscustomobject]@{ InterfaceIndex=$InterfaceIndex; AddressFamily='IPv4'; ServerAddresses=$ips }
}
function Get-DnsClientDohServerAddress($ServerAddress) {
    if ($script:mode -eq 'doh' -and $ServerAddress -eq '1.0.0.1') { throw 'Нет данных по второму серверу' }
    [pscustomobject]@{ AutoUpgrade=[bool]$script:dohWrites[$ServerAddress]; AllowFallbackToUdp=[bool]$script:dohWrites[$ServerAddress] }
}
function Set-DnsClientServerAddress($InputObject, $ServerAddresses, $InterfaceIndex, [switch]$ResetServerAddresses) {
    $script:events += 'write'
    $index = if ($InputObject) { [int]$InputObject.InterfaceIndex } else { [int]$InterfaceIndex }
    $script:changes += $index
    if ($script:mode -ne 'ignore') { $script:active[$index] = ($ServerAddresses -join ',') }
}
function Set-DnsClientDohServerAddress($ServerAddress,$AutoUpgrade,$AllowFallbackToUdp) {
    $script:events += 'write'; $script:dohWrites[$ServerAddress] = $AutoUpgrade
}
function Resolve-DnsName { throw 'Здесь DNS-запрос недопустим' }
function Invoke-PckitNative { throw 'Внешние утилиты недопустимы' }
function Add-PckitCommandTracked { $script:events += 'old' }
function Add-PckitJournalEntry($Journal,$Kind,$Entry) {
    if ($script:mode -eq 'journal') { throw 'Нет места' }
    [void]$Journal.commands.Add($Entry); $script:events += 'saved'
}
function Save-PckitJournal { $script:events += 'verified' }
$script:PckitOperationId = [guid]::NewGuid().ToString('N')
$expected = 'static:192.168.1.1,192.168.1.2'
function Invoke-Example([string]$Id, [string]$Before, [bool]$Doh) {
    $script:events = @(); $script:changes = @()
    try { $result = @(Set-PckitDns -AdapterId $Id -Key cloudflare -Journal $journal -Doh $Doh -ExpectedState $Before) }
    catch { return $false }
    return ($result.Count -gt 0 -and @($result | Where-Object { !$_.Ok }).Count -eq 0)
}
Check 'нет выбора — ничего не менять' { !(Invoke-Example '' $expected $false) -and !$script:changes.Count }
foreach ($failure in 'registry','cim','empty','stale','journal','doh') {
    $script:mode = $failure
    Check "ошибка до первой записи ($failure)" { !(Invoke-Example $second $expected $true) -and !$script:changes.Count -and !$script:dohWrites.Count }
}
$script:mode = 'normal'
Check 'значение изменилось с момента выбора' { !(Invoke-Example $second 'dhcp' $false) -and !$script:changes.Count }
Check 'только второй адаптер, сначала журнал' {
    (Invoke-Example $second $expected $false) -and ($script:changes -join ',') -eq '7' -and $script:events[0] -eq 'saved' -and $script:events[1] -eq 'write'
}
Check 'прежнее, ожидаемое и проверенное, старая команда сохранена' {
    $e = $journal.commands[0]
    $e.previous -eq $expected -and $e.expected -eq 'static:1.1.1.1,1.0.0.1' -and $e.verified -and $e.undo -like '*192.168.1.2*'
}
Check 'переименование адаптера и потеря связи не мешают возврату' {
    $script:adapters[1].Status = 'Disconnected'; $script:adapters[1].Name = 'Другой'
    Restore-PckitDnsCommand -Entry $journal.commands[0]
    $script:active[7] -eq '192.168.1.1,192.168.1.2'
}
$script:adapters[1].Status = 'Up'
$script:mode = 'ignore'
Check 'Windows не применила — успех не показывать' { !(Invoke-Example $second $expected $false) -and $script:changes.Count -eq 1 }
$script:mode = 'normal'
Check 'DoH и DNS сохраняются по отдельности' { (Invoke-Example $second $expected $true) -and $script:dohWrites.Count -eq 2 }
Check 'DoH можно вернуть без интернета' {
    foreach ($entry in @($journal.commands | Where-Object dnsIp)) { Restore-PckitDnsCommand -Entry $entry }
    $script:dohWrites.Count -eq 2 -and !$script:dohWrites['1.1.1.1'] -and !$script:dohWrites['1.0.0.1']
}
if ($script:bad.Count) { throw ($script:bad -join ', ') }
Write-Host 'PASS DNS'
