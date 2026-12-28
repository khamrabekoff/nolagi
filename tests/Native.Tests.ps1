#Requires -Version 5.1
# Мост работает с ErrorActionPreference = 'Stop'. Сбой внешней команды не должен обрывать настройку или откат,
# пока у движка есть запасной путь. Систему не меняет: powercfg подменён, schtasks спрашивает о задаче, которой нет.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
foreach ($f in 'Common', 'Journal', 'Actions') { . (Join-Path $root "engine\$f.ps1") }
$tmp = Join-Path $env:TEMP ('nolagi-native-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
$script:PckitStateRoot = $tmp
$script:Pass = 0; $script:Fail = 0
function Assert-That { param([string]$Name, [bool]$Condition, [string]$Info = '')
    if ($Condition) { $script:Pass++; Write-Host "PASS  $Name" -ForegroundColor Green } else { $script:Fail++; Write-Host "FAIL  $Name  $Info" -ForegroundColor Red } }

try {
    # ---------- stderr настоящей программы ----------
    $out = $null; $threw = $false
    try { $out = Invoke-PckitNative { & cmd.exe /c 'echo data& echo problem 1>&2& exit /b 7' } } catch { $threw = $true }
    Assert-That 'stderr не становится исключением' (-not $threw)
    Assert-That 'код возврата сохранён' ($LASTEXITCODE -eq 7) "$LASTEXITCODE"
    Assert-That 'в выводе только stdout' ((@($out) -join '|').Trim() -eq 'data') (@($out) -join '|')
    $all = Invoke-PckitNative -WithErrors { & cmd.exe /c 'echo problem 1>&2' }
    Assert-That '-WithErrors отдаёт текст ошибки' ((@($all) -join ' ') -match 'problem')
    Assert-That 'ErrorActionPreference вызывающего не изменён' ($ErrorActionPreference -eq 'Stop')

    # ---------- откат: задачи и службы больше нет ----------
    $gone = 'Nolagi-net-takoy-zadachi-' + [guid]::NewGuid().ToString('N')
    $r = Invoke-PckitUndoCommand -Undo ('schtasks /Change /TN "\{0}" /ENABLE' -f $gone)
    Assert-That 'удалённая задача: пропуск, а не ошибка отката' ($r.Status -eq 'skip') "$($r.Status) $($r.Message)"
    $r = Invoke-PckitUndoCommand -Undo ('sc config "{0}" start= auto' -f $gone)
    Assert-That 'удалённая служба: пропуск, а не ошибка отката' ($r.Status -eq 'skip') "$($r.Status) $($r.Message)"

    # ---------- схема питания: на ПК нет ни Ultimate, ни High ----------
    $script:PowerCalls = New-Object System.Collections.ArrayList
    $script:Active = '381b4222-f694-41f0-9685-ff5bb260df2e'
    $script:Known = @($script:Active)
    function powercfg {
        [void]$script:PowerCalls.Add($args -join ' ')
        $global:LASTEXITCODE = 0
        switch ($args[0]) {
            '/getactivescheme' { "GUID: $($script:Active)  (x)" }
            '/duplicatescheme' { if ($script:AllowCopy) { $script:Known += $args[2] } else { $global:LASTEXITCODE = 1; Write-Error 'unsupported' } }
            '/setactive' { if ($script:Known -contains $args[1]) { $script:Active = $args[1] } else { $global:LASTEXITCODE = 1; Write-Error 'Attempted to write to unsupported setting' } }
        }
    }
    $plan = @(Get-PckitActions -Directory (Join-Path $root 'data') | Where-Object { $_.id -eq 'power.plan' })[0]
    $script:AllowCopy = $true
    $j = New-PckitJournal
    $r = Invoke-PckitAction -Action $plan -Journal $j -Run
    Assert-That 'обе схемы скрыты: включена копия Nolagi' ($r.Failed -eq 0 -and $script:Active -eq $script:PckitPerformancePowerPlans[2]) ($r.Results[0].Message)
    Assert-That 'проверка видит копию' ((Test-PckitActionState -Action $plan).Status -eq 'applied')
    $order = @(Get-PckitUndoCommandOrder -Commands $j.commands | ForEach-Object { $_.undo })
    Assert-That 'откат: вернуть прежнюю схему и удалить копию' ($order[0] -match '^powercfg /setactive 381b4222.+/delete 6e6f6c61' -and $order[-1] -match '^powercfg /setactive 381b4222[0-9a-f-]+$') ($order -join ' ; ')
    $script:Active = '381b4222-f694-41f0-9685-ff5bb260df2e'; $script:Known = @($script:Active, '8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c')
    $r = Invoke-PckitAction -Action $plan -Journal (New-PckitJournal) -Run
    Assert-That 'нет только Ultimate: включена «Высокая производительность»' ($r.Failed -eq 0 -and $script:Active -like '8c5e7fda*')
    $script:Active = '381b4222-f694-41f0-9685-ff5bb260df2e'; $script:Known = @($script:Active); $script:AllowCopy = $false
    $r = Invoke-PckitAction -Action $plan -Journal (New-PckitJournal) -Run
    Assert-That 'Windows не даёт ничего: понятная ошибка, схема прежняя' ($r.Failed -eq 1 -and $r.Results[0].Message -match 'не даёт включить' -and $script:Active -like '381b4222*') ($r.Results[0].Message)
    Remove-Item Function:\powercfg

    # ---------- параметр под защитой Windows (UCPD) ----------
    $w = @(Get-PckitActions -Directory (Join-Path $root 'data') | Where-Object { $_.id -eq 'widgets.off' })[0]
    $script:PckitUcpdRunning = $false
    Assert-That 'без защиты UCPD виджеты выключает Nolagi' ($null -eq (Get-PckitActionManual -Action $w))
    $script:PckitUcpdRunning = $true
    $m = Get-PckitActionManual -Action $w
    Assert-That 'с защитой UCPD: ссылка на Параметры' ($m -and $m.Uri -like 'ms-settings:*' -and $m.Text)
    $err = $null; try { throw (New-Object System.UnauthorizedAccessException 'x') } catch { $err = $_ }
    Assert-That 'причина отказа названа верно' ((Format-PckitRegError -Err $err -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Dsh') -match 'Windows 11 сама')
    Assert-That 'чужой раздел: прежнее объяснение' ((Format-PckitRegError -Err $err -Path 'HKLM:\SOFTWARE\X') -match 'закрыт от изменений')
} finally {
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Host ("Итого: PASS {0}, FAIL {1}" -f $script:Pass, $script:Fail)
if ($script:Fail) { exit 1 }
