#Requires -Version 5.1
# Операции: наложение, возврат по одной, ручные правки, чужие записи. Реестр подменён таблицей в памяти, журнал — во временной папке.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
foreach ($f in 'Common', 'Journal', 'Actions') { . (Join-Path $root "engine\$f.ps1") }
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('nolagi-ops-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($tmp)
$script:PckitStateRoot = $tmp
$script:Reg = @{}
function Get-PckitRegValueInfo { param([string]$Path, [string]$Name) $v = $script:Reg["$Path|$Name"]; if ($v) { [pscustomobject]@{ Existed = $true; Type = $v.Type; Value = $v.Value } } }
function Set-PckitRegValueRaw { param([string]$Path, [string]$Name, $Value, [string]$Type) $script:Reg["$Path|$Name"] = @{ Type = $Type; Value = $(if ($Type -eq 'DWord' -and [int64]$Value -gt [int]::MaxValue) { -1 } else { $Value }) } }
function Remove-PckitRegValueRaw { param([string]$Path, [string]$Name) $script:Reg.Remove("$Path|$Name") }
function Test-PckitRegValue { param([string]$Path, [string]$Name) $script:Reg.ContainsKey("$Path|$Name") }
$script:fail = 0
function Check([string]$Name, [bool]$Ok, $Info = '') { if ($Ok) { Write-Host "PASS  $Name" } else { $script:fail++; Write-Host "FAIL  $Name  $Info" } }
$p = $root   # существующий путь, чтобы движок не создавал ключей
function Write-Op([string]$Op, [string]$Act, [string]$Name, $Value, [string]$Type = 'DWord', [string]$Field = '') {
    $j = Read-PckitJournal
    $script:PckitOperationId = $Op; $script:PckitCurrentAct = $Act
    try { Add-PckitRegTracked -Journal $j -Path $p -Name $Name -Value $Value -Type $Type -Field $Field }
    finally { $script:PckitOperationId = $null; $script:PckitCurrentAct = $null }
}
function Value([string]$Name) { $script:Reg["$p|$Name"].Value }
try {
    $script:Reg["$p|x"] = @{ Type = 'DWord'; Value = 0 }
    Write-Op op1 a x 1; Write-Op op2 b x 2
    $h = @(Get-PckitHistory -Journal (Read-PckitJournal))
    Check 'более ранняя операция не выглядит чужой правкой' (@($h | Where-Object id -eq op1)[0].actions[0].steps[0].status -eq 'replaced' -and @($h | Where-Object id -eq op2)[0].actions[0].steps[0].status -eq 'ok')
    $r = Restore-PckitJournal -Journal (Read-PckitJournal) -Run -OperationId op1
    Check 'вернули первую операцию: значение второй на месте' ($r.Ok -eq 1 -and (Value x) -eq 2 -and (Read-PckitJournal).registry.Count -eq 1)
    $r = Restore-PckitJournal -Journal (Read-PckitJournal) -Run -OperationId op2
    Check 'возврат второй даёт исходное' ($r.Ok -eq 1 -and (Value x) -eq 0) (Value x)

    Write-Op op3 a x 1; $script:Reg["$p|x"].Value = 7; Write-Op op4 b x 2
    $r = Restore-PckitJournal -Journal (Read-PckitJournal) -Run -OperationId op3
    Check 'правка между операциями замечена' ($r.Conflicts -eq 1 -and (Value x) -eq 2)
    $r = Restore-PckitJournal -Journal (Read-PckitJournal) -Run
    Check 'общий возврат остановился на ручном значении' ($r.Ok -eq 1 -and $r.Conflicts -eq 1 -and (Value x) -eq 7) (Value x)
    $r = Restore-PckitJournal -Journal (Read-PckitJournal) -Run -Force
    Check 'по явному выбору вернулось исходное' ($r.Ok -eq 1 -and (Value x) -eq 0 -and -not (Get-PckitJournalCount (Read-PckitJournal)))

    Write-Op op5 net big 4294967295
    Check 'DWord 4294967295 (в реестре -1) подтверждён' ((Read-PckitJournal).registry[0].verified -and (Get-PckitEntryState registry (Read-PckitJournal).registry[0]).Status -eq 'ok')
    $null = Restore-PckitJournal -Journal (Read-PckitJournal) -Run
    Check 'значения, которого не было, снова нет' (-not (Test-PckitRegValue $p big))

    $script:Reg["$p|dx"] = @{ Type = 'String'; Value = 'Other=1;' }
    Write-Op op6 c dx 'Other=1;VRR=0;' 'String' 'VRR'; Write-Op op7 d dx 'Other=1;VRR=0;Swap=1;' 'String' 'Swap'
    $r = Restore-PckitJournal -Journal (Read-PckitJournal) -Run -OperationId op6
    Check 'из строки DirectX убрано только своё поле' ($r.Ok -eq 1 -and (Value dx) -ceq 'Other=1;Swap=1;') (Value dx)
    $null = Restore-PckitJournal -Journal (Read-PckitJournal) -Run
    Check 'строка DirectX вернулась' ((Value dx) -ceq 'Other=1;') (Value dx)

    # прерванная операция другого пользователя не мешает и не теряется
    $j = Read-PckitJournal
    $j.pending = [pscustomobject]@{ id = 'foreign'; kind = 'apply'; ownerSid = 'S-1-5-21-1-2-3-24577'; ids = @('z') }
    [void](Save-PckitJournal $j)
    $id = Start-PckitOperation -Kind apply -Ids @('a')
    $j = Read-PckitJournal
    Check 'своя прерванная операция видна, чужая сохранена' ($j.pending.id -eq $id -and @($j.pendingOthers).Count -eq 1 -and $j.pendingOthers[0].id -eq 'foreign')
    $blocked = $false; try { Assert-PckitNoPending } catch { $blocked = $true }
    Check 'новые изменения поверх прерванных запрещены' $blocked
    Complete-PckitOperation
    Check 'после завершения чужая осталась' (-not (Read-PckitJournal).pending -and (Read-PckitJournal).pendingOthers[0].id -eq 'foreign')

    # запись, которую вернуть нельзя, можно убрать; рабочую — нет
    Write-Op op8 a x 5; Write-Op op8 b y 5; $script:Reg["$p|x"].Value = 9
    Check 'убираем только спорную запись' ((Remove-PckitStuckEntries -OperationId op8) -eq 1 -and (Read-PckitJournal).registry[0].name -eq 'y' -and (Value x) -eq 9)

    $j = New-PckitJournal
    [void]$j.registry.Add([pscustomobject]@{ path = $p; name = 'old'; existed = $true; type = 'DWord'; value = 3; at = '2026-12-01T10:00:00'; act = 'risk.gone' })
    [void](Save-PckitJournal $j); $script:Reg["$p|old"] = @{ Type = 'DWord'; Value = 4 }
    $r = Restore-PckitJournal -Journal (Read-PckitJournal) -Run
    Check 'старая запись без подтверждения не тронута' ($r.Unconfirmed -eq 1 -and $r.Skipped -eq 1 -and -not $r.Ok -and (Value old) -eq 4)
    $h = @(Get-PckitHistory -Journal (Read-PckitJournal))[0]
    $r = Restore-PckitJournal -Journal (Read-PckitJournal) -Run -OperationId $h.id -ConfirmLegacy
    Check 'после подтверждения вернулась' ($h.legacy -and $h.id -eq 'legacy:2026-12-01' -and $r.Ok -eq 1 -and (Value old) -eq 3)
} finally { Remove-Item -LiteralPath $tmp -Recurse -Force }
if ($script:fail) { exit 1 }
