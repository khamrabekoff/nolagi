#Requires -Version 5.1
# pckit | тесты движка действий. Запуск: powershell -NoProfile -File tests\Actions.Tests.ps1
# Реально пишет только в HKCU:\Software\pckit-test-Actions (удаляется в конце). Журнал — во временной папке.

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

. (Join-Path $root 'engine\Common.ps1')
. (Join-Path $root 'engine\Journal.ps1')
. (Join-Path $root 'engine\Actions.ps1')

# СРАЗУ: никогда не трогать настоящий %ProgramData%\pckit\undo.json
$testId = [guid]::NewGuid().ToString('N')
$stateDir = Join-Path $env:TEMP "pckit-test-state-$testId"
if (-not (Test-Path -LiteralPath $stateDir)) { New-Item -ItemType Directory -Force -Path $stateDir | Out-Null }
$script:PckitStateRoot = $stateDir
$script:PckitConfirmLegacy = $true # в этих сценариях явно подтверждаем записи старого формата

$script:Pass = 0
$script:Fail = 0
function Assert-That {
    param([string]$Name, [bool]$Condition, [string]$Info = '')
    if ($Condition) { $script:Pass++; Write-Host ('PASS  {0}' -f $Name) -ForegroundColor Green }
    else { $script:Fail++; Write-Host ('FAIL  {0}  {1}' -f $Name, $Info) -ForegroundColor Red }
}

$testKey = "HKCU:\Software\pckit-test-$testId"

try {
    # ---------- actions.json ----------
    $actions = $null
    try { $actions = Get-PckitActions -Directory (Join-Path $root 'data') } catch { }
    Assert-That 'actions.json парсится' ($actions -and @($actions).Count -gt 0)

    $ids = @($actions | ForEach-Object { $_.id })
    Assert-That 'id уникальны' ($ids.Count -eq @($ids | Select-Object -Unique).Count)

    $stepTypes = @('reg', 'regkv', 'powerplan', 'service', 'task', 'powercfg', 'hibernate', 'netpower', 'devreg', 'nvidia', 'cs2cfg', 'cs2launch', 'workgpu')
    $verifyTypes = @('reg', 'regkv', 'powerplan', 'service', 'task', 'powercfg', 'hibernate', 'netpower', 'devreg', 'nvidia', 'cs2cfg', 'cs2launch', 'workgpu')

    $bad = New-Object System.Collections.ArrayList
    foreach ($a in $actions) {
        if ($a.myth) {
            if (@($a.steps | Where-Object { $_ }).Count -gt 0) { [void]$bad.Add(('{0}: у мифа есть steps' -f $a.id)) }
            if (-not $a.expert) { [void]$bad.Add(('{0}: миф не expert' -f $a.id)) }
            continue
        }
        if (@($a.steps | Where-Object { $_ }).Count -eq 0) { [void]$bad.Add(('{0}: нет steps' -f $a.id)) }
        if (@($a.verify).Count -ne @($a.steps).Count) { [void]$bad.Add(('{0}: проверяются не все шаги' -f $a.id)) }
        foreach ($s in @($a.steps)) { if ($stepTypes -notcontains [string]$s.type) { [void]$bad.Add(('{0}: шаг {1}' -f $a.id, $s.type)) } }
        foreach ($v in @($a.verify)) { if ($verifyTypes -notcontains [string]$v.type) { [void]$bad.Add(('{0}: проверка {1}' -f $a.id, $v.type)) } }
    }
    Assert-That 'структура действий (steps/verify/типы/myth)' ($bad.Count -eq 0) ($bad -join '; ')

    # ---------- dry-run и состояние ----------
    $dryOk = $true; $dryErr = ''
    try { $null = Invoke-PckitActions -Actions @($actions) } catch { $dryOk = $false; $dryErr = $_.Exception.Message }
    Assert-That 'dry-run Invoke-PckitActions без исключений' $dryOk $dryErr

    $states = $null; $stErr = ''
    try { $states = Get-PckitActionsState -Actions @($actions) -SkipProgress } catch { $stErr = $_.Exception.Message }
    Assert-That 'Get-PckitActionsState без исключений' ($null -ne $states) $stErr
    Assert-That 'данные массовой проверки не попадают в последующее применение' ($null -eq $PckitReadInventory)
    & {
        function Get-CimInstance { [pscustomobject]@{ Name = 'Synthetic'; StartMode = 'Disabled'; State = 'Stopped' } }
        function Get-ScheduledTask { [pscustomobject]@{ TaskPath = '\Test\'; TaskName = 'Task'; State = 'Disabled' } }
        $sample = [pscustomobject]@{ steps = @([pscustomobject]@{ type = 'service' }, [pscustomobject]@{ type = 'task' }) }
        $PckitReadInventory = New-PckitReadInventory (@($sample) * 8)
        function Get-CimInstance { throw 'duplicate lookup' }
        function Get-ScheduledTask { throw 'duplicate lookup' }
        Assert-That 'служба из текущей проверки' ((Get-PckitServiceInfo 'Synthetic').Mode -eq 'disabled')
        Assert-That 'задача из текущей проверки' ((Get-PckitTaskByPath '\Test\Task').State -eq 'Disabled')
        Assert-That 'отсутствующую службу не отмечаем как отключённую' (-not (Get-PckitServiceInfo 'Missing').Exists)
    }
    $allowed = @('applied', 'partial', 'notApplied', 'myth', 'unsupported', 'notfit')
    $badStatus = @($states | Where-Object { $allowed -notcontains $_.Status })
    Assert-That 'статусы из допустимого множества' ($badStatus.Count -eq 0)

    $mythAction = @($actions | Where-Object { $_.myth })[0]
    $mr = Invoke-PckitAction -Action $mythAction -Journal (New-PckitJournal) -Run:$false
    Assert-That 'myth: Invoke даёт skip' ($mr.Results[0].Status -eq 'skip')

    # «на свой риск»: всегда expert, никогда не рекомендуется и не попадает в «Всё сразу»
    $hwT = Get-PckitHardwareProfile
    $dBad = @($actions | Where-Object { $_.danger } | Where-Object { -not $_.expert -or $_.myth -or (Get-PckitSmartAdvice -Action $_ -Hw $hwT).Recommended } | ForEach-Object { $_.id })
    Assert-That 'danger: expert, не миф, не рекомендуется' (@($actions | Where-Object { $_.danger }).Count -gt 0 -and $dBad.Count -eq 0) ($dBad -join ', ')

    # 3.0: карточка обязана объяснить пользу одной строкой, а рискованное больше нельзя включить
    $cards = @($actions | Where-Object { -not $_.myth -and -not $_.retired })
    $dull = @($cards | Where-Object { -not $_.benefit -or ([string]$_.benefit).Length -gt 110 -or $_.impact -notin 'FPS', 'задержка', 'удобство', 'приватность' -or ($_.restart -and $_.restart -notin 'game', 'signout', 'restart', 'app') })
    Assert-That 'у каждой настройки есть польза, вид влияния и перезагрузка' ($cards.Count -gt 80 -and $dull.Count -eq 0) (($dull | ForEach-Object { $_.id }) -join ', ')
    $percent = @($cards | Where-Object { ([string]$_.effect + $_.what + $_.benefit) -match '\d\s*%[^.]{0,20}(fps|FPS|кадр)|(fps|FPS)[^.]{0,20}\d\s*%' })
    Assert-That 'нет обещаний процентов FPS' ($percent.Count -eq 0) (($percent | ForEach-Object { $_.id }) -join ', ')
    $old = @($actions | Where-Object { $_.retired })
    $tried = @($old | ForEach-Object { Invoke-PckitAction -Action $_ -Journal (New-PckitJournal) } | ForEach-Object { $_.Results } | Where-Object { $_.Status -ne 'skip' })
    Assert-That 'снятые настройки нельзя применить, но они остались в каталоге' ($old.Count -eq 11 -and $tried.Count -eq 0 -and @($old | Where-Object { -not $_.danger }).Count -eq 0)

    # devreg: поиск устройств не падает и не даёт пустых путей; неизвестная цель — пусто и skip
    $devBad = @()
    foreach ($tg in 'display', 'net', 'tcpif', 'pcidisplay') {
        foreach ($p in @(Get-PckitDevRegTargets -Step ([pscustomobject]@{ target = $tg; name = '*EEE'; ndi = $true; sub = 'x' }))) {
            if (-not $p -or [string]$p -notlike 'HKLM:\*') { $devBad += ('{0}: "{1}"' -f $tg, $p) }
        }
    }
    Assert-That 'devreg: пути устройств корректны' ($devBad.Count -eq 0) ($devBad -join '; ')
    $none = [pscustomobject]@{ type = 'devreg'; target = 'nothing'; name = 'X'; value = 1 }
    Assert-That 'devreg: нет устройств -> 0 путей' (@(Get-PckitDevRegTargets -Step $none).Count -eq 0)
    Assert-That 'devreg: нет устройств -> skip' ((Invoke-PckitStepDevReg -Step $none -Run).Status -eq 'skip')
    $state = Test-PckitVerifyDevReg -Verify $none
    Assert-That 'devreg: без устройств настройка недоступна' ($state.NotApplicable -and -not $state.Ok)
    Assert-That 'myth: Test даёт myth' ((Test-PckitActionState -Action $mythAction).Status -eq 'myth')

    $future = [pscustomobject]@{ id = 'x'; title = 'x'; minBuild = 999999; steps = @([pscustomobject]@{ type = 'hibernate' }); verify = @([pscustomobject]@{ type = 'netpower' }) }
    Assert-That 'minBuild: Test даёт unsupported' ((Test-PckitActionState -Action $future).Status -eq 'unsupported')
    $fr = Invoke-PckitAction -Action $future -Journal (New-PckitJournal) -Run:$false
    Assert-That 'minBuild: Invoke даёт skip' ($fr.Results[0].Status -eq 'skip' -and $fr.Results[0].Message -eq 'не для этой версии Windows')
    $windowed = $actions | Where-Object id -eq 'windowed.swapeffect'
    Assert-That 'оконная оптимизация скрыта на Windows 10 и Windows 11 21H2' (-not (Test-PckitActionSupported $windowed -Build 19045) -and -not (Test-PckitActionSupported $windowed -Build 22000))
    Assert-That 'оконная оптимизация доступна с Windows 11 22H2' (Test-PckitActionSupported $windowed -Build 22621)

    $sum = Get-PckitActionSummary -Action $mythAction
    Assert-That 'Get-PckitActionSummary: Myth/Expert' ($sum.Myth -and $sum.Expert)

    # ---------- powerplan-first ----------
    $fake = @(
        [pscustomobject]@{ id = 'a'; steps = @([pscustomobject]@{ type = 'reg' }) },
        [pscustomobject]@{ id = 'b'; steps = @([pscustomobject]@{ type = 'powerplan' }) },
        [pscustomobject]@{ id = 'c'; steps = @([pscustomobject]@{ type = 'powercfg' }) },
        [pscustomobject]@{ id = 'd'; steps = @([pscustomobject]@{ type = 'reg' }, [pscustomobject]@{ type = 'powerplan' }) }
    )
    $sorted = @(Sort-PckitActionsPowerFirst -Actions $fake | ForEach-Object { $_.id })
    Assert-That 'сортировка powerplan-first (стабильная)' (($sorted -join ',') -eq 'b,d,a,c') ($sorted -join ',')

    # ---------- разбор powercfg ----------
    $sample = @(
        'GUID схемы питания: 381b4222-f694-41f0-9685-ff5bb260df2e  (Сбалансированная)',
        '  Псевдоним GUID: SCHEME_BALANCED',
        '  Минимально возможное значение: 0x00000000',
        '  Максимально возможное значение: 0xffffffff',
        '  Индекс текущей настройки питания переменного тока: 0x00000001',
        '  Индекс текущей настройки питания постоянного тока: 0x00000000'
    )
    $pv = Get-PckitPowerValueFromQuery -Text $sample
    Assert-That 'разбор powercfg: AC=1, DC=0' ($pv -and $pv.Ac -eq 1 -and $pv.Dc -eq 0)
    Assert-That 'разбор powercfg: нет значений -> $null' ($null -eq (Get-PckitPowerValueFromQuery -Text 'ошибка'))

    & {
        function Get-PckitDevRegTargets($Step) {
            if ($Step.name -eq 'Mask') { 'fixture-a'; 'fixture-b' }
        }
        function Get-PckitRegState($Path, $Name) {
            $mask = if ($Path -eq 'fixture-a') { [byte[]](4, 0) } else { [byte[]](2, 0) }
            @{ Exists = $true; Value = $mask; Kind = 'Binary' }
        }
        function Get-PckitNetPowerAdapters { }
        function Get-PckitActivePowerPlan { 'fixture-plan' }
        function Get-PckitPowerSetting { @{ Ac = 0; Dc = 1 } }
        function Get-PckitServiceInfo { @{ Exists = $false } }
        function Get-PckitTaskByPath { }
        $maskStep = [pscustomobject]@{ type = 'devreg'; name = 'Mask'; value = @(4, 0); valueType = 'Binary' }
        $optional = [pscustomobject]@{ type = 'devreg'; name = 'Missing' }
        $maskState = Test-PckitActionState -Action @{ steps = @($maskStep, $optional) }
        Assert-That 'двоичный параметр совпадает только на одном устройстве' ($maskState.Status -eq 'partial' -and $maskState.Total -eq 1)
        Assert-That 'текст не принимается за двоичный параметр' (-not (Test-PckitRegMatch -State @{ Exists = $true; Value = '4,0'; Kind = 'String' } -Expected @(4, 0) -Kind Binary))
        $empty = [pscustomobject]@{ type = 'netpower' }
        Assert-That 'нет управления питанием сетевой карты: notfit' ((Test-PckitActionState -Action @{ steps = @($empty) }).Status -eq 'notfit')
        Assert-That 'нет управления питанием сетевой карты: skip' ((Invoke-PckitStepNetPower -Step $empty -Run).Status -eq 'skip')
        $usb = $actions | Where-Object id -eq 'usb.suspend.off'
        Assert-That 'USB: значение совпадает только при питании от сети' ((Test-PckitActionState -Action $usb).Status -eq 'partial')
        $missingService = [pscustomobject]@{ type = 'service'; name = 'Missing'; startType = 'Disabled' }
        $missingTask = [pscustomobject]@{ type = 'task'; path = '\Missing' }
        Assert-That 'отсутствующие задачи и службы не помечаются включёнными' ((Test-PckitActionState -Action @{ steps = @($missingService, $missingTask) }).Status -eq 'notfit')
    }

    & {
        function Get-PnpDevice { [pscustomobject]@{ InstanceId = 'PCI\FIXTURE' } }
        function Get-PnpDeviceProperty { [pscustomobject]@{ Data = '{4d36e968-e325-11ce-bfc1-08002be10318}\0003' } }
        function Get-ItemProperty { [pscustomobject]@{ ProviderName = 'NVIDIA'; DriverDesc = 'Fixture GPU' } }
        $display = @(Get-PckitDevRegTargets -Step @{ target = 'display'; vendor = 'NVIDIA' })
        Assert-That 'драйвер ищется по ключу подключённой видеокарты' ($display.Count -eq 1 -and $display[0] -like '*\0003')
        Assert-That 'ключ другого производителя не подходит' (-not @(Get-PckitDevRegTargets -Step @{ target = 'display'; vendor = 'AMD' }).Count)
    }

    # ---------- реальная запись в HKCU:\Software\pckit-test-Actions ----------
    New-Item -Path $testKey -Force | Out-Null
    New-ItemProperty -LiteralPath $testKey -Name 'Kv' -Value 'Foo=1;Bar=2;' -PropertyType String -Force | Out-Null
    New-ItemProperty -LiteralPath $testKey -Name 'Bin' -Value ([byte[]](1, 2, 3)) -PropertyType Binary -Force | Out-Null
    New-ItemProperty -LiteralPath $testKey -Name 'Str' -Value 'old' -PropertyType String -Force | Out-Null

    $synthetic = [pscustomobject]@{
        id = 'test.synthetic'; title = 'test'
        steps = @(
            [pscustomobject]@{ type = 'regkv'; path = $testKey; name = 'Kv'; key = 'Bar'; value = '5' },
            [pscustomobject]@{ type = 'regkv'; path = $testKey; name = 'Kv'; key = 'Baz'; value = '1' },
            [pscustomobject]@{ type = 'reg'; path = $testKey; name = 'Bin'; value = @(144, 18, 3, 128, 16, 0, 0, 0); valueType = 'Binary' },
            [pscustomobject]@{ type = 'reg'; path = $testKey; name = 'Str'; value = 'new'; valueType = 'String' },
            [pscustomobject]@{ type = 'reg'; path = $testKey; name = 'Fresh'; value = 7; valueType = 'DWord' }
        )
        verify = @(
            [pscustomobject]@{ type = 'regkv'; path = $testKey; name = 'Kv'; key = 'Bar'; value = '5' },
            [pscustomobject]@{ type = 'regkv'; path = $testKey; name = 'Kv'; key = 'Baz'; value = '1' },
            [pscustomobject]@{ type = 'reg'; path = $testKey; name = 'Bin'; value = @(144, 18, 3, 128, 16, 0, 0, 0) },
            [pscustomobject]@{ type = 'reg'; path = $testKey; name = 'Fresh'; value = 7 }
        )
    }
    Assert-That 'synthetic: до применения notApplied/partial' ((Test-PckitActionState -Action $synthetic).Status -ne 'applied')

    $journal = New-PckitJournal
    $r = Invoke-PckitAction -Action $synthetic -Journal $journal -Run
    Assert-That 'synthetic: применение без ошибок' ($r.Failed -eq 0) (($r.Results | ForEach-Object { $_.Message }) -join ';')

    $kv = (Get-ItemProperty -LiteralPath $testKey -Name 'Kv').Kv
    Assert-That 'regkv: итоговая строка' ($kv -eq 'Foo=1;Bar=5;Baz=1;') $kv
    $st = Test-PckitActionState -Action $synthetic
    Assert-That 'synthetic: verify -> applied' ($st.Status -eq 'applied') (($st.Checks | ForEach-Object { $_.Detail }) -join ';')

    $rr = Restore-PckitJournal -Journal $journal -Run
    Assert-That 'Restore-PckitJournal без ошибок' ($rr.Failed -eq 0)
    $props = Get-ItemProperty -LiteralPath $testKey
    Assert-That 'откат: regkv вернулся' ($props.Kv -eq 'Foo=1;Bar=2;') $props.Kv
    Assert-That 'откат: Binary вернулся' ((@($props.Bin) -join ',') -eq '1,2,3') (@($props.Bin) -join ',')
    Assert-That 'откат: String вернулся' ($props.Str -eq 'old')
    Assert-That 'откат: новое значение удалено' ($null -eq $props.Fresh)

    # ---------- 2.2.1: уведомления из трея, которые выключала «Быстрее меню и проводник» ----------
    Assert-That 'в каталоге больше нет EnableBalloonTips' ([IO.File]::ReadAllText((Join-Path $root 'data\actions.json')) -notmatch 'EnableBalloonTips')
    function Set-Snappy { param([object[]]$Entries, $Now)
        $j = New-PckitJournal
        foreach ($e in $Entries) { [void]$j.registry.Add([pscustomobject]@{ path = $testKey; name = 'EnableBalloonTips'; existed = $e[0]; type = 'DWord'; value = $e[1]; act = 'explorer.snappy' }) }
        [void]$j.registry.Add([pscustomobject]@{ path = $testKey; name = 'DisallowShaking'; existed = $false; type = $null; value = $null; act = 'explorer.snappy' })
        [void](Save-PckitJournal -Journal $j)
        Remove-ItemProperty -LiteralPath $testKey -Name EnableBalloonTips -ErrorAction SilentlyContinue
        if ($null -ne $Now) { New-ItemProperty -LiteralPath $testKey -Name EnableBalloonTips -Value $Now -PropertyType DWord -Force | Out-Null }
        New-ItemProperty -LiteralPath $testKey -Name DisallowShaking -Value 1 -PropertyType DWord -Force | Out-Null
    }
    $tips = { (Get-ItemProperty -LiteralPath $testKey).EnableBalloonTips }
    Set-Snappy @(@($false, $null), @($true, 0)) 0
    Assert-That 'значения раньше не было: убираем' ((Repair-PckitBalloonTips) -and $null -eq (& $tips))
    $j = Read-PckitJournal
    Assert-That 'записи целы, повторная больше не хранит наш ноль' ($j.registry.Count -eq 3 -and -not $j.registry[1].existed -and $null -eq $j.registry[1].value)
    New-ItemProperty -LiteralPath $testKey -Name EnableBalloonTips -Value 0 -PropertyType DWord -Force | Out-Null
    Assert-That 'второй раз ничего не делает' (-not (Repair-PckitBalloonTips))
    Set-Snappy @(, @($true, 1)) 0
    Assert-That 'было включено: включаем' ((Repair-PckitBalloonTips) -and (& $tips) -eq 1)
    Set-Snappy @(, @($true, 0)) 0
    Assert-That 'человек выключил сам, ещё до Nolagi: не трогаем' (-not (Repair-PckitBalloonTips) -and (& $tips) -eq 0)
    Set-Snappy @(, @($false, $null)) 1
    Assert-That 'человек уже включил обратно: не трогаем' (-not (Repair-PckitBalloonTips) -and (& $tips) -eq 1)
    # другой пользователь ПК открыл Nolagi первым: журнал общий, но настройку включал не он
    Set-Snappy @(, @($false, $null)) $null
    Remove-ItemProperty -LiteralPath $testKey -Name DisallowShaking
    Assert-That 'чужой пользователь: ничего не меняем и не отмечаем' (-not (Repair-PckitBalloonTips) -and -not (Read-PckitJournal).registry[0].tipsFor)
    $j = Read-PckitJournal; $j.registry[0] | Add-Member -NotePropertyName tipsFor -NotePropertyValue 'S-1-5-21-1' -Force; [void](Save-PckitJournal -Journal $j)
    foreach ($n in @('DisallowShaking', 1), @('EnableBalloonTips', 0)) { New-ItemProperty -LiteralPath $testKey -Name $n[0] -Value $n[1] -PropertyType DWord -Force | Out-Null }
    Assert-That 'потом открыл тот, кто включал: возвращаем и ему' ((Repair-PckitBalloonTips) -and $null -eq (& $tips) -and (Read-PckitJournal).registry[0].tipsFor -match '^S-1-5-21-1;S-1-')
} catch {
    $script:Fail++
    Write-Host ('FAIL  необработанное исключение: {0}' -f $_.Exception.Message) -ForegroundColor Red
} finally {
    if (Test-Path -LiteralPath $testKey) { Remove-Item -LiteralPath $testKey -Recurse -Force }
    if (Test-Path -LiteralPath $stateDir) { Remove-Item -LiteralPath $stateDir -Recurse -Force -ErrorAction SilentlyContinue }
}

Write-Host ''
Write-Host ('Итого: PASS {0}, FAIL {1}' -f $script:Pass, $script:Fail)
if ($script:Fail -gt 0) { exit 1 }
exit 0
