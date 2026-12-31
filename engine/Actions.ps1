#Requires -Version 5.1
# pckit engine | actions: game/system tweaks as data (apply / verify / undo)

$script:PckitPerformancePowerPlans = @(
    'e9a42b02-d5df-448d-aa00-03f14749eb61', # Ultimate Performance
    '8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c', # High Performance
    '6e6f6c61-6769-4e6f-8c61-676970657266'  # копия Ultimate, которую создаёт Nolagi, если первых двух на ПК нет
)

function Get-PckitActions {
    param([string]$Directory)

    $file = Join-Path $Directory 'actions.json'
    if (-not (Test-Path -LiteralPath $file)) { return @() }

    $raw = Get-Content -LiteralPath $file -Raw -Encoding UTF8
    $data = ConvertFrom-Json $raw
    foreach ($action in $data) {
        if (-not $action.myth -and -not $action.PSObject.Properties['verify']) {
            $action | Add-Member -NotePropertyName verify -NotePropertyValue @($action.steps)
        }
    }
    return @($data)
}

function Get-PckitRegState {
    param([string]$Path, [string]$Name)

    $value = $null
    $kind = $null
    $exists = $false
    if (Test-Path -LiteralPath $Path) {
        $item = Get-Item -LiteralPath $Path -ErrorAction SilentlyContinue
        if ($item -and ($item.GetValueNames() -contains $Name)) {
            $exists = $true
            $kind = $item.GetValueKind($Name).ToString()
            $value = $item.GetValue($Name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        }
    }
    return [pscustomobject]@{ Exists = $exists; Value = $value; Kind = $kind }
}

function Test-PckitRegMatch {
    param($State, $Expected, [string]$Kind)
    if (-not $State.Exists -or ($Kind -and $State.Kind -and $State.Kind -ne $Kind)) { return $false }
    if ($Expected -is [array]) {
        if ($State.Value -isnot [array] -or $State.Value.Count -ne $Expected.Count) { return $false }
        for ($i = 0; $i -lt $Expected.Count; $i++) {
            if ([string]$State.Value[$i] -cne [string]$Expected[$i]) { return $false }
        }
        return $true
    }
    return ($State.Value -isnot [array] -and [string]$State.Value -ceq [string]$Expected)
}

function Get-PckitPlanKind {
    param([string]$Plan)
    if (-not $Plan) { return 'unknown' }
    if ($Plan -in $script:PckitPerformancePowerPlans) { return 'performance' }
    if ($Plan -eq '381b4222-f694-41f0-9685-ff5bb260df2e') { return 'balanced' }
    if ($Plan -eq 'a1841308-3541-4fab-bc81-f71556f20b4a') { return 'saving' }
    return 'custom'
}

function Get-PckitActivePowerPlan {
    $out = Invoke-PckitNative { & powercfg /getactivescheme }
    if ($LASTEXITCODE -eq 0 -and ($out -join "`n") -match '\b([0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})\b') { return $matches[1] }
    return $null
}

# ---------- вспомогательные функции шагов ----------

# значение из строки вида "a=1;b=2;"
function Get-PckitKvValue {
    param([string]$Text, [string]$Key)
    foreach ($p in ($Text -split ';')) {
        $i = $p.IndexOf('=')
        if ($i -gt 0 -and $p.Substring(0, $i).Trim() -ieq $Key) { return $p.Substring($i + 1) }
    }
    return $null
}

function Set-PckitKvValue {
    param([string]$Text, [string]$Key, [string]$Value)
    $parts = New-Object System.Collections.ArrayList
    $found = $false
    foreach ($p in ($Text -split ';')) {
        if (-not $p.Trim()) { continue }
        $i = $p.IndexOf('=')
        if ($i -gt 0 -and $p.Substring(0, $i).Trim() -ieq $Key) {
            if (-not $found) { [void]$parts.Add(('{0}={1}' -f $Key, $Value)); $found = $true }
            continue
        }
        [void]$parts.Add($p)
    }
    if (-not $found) { [void]$parts.Add(('{0}={1}' -f $Key, $Value)) }
    return (($parts -join ';') + ';')
}

# значение массива байт из JSON (object[]) -> byte[]
function ConvertTo-PckitByteArray {
    param($Value)
    $list = New-Object System.Collections.ArrayList
    foreach ($b in @($Value)) { [void]$list.Add([byte]$b) }
    return , ([byte[]]$list.ToArray())
}

# вывод `powercfg /query` локализован: берём два последних 0x........ (AC, затем DC)
function Get-PckitPowerValueFromQuery {
    param($Text)
    $joined = (@($Text) | ForEach-Object { [string]$_ }) -join "`n"
    $found = [regex]::Matches($joined, '0x[0-9a-fA-F]{8}')
    if ($found.Count -lt 2) { return $null }
    $ac = [Convert]::ToInt64($found[$found.Count - 2].Value.Substring(2), 16)
    $dc = [Convert]::ToInt64($found[$found.Count - 1].Value.Substring(2), 16)
    return [pscustomobject]@{ Ac = $ac; Dc = $dc }
}

function Get-PckitPowerSetting {
    param([string]$Scheme, [string]$Subgroup, [string]$Setting)
    if (-not $Scheme) { return $null }
    $out = Invoke-PckitNative { & powercfg /query $Scheme $Subgroup $Setting }
    if ($LASTEXITCODE -ne 0) { return $null }
    return (Get-PckitPowerValueFromQuery -Text $out)
}

# Только для массового чтения. Переменная локальна для одного вызова списка,
# поэтому применение и откат всегда запрашивают текущее состояние заново.
function New-PckitReadInventory {
    param($Actions)
    if (@($Actions).Count -lt 8) { return $null }
    $types = @($Actions | ForEach-Object { $_.steps } | ForEach-Object { $_.type })
    $cache = @{}
    if ($types -contains 'service') {
        try {
            $services = @{}
            foreach ($svc in @(Get-CimInstance -ClassName Win32_Service -Property Name,StartMode,State -ErrorAction Stop)) {
                $services[$svc.Name] = $svc
            }
            $cache.services = $services
        } catch { }
    }
    if ($types -contains 'task') {
        try {
            $tasks = @{}
            foreach ($task in @(Get-ScheduledTask -ErrorAction Stop)) {
                $tasks[([string]$task.TaskPath + $task.TaskName)] = $task
            }
            $cache.tasks = $tasks
        } catch { }
    }
    return $cache
}

function Get-PckitServiceInfo {
    param([string]$Name)
    $svc = $null
    if ($PckitReadInventory -and $PckitReadInventory.services) {
        $svc = $PckitReadInventory.services[$Name]
    } else {
        try {
            $svc = Get-CimInstance -ClassName Win32_Service -Filter ("Name='{0}'" -f $Name.Replace("'", "''")) -ErrorAction Stop
        } catch { $svc = $null }
    }
    if (-not $svc) { return [pscustomobject]@{ Exists = $false; Mode = $null; Running = $false } }

    $mode = switch ([string]$svc.StartMode) {
        'Auto'     { 'auto' }
        'Manual'   { 'demand' }
        'Disabled' { 'disabled' }
        'Boot'     { 'boot' }
        'System'   { 'system' }
        default    { 'demand' }
    }
    if ($mode -eq 'auto') {
        $d = Get-PckitRegState -Path ('HKLM:\SYSTEM\CurrentControlSet\Services\{0}' -f $Name) -Name 'DelayedAutostart'
        if ($d.Exists -and [int]$d.Value -eq 1) { $mode = 'delayed-auto' }
    }
    return [pscustomobject]@{ Exists = $true; Mode = $mode; Running = ([string]$svc.State -eq 'Running') }
}

function ConvertTo-PckitScMode {
    param([string]$StartType)
    switch -regex ($StartType) {
        '^(?i)disabled$'  { return 'disabled' }
        '^(?i)manual$'    { return 'demand' }
        '^(?i)automatic$' { return 'auto' }
        default           { return $null }
    }
}

function Test-PckitScModeEqual {
    param([string]$Current, [string]$Target)
    if ($Current -eq $Target) { return $true }
    if ($Target -eq 'auto' -and $Current -eq 'delayed-auto') { return $true }
    # «по требованию» уже выполнено, если служба выключена совсем (её выключил пользователь или другая программа)
    if ($Target -eq 'demand' -and $Current -eq 'disabled') { return $true }
    return $false
}

function Get-PckitTaskByPath {
    param([string]$Path)
    if ($PckitReadInventory -and $PckitReadInventory.tasks) { return $PckitReadInventory.tasks[$Path] }
    $idx = $Path.LastIndexOf('\')
    if ($idx -lt 0) { return $null }
    $taskPath = $Path.Substring(0, $idx + 1)
    $taskName = $Path.Substring($idx + 1)
    try {
        return (Get-ScheduledTask -TaskPath $taskPath -TaskName $taskName -ErrorAction Stop)
    } catch { return $null }
}

# драйвер UCPD (User Choice Protection): Windows 11 не даёт программам менять виджеты и приложения по умолчанию, даже администратору
# 2.2.1: «Быстрее меню и проводник» заодно выключала уведомления всех программ из трея (EnableBalloonTips = 0), и в описании об этом
# не говорилось. Шаг убран; у тех, кто настройку включил, возвращаем именно это значение по записи в журнале. Остальное не трогаем.
function Repair-PckitBalloonTips {
    param([switch]$CheckOnly)
    $j = Read-PckitJournal
    $mine = @($j.registry | Where-Object { $_ -and [string]$_.act -eq 'explorer.snappy' -and [string]$_.name -eq 'EnableBalloonTips' })
    if (-not $mine.Count) { return $false }
    $first = $mine[0]
    # журнал общий для всех пользователей ПК, а значение у каждого своё: отмечаем, кому уже вернули, и записи не удаляем
    $me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    if (([string]$first.tipsFor -split ';') -contains $me) { return $false }
    $path = [string]$first.path
    # у этого пользователя настройку не включали — его уведомления не наше дело
    $now = Get-ItemProperty -LiteralPath $path -ErrorAction SilentlyContinue
    if (-not $now -or ($now.DisallowShaking -ne 1 -and $now.Start_NotifyNewApps -ne 0)) { return $false }
    $fixed = $false
    # меняем, только если там всё ещё наш ноль; первая запись хранит то, что было до Nolagi
    if ((Test-PckitRegValue -Path $path -Name 'EnableBalloonTips') -and [int](Get-ItemProperty -LiteralPath $path).EnableBalloonTips -eq 0) {
        if ($CheckOnly) { return (-not $first.existed -or [int]$first.value -ne 0) }
        if (-not $first.existed) { Remove-PckitRegValueRaw -Path $path -Name 'EnableBalloonTips'; $fixed = $true }
        elseif ([int]$first.value -ne 0) { Set-PckitRegValueRaw -Path $path -Name 'EnableBalloonTips' -Value ([int]$first.value) -Type 'DWord'; $fixed = $true }
    }
    if ($CheckOnly) { return $false }
    # повторные включения записали как «было» уже наш ноль: откат последней партии не должен его вернуть
    foreach ($e in $mine) { $e.existed = $first.existed; $e.type = $first.type; $e.value = $first.value }
    $first | Add-Member -NotePropertyName tipsFor -NotePropertyValue ((@([string]$first.tipsFor -split ';') + $me | Where-Object { $_ }) -join ';') -Force
    [void](Save-PckitJournal -Journal $j)
    return $fixed
}

function Test-PckitUcpd {
    if ($null -eq $script:PckitUcpdRunning) {
        $script:PckitUcpdRunning = $false
        try { $script:PckitUcpdRunning = [string](Get-Service -Name 'UCPD' -ErrorAction Stop).Status -eq 'Running' } catch { }
    }
    return $script:PckitUcpdRunning
}

# настройку на этом ПК может поменять только сам пользователь: { Done, Text, Uri } или $null
function Get-PckitActionManual {
    param($Action)
    if (-not $Action.manual -or -not (Test-PckitUcpd)) { return $null }
    $d = $Action.manual.doneIf
    $done = [bool]($d -and (Test-PckitRegMatch -State (Get-PckitRegState -Path ([string]$d.path) -Name ([string]$d.name)) -Expected $d.value -Kind ''))
    return [pscustomobject]@{ Done = $done; Text = [string]$Action.manual.text; Uri = [string]$Action.manual.uri }
}

# «Попытка выполнить несанкционированную операцию» ничего не говорит человеку: объясняем, что случилось
function Format-PckitRegError {
    param($Err, [string]$Path)
    $ex = $Err.Exception
    if ($ex -is [System.UnauthorizedAccessException] -or $ex -is [System.Security.SecurityException]) {
        if ($Path -match '\\Policies\\Microsoft\\Dsh' -and (Test-PckitUcpd)) {
            return 'Windows 11 сама защищает этот параметр от программ. Измените вручную: Параметры → Персонализация → Панель задач → «Виджеты».'
        }
        return ('раздел реестра {0} закрыт от изменений — скорее всего, его права поменяла другая программа-«оптимизатор». Nolagi такие разделы не взламывает.' -f $Path)
    }
    return $ex.Message
}

function Get-PckitHibernateEnabled {
    $s = Get-PckitRegState -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\Power' -Name 'HibernateEnabled'
    if ($s.Exists) { return ([int]$s.Value -ne 0) }
    return (Test-Path -LiteralPath (Join-Path $env:SystemDrive '\hiberfil.sys'))
}

# физические адаптеры, которым Windows разрешает выключаться для экономии энергии
function Get-PckitNetPowerAdapters {
    $result = New-Object System.Collections.ArrayList
    $adapters = @()
    try { $adapters = @(Get-NetAdapter -Physical -ErrorAction Stop) } catch { $adapters = @() }
    # Галочка «Разрешить отключение этого устройства для экономии энергии» — это MSPower_DeviceEnable в root\wmi.
    # В новых сборках Windows 11 у Get/Set-NetAdapterPowerManagement больше нет параметра AllowComputerToTurnOffDevice,
    # поэтому сначала WMI (работает везде), а командлет — только запасной путь.
    $wmi = @()
    try { $wmi = @(Get-CimInstance -Namespace 'root\wmi' -ClassName MSPower_DeviceEnable -ErrorAction Stop) } catch { $wmi = @() }
    foreach ($a in $adapters) {
        $pnp = [string]$a.PnPDeviceID
        $inst = $null
        if ($pnp) { $inst = $wmi | Where-Object { [string]$_.InstanceName -match ('^' + [regex]::Escape($pnp) + '(?:_\d+)?$') } | Select-Object -First 1 }
        if ($inst) {
            [void]$result.Add([pscustomobject]@{ Name = [string]$a.Name; Allow = $(if ($inst.Enable) { 'Enabled' } else { 'Disabled' }); Wmi = $inst })
            continue
        }
        $pm = $null
        try { $pm = Get-NetAdapterPowerManagement -Name $a.Name -ErrorAction Stop } catch { $pm = $null }
        if (-not $pm -or [string]$pm.AllowComputerToTurnOffDevice -notin 'Enabled', 'Disabled') { continue }
        [void]$result.Add([pscustomobject]@{ Name = [string]$a.Name; Allow = [string]$pm.AllowComputerToTurnOffDevice; Wmi = $null })
    }
    return $result.ToArray()
}

function Test-PckitActionSupported {
    param($Action, [int]$Build = [Environment]::OSVersion.Version.Build)
    if ($Action.minBuild) {
        return ($Build -ge [int]$Action.minBuild)
    }
    return $true
}

# подстановки в путях и именах: {cs2exe} / {dotaexe} — полный путь к cs2.exe / dota2.exe; $null, если подставить нечего
function Expand-PckitActionText {
    param([string]$Text)
    if ($Text -notmatch '\{[a-z0-9]+\}') { return $Text }
    if ($Text -match '\{cs2exe\}') {
        $hw = Get-PckitHardwareProfile
        if (-not $hw.Cs2Exe) { return $null }
        $Text = $Text.Replace('{cs2exe}', [string]$hw.Cs2Exe)
    }
    if ($Text -match '\{dotaexe\}') {
        $hw = Get-PckitHardwareProfile
        if (-not $hw.DotaExe) { return $null }
        $Text = $Text.Replace('{dotaexe}', [string]$hw.DotaExe)
    }
    return $Text
}

# действие не подходит этому железу (requires) — причина или $null
function Get-PckitActionNotFitReason {
    param($Action)
    if (-not $Action.requires) { return $null }
    $hw = Get-PckitHardwareProfile
    if (Test-PckitHwCondition -Cond $Action.requires -Hw $hw) { return $null }
    return (Get-PckitRequiresText -Cond $Action.requires -Hw $hw)
}

# ---------- проверка состояния ----------

function Test-PckitActionState {
    param($Action)

    $checks = New-Object System.Collections.ArrayList
    $applied = 0
    $total = 0
    $partial = $false

    if ($Action.myth) {
        return [pscustomobject]@{ Status = 'myth'; Checks = @(); Applied = 0; Total = 0 }
    }
    if (-not (Test-PckitActionSupported -Action $Action)) {
        return [pscustomobject]@{ Status = 'unsupported'; Checks = @(); Applied = 0; Total = 0 }
    }
    $notFit = Get-PckitActionNotFitReason -Action $Action
    if ($notFit) {
        return [pscustomobject]@{ Status = 'notfit'; Checks = @([pscustomobject]@{ Ok = $false; Detail = $notFit }); Applied = 0; Total = 0 }
    }

    $verify = if ($Action.verify) { $Action.verify } else { $Action.steps }
    foreach ($v in @($verify)) {
        if (-not $v) { continue }
        $ok = $false
        $available = $true
        $detail = ''

        try { switch ([string]$v.type) {
            { $_ -in 'nvidia', 'cs2cfg', 'cs2launch', 'workgpu' } {
                $r = switch ([string]$v.type) {
                    'workgpu'   { Test-PckitVerifyWorkGpu }
                    'nvidia'    { Test-PckitVerifyNvidia -Verify $v }
                    'cs2cfg'    { Test-PckitVerifyCs2Cfg -Verify $v }
                    'cs2launch' { Test-PckitVerifyCs2Launch -Verify $v }
                }
                $available = -not $r.NotApplicable
                $partial = $partial -or $r.Partial
                $ok = [bool]$r.Ok; $detail = [string]$r.Detail
            }
            'reg' {
                $state = Get-PckitRegState -Path ([string]$v.path) -Name ([string]$v.name)
                $ok = Test-PckitRegMatch -State $state -Expected $v.value -Kind $v.valueType
                $detail = if ($state.Exists) { '{0}: {1}' -f $v.name, (@($state.Value) -join ',') } else { '{0}: значения нет' -f $v.name }
            }
            'regkv' {
                $vName = Expand-PckitActionText -Text ([string]$v.name)
                if ($null -eq $vName) {
                    $available = $false
                    $detail = if ([string]$v.name -match 'dotaexe') { 'Dota 2 не найдена' } else { 'CS2 не найдена' }
                    break
                }
                $state = Get-PckitRegState -Path ([string]$v.path) -Name $vName
                if ($state.Exists) {
                    $cur = Get-PckitKvValue -Text ([string]$state.Value) -Key ([string]$v.key)
                    if ($null -ne $cur) {
                        $ok = ([string]$cur -eq [string]$v.value)
                        $detail = ('{0} сейчас: {1}' -f $v.key, $cur)
                    } else { $detail = ('{0}: не задано' -f $v.key) }
                } else {
                    $detail = 'значения нет'
                }
            }
            'powerplan' {
                $active = Get-PckitActivePowerPlan
                $kind = Get-PckitPlanKind $active
                $ok = $kind -eq 'performance'
                $available = $kind -ne 'unknown'
                $detail = if ($active -eq $script:PckitPerformancePowerPlans[0]) { 'Максимальная производительность' }
                elseif ($active -eq $script:PckitPerformancePowerPlans[1]) { 'Высокая производительность' }
                elseif ($active -eq $script:PckitPerformancePowerPlans[2]) { 'Максимальная производительность (копия Nolagi)' }
                elseif ($kind -eq 'saving') { 'Экономия энергии' }
                elseif ($kind -eq 'balanced') { 'Сбалансированная' }
                elseif ($active) { 'Собственная схема питания' }
                else { 'активная схема не определена' }
            }
            'service' {
                $info = Get-PckitServiceInfo -Name ([string]$v.name)
                if (-not $info.Exists) {
                    $available = $false; $detail = ('служба {0} недоступна' -f $v.name)
                } else {
                    $target = ConvertTo-PckitScMode -StartType ([string]$v.startType)
                    $modeOk = $target -and (Test-PckitScModeEqual -Current $info.Mode -Target $target)
                    $ok = $modeOk -and (-not $v.stop -or -not $info.Running)
                    $partial = $partial -or ($modeOk -and -not $ok)
                    $detail = ('{0}: {1}' -f $v.name, $info.Mode)
                    if ($v.stop -and $info.Running) { $detail += ', ещё запущена' }
                }
            }
            'task' {
                $t = Get-PckitTaskByPath -Path ([string]$v.path)
                if (-not $t) {
                    $available = $false; $detail = ('задача {0} недоступна' -f $v.path)
                } else {
                    $ok = ([string]$t.State -eq 'Disabled')
                    $detail = ('{0}: {1}' -f $t.TaskName, $t.State)
                }
            }
            'powercfg' {
                $scheme = Get-PckitActivePowerPlan
                $cur = Get-PckitPowerSetting -Scheme $scheme -Subgroup ([string]$v.subgroup) -Setting ([string]$v.setting)
                if ($cur) {
                    $ac = [int64]$cur.Ac -eq [int64]$v.value
                    $dc = [int64]$cur.Dc -eq [int64]$v.value
                    $ok = $ac -and $dc
                    $partial = $partial -or ($ac -xor $dc)
                    $detail = ('от сети: {0}, от батареи: {1}' -f $cur.Ac, $cur.Dc)
                } else {
                    $available = $false; $detail = 'параметр недоступен в активной схеме питания'
                }
            }
            'devreg' {
                $r = Test-PckitVerifyDevReg -Verify $v
                $available = -not $r.NotApplicable
                $partial = $partial -or $r.Partial
                $ok = [bool]$r.Ok; $detail = [string]$r.Detail
            }
            'hibernate' {
                # то же правило, что и у шага: значения HibernateEnabled может не быть вовсе — тогда смотрим на hiberfil.sys
                $ok = -not (Get-PckitHibernateEnabled)
                if (-not $ok) { $detail = 'гибернация включена' }
            }
            'netpower' {
                $adapters = @(Get-PckitNetPowerAdapters)
                $bad = @($adapters | Where-Object { $_.Allow -eq 'Enabled' })
                $available = $adapters.Count -gt 0
                $ok = $available -and $bad.Count -eq 0
                $partial = $partial -or ($bad.Count -gt 0 -and $bad.Count -lt $adapters.Count)
                if (-not $available) { $detail = 'нет адаптеров с доступной настройкой питания' }
                elseif (-not $ok) { $detail = ('разрешено отключение: {0}' -f ($bad.Name -join ', ')) }
            }
        } } catch {
            $detail = 'не удалось проверить параметр: ' + $_.Exception.Message
        }
        if ($available) { $total++ }
        if ($ok) { $applied++ }
        [void]$checks.Add([pscustomobject]@{ Ok = $ok; Detail = $detail; Available = $available })
    }

    $status = 'notApplied'
    if ($total -gt 0 -and $applied -eq $total) { $status = 'applied' }
    elseif ($applied -gt 0 -or $partial) { $status = 'partial' }
    elseif ($total -eq 0 -and $checks.Count -gt 0) { $status = 'notfit' }

    return [pscustomobject]@{
        Status = $status
        Checks = $checks.ToArray()
        Applied = $applied
        Total = $total
    }
}

function Get-PckitActionsState {
    param($Actions, [switch]$SkipProgress)
    $PckitReadInventory = New-PckitReadInventory $Actions

    $i = 0
    $result = New-Object System.Collections.ArrayList
    foreach ($action in $Actions) {
        $i++
        if (-not $SkipProgress) {
            Write-Progress -Activity 'Проверка настроек' -Status $action.title -PercentComplete (($i / @($Actions).Count) * 100)
        }
        $state = Test-PckitActionState -Action $action
        [void]$result.Add([pscustomobject]@{
                Action = $action
                Status = $state.Status
                Detail = ($state.Checks | ForEach-Object { $_.Detail } | Where-Object { $_ }) -join '; '
            })
    }
    if (-not $SkipProgress) { Write-Progress -Activity 'Проверка настроек' -Completed }
    return $result.ToArray()
}

# ---------- применение ----------

function Invoke-PckitStepService {
    param($Step, $Journal, [switch]$Run)

    $name = [string]$Step.name
    $target = ConvertTo-PckitScMode -StartType ([string]$Step.startType)
    if (-not $target) { return [pscustomobject]@{ Status = 'fail'; Message = ('неизвестный режим: {0}' -f $Step.startType); Failed = 1 } }

    $info = Get-PckitServiceInfo -Name $name
    if (-not $info.Exists) { return [pscustomobject]@{ Status = 'skip'; Message = ('службы {0} нет' -f $name); Failed = 0 } }
    $changeMode = -not (Test-PckitScModeEqual -Current $info.Mode -Target $target)
    $stopRunning = $Step.stop -and $info.Running
    if ($stopRunning -and $info.Mode -eq 'disabled') {
        return [pscustomobject]@{ Status = 'skip'; Message = 'запуск службы уже отключён; остановится при перезагрузке'; Failed = 0 }
    }
    if (-not $changeMode -and -not $stopRunning) {
        return [pscustomobject]@{ Status = 'ok'; Message = 'уже так'; Failed = 0 }
    }
    if (-not $Run) {
        return [pscustomobject]@{ Status = 'dry'; Message = ('служба {0}: {1} -> {2}' -f $name, $info.Mode, $target); Failed = 0 }
    }

    try {
        if ($changeMode) {
            if ($Journal) {
                Add-PckitCommandTracked -Journal $Journal -Undo ('sc config "{0}" start= {1}' -f $name, $info.Mode) -Note ('служба {0}' -f $name) `
                    -Probe ('service:' + $name) -Previous $info.Mode -Expected $target
            }
            Invoke-PckitNative { & sc.exe config $name start= $target } | Out-Null
            if ($LASTEXITCODE -ne 0) {
                return [pscustomobject]@{ Status = 'fail'; Message = ('sc код {0}' -f $LASTEXITCODE); Failed = 1 }
            }
        }
        if ($stopRunning) {
            if ($Journal) {
                Add-PckitCommandTracked -Journal $Journal -Undo ('net start "{0}"' -f $name) -Note ('служба {0}: запустить' -f $name) `
                    -Probe ('run:' + $name) -Previous 'running' -Expected 'stopped'
            }
            Stop-Service -Name $name -ErrorAction Stop
        }
        return [pscustomobject]@{ Status = 'ok'; Message = ''; Failed = 0 }
    } catch {
        return [pscustomobject]@{ Status = 'fail'; Message = $_.Exception.Message; Failed = 1 }
    }
}

function Invoke-PckitStepTask {
    param($Step, $Journal, [switch]$Run)

    $path = [string]$Step.path
    $t = Get-PckitTaskByPath -Path $path
    if (-not $t) { return [pscustomobject]@{ Status = 'skip'; Message = 'задачи нет'; Failed = 0 } }
    if ([string]$t.State -eq 'Disabled') { return [pscustomobject]@{ Status = 'ok'; Message = 'уже так'; Failed = 0 } }
    if (-not $Run) { return [pscustomobject]@{ Status = 'dry'; Message = ('отключить задачу {0}' -f $path); Failed = 0 } }

    try {
        if ($Journal) {
            Add-PckitCommandTracked -Journal $Journal -Undo ('schtasks /Change /TN "{0}" /ENABLE' -f $path) -Note ('задача {0}' -f $t.TaskName) `
                -Probe ('task:' + $path) -Previous 'enabled' -Expected 'disabled'
        }
        Disable-ScheduledTask -TaskPath $t.TaskPath -TaskName $t.TaskName -ErrorAction Stop | Out-Null
        return [pscustomobject]@{ Status = 'ok'; Message = ''; Failed = 0 }
    } catch {
        return [pscustomobject]@{ Status = 'fail'; Message = $_.Exception.Message; Failed = 1 }
    }
}

function Invoke-PckitStepPowercfg {
    param($Step, $Journal, [switch]$Run)

    $sub = [string]$Step.subgroup
    $set = [string]$Step.setting
    $val = [int64]$Step.value
    $scheme = Get-PckitActivePowerPlan
    $prev = Get-PckitPowerSetting -Scheme $scheme -Subgroup $sub -Setting $set
    if (-not $prev) { return [pscustomobject]@{ Status = 'skip'; Message = 'настройки нет в этой системе'; Failed = 0 } }
    if ($prev.Ac -eq $val -and $prev.Dc -eq $val) { return [pscustomobject]@{ Status = 'ok'; Message = 'уже так'; Failed = 0 } }
    if (-not $Run) { return [pscustomobject]@{ Status = 'dry'; Message = ('powercfg {0} = {1} (от сети и от батареи)' -f $set, $val); Failed = 0 } }

    try {
        if ($Journal) {
            # scheme_current: применить значения, не переключая схему (иначе откат снова включал бы «максимальную»)
            $undo = 'powercfg /setacvalueindex {0} {1} {2} {3} && powercfg /setdcvalueindex {0} {1} {2} {4} && powercfg /setactive scheme_current' -f $scheme, $sub, $set, $prev.Ac, $prev.Dc
            Add-PckitCommandTracked -Journal $Journal -Undo $undo -Note 'настройка схемы питания' `
                -Probe ('power:{0}|{1}|{2}' -f $scheme, $sub, $set) -Previous ('{0},{1}' -f $prev.Ac, $prev.Dc) -Expected ('{0},{0}' -f $val)
        }
        Invoke-PckitNative { & powercfg /setacvalueindex $scheme $sub $set $val } | Out-Null
        if ($LASTEXITCODE -ne 0) { return [pscustomobject]@{ Status = 'fail'; Message = ('powercfg код {0}' -f $LASTEXITCODE); Failed = 1 } }
        Invoke-PckitNative { & powercfg /setdcvalueindex $scheme $sub $set $val } | Out-Null
        if ($LASTEXITCODE -ne 0) { return [pscustomobject]@{ Status = 'fail'; Message = ('powercfg код {0}' -f $LASTEXITCODE); Failed = 1 } }
        Invoke-PckitNative { & powercfg /setactive $scheme } | Out-Null
        if ($LASTEXITCODE -ne 0) { return [pscustomobject]@{ Status = 'fail'; Message = ('powercfg код {0}' -f $LASTEXITCODE); Failed = 1 } }
        return [pscustomobject]@{ Status = 'ok'; Message = ''; Failed = 0 }
    } catch {
        return [pscustomobject]@{ Status = 'fail'; Message = $_.Exception.Message; Failed = 1 }
    }
}

function Invoke-PckitStepHibernate {
    param($Step, $Journal, [switch]$Run)

    $was = Get-PckitHibernateEnabled
    if (-not $was) { return [pscustomobject]@{ Status = 'ok'; Message = 'уже так'; Failed = 0 } }
    if (-not $Run) { return [pscustomobject]@{ Status = 'dry'; Message = 'powercfg /hibernate off'; Failed = 0 } }

    try {
        if ($Journal) {
            Add-PckitCommandTracked -Journal $Journal -Undo 'powercfg /hibernate on' -Note 'гибернация' -Probe 'hibernate' -Previous 'on' -Expected 'off'
        }
        Invoke-PckitNative { & powercfg /hibernate off } | Out-Null
        if ($LASTEXITCODE -ne 0) { return [pscustomobject]@{ Status = 'fail'; Message = ('powercfg код {0}' -f $LASTEXITCODE); Failed = 1 } }
        return [pscustomobject]@{ Status = 'ok'; Message = ''; Failed = 0 }
    } catch {
        return [pscustomobject]@{ Status = 'fail'; Message = $_.Exception.Message; Failed = 1 }
    }
}

# devreg: одно значение реестра на всех подходящих устройствах этого ПК.
# target: display (ключ драйвера видеокарты, vendor), net (ключ драйвера физической сетевой карты),
#         tcpif (TCP-параметры интерфейса физической карты), pcidisplay (Enum\PCI видеокарты + sub),
#         pcinet (Enum\PCI физической сетевой карты + sub; только PCI-карты, USB и виртуальные пропускаются).
# ndi: true — писать только если драйвер сетевой карты знает такой параметр (Ndi\Params\<name>).
function Get-PckitDisplayDevices {
    if ($PckitReadInventory -and $PckitReadInventory.ContainsKey('display')) { return $PckitReadInventory.display }
    $devices = @(Get-PnpDevice -Class Display -PresentOnly -ErrorAction Stop | Where-Object { $_.InstanceId })
    if ($null -ne $PckitReadInventory) { $PckitReadInventory.display = $devices }
    return $devices
}

function Get-PckitDevRegTargets {
    param($Step)

    $paths = New-Object System.Collections.ArrayList
    $physical = @()
    if ([string]$Step.target -in 'net', 'tcpif', 'pcinet') {
        if ($PckitReadInventory -and $PckitReadInventory.ContainsKey('physical')) { $physical = $PckitReadInventory.physical }
        else {
            try {
                $physical = @(Get-NetAdapter -Physical -ErrorAction Stop)
                if ($null -ne $PckitReadInventory) { $PckitReadInventory.physical = $physical }
            } catch { $physical = @() }
        }
    }
    switch ([string]$Step.target) {
        'display' {
            try { $devices = @(Get-PckitDisplayDevices) }
            catch { break }
            foreach ($d in $devices) {
                $key = 'driver:' + $d.InstanceId
                if ($PckitReadInventory -and $PckitReadInventory.ContainsKey($key)) { $driver = $PckitReadInventory[$key] }
                else {
                    try {
                        $driver = Get-PnpDeviceProperty -InstanceId $d.InstanceId -KeyName 'DEVPKEY_Device_Driver' -ErrorAction Stop
                        if ($null -ne $PckitReadInventory) { $PckitReadInventory[$key] = $driver }
                    } catch { continue }
                }
                if ([string]$driver.Data -notmatch '^\{4d36e968-e325-11ce-bfc1-08002be10318\}\\\d{4}$') { continue }
                $path = 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\' + $driver.Data
                $p = Get-ItemProperty -LiteralPath $path -ErrorAction SilentlyContinue
                if (-not $p) { continue }
                if ($Step.vendor -and ([string]$p.ProviderName + ' ' + [string]$p.DriverDesc) -notmatch [regex]::Escape([string]$Step.vendor)) { continue }
                if ($paths -notcontains $path) { [void]$paths.Add($path) }
            }
        }
        'net' {
            $cls = 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}'
            $guids = @($physical | ForEach-Object { ([string]$_.InterfaceGuid).Trim('{}') })
            foreach ($k in @(Get-ChildItem -LiteralPath $cls -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -match '^\d{4}$' })) {
                $id = [string](Get-ItemProperty -LiteralPath $k.PSPath -Name NetCfgInstanceId -ErrorAction SilentlyContinue).NetCfgInstanceId
                if (-not $id -or $guids -notcontains $id.Trim('{}')) { continue }
                $base = '{0}\{1}' -f $cls, $k.PSChildName
                if ($Step.ndi) {
                    $paramPath = '{0}\Ndi\Params\{1}' -f $base, [string]$Step.name
                    if (-not (Test-Path -LiteralPath $paramPath)) { continue }
                    $enumPath = Join-Path $paramPath 'enum'
                    if ($null -ne $Step.value -and (Test-Path -LiteralPath $enumPath) -and -not (Test-PckitRegValue -Path $enumPath -Name ([string]$Step.value))) { continue }
                }
                [void]$paths.Add($base)
            }
        }
        'tcpif' {
            foreach ($a in $physical) {
                $guid = [guid]::Empty
                if (-not [guid]::TryParse([string]$a.InterfaceGuid, [ref]$guid)) { continue }
                $p = 'HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{0}' -f $guid.ToString('B')
                if (Test-Path -LiteralPath $p) { [void]$paths.Add($p) }
            }
        }
        'pcidisplay' {
            $devs = @()
            try { $devs = @(Get-PckitDisplayDevices | Where-Object { $_.InstanceId -like 'PCI\*' }) } catch { $devs = @() }
            foreach ($d in $devs) {
                if ($Step.vendor -and ([string]$d.Manufacturer + ' ' + [string]$d.FriendlyName) -notmatch [regex]::Escape([string]$Step.vendor)) { continue }
                [void]$paths.Add(('HKLM:\SYSTEM\CurrentControlSet\Enum\{0}\Device Parameters' -f $d.InstanceId))
            }
        }
        'pcinet' {
            foreach ($a in $physical) {
                $id = [string]$a.PnPDeviceID
                if (-not $id -or $id -notlike 'PCI\*') { continue }
                # только проводные карты: у части Wi-Fi-драйверов MSI ломает беспроводную сеть
                if (([string]$a.PhysicalMediaType -match '802\.11|Wireless') -or ([string]$a.NdisPhysicalMedium -eq '9')) { continue }
                $p = 'HKLM:\SYSTEM\CurrentControlSet\Enum\{0}\Device Parameters' -f $id
                if ($paths -notcontains $p) { [void]$paths.Add($p) }
            }
        }
    }
    if ($Step.sub) {
        return @($paths | ForEach-Object { '{0}\{1}' -f $_, [string]$Step.sub })
    }
    return $paths.ToArray()
}

function Invoke-PckitStepDevReg {
    param($Step, $Journal, [switch]$Run)

    $targets = @(Get-PckitDevRegTargets -Step $Step)
    if ($targets.Count -eq 0) { return [pscustomobject]@{ Status = 'skip'; Message = 'нет подходящих устройств'; Failed = 0 } }
    $type = if ($Step.valueType) { [string]$Step.valueType } else { 'DWord' }
    $value = $Step.value
    if ($type -eq 'Binary') { $value = ConvertTo-PckitByteArray -Value $Step.value }
    if (-not $Run) {
        return [pscustomobject]@{ Status = 'dry'; Message = ('{0} = {1} ({2} шт.)' -f $Step.name, $Step.value, $targets.Count); Failed = 0 }
    }
    $failed = 0
    $msgs = New-Object System.Collections.ArrayList
    foreach ($p in $targets) {
        try { Add-PckitRegTracked -Journal $Journal -Path $p -Name ([string]$Step.name) -Value $value -Type $type }
        catch { $failed++; [void]$msgs.Add($_.Exception.Message) }
    }
    if ($failed -gt 0) { return [pscustomobject]@{ Status = 'fail'; Message = ($msgs -join '; '); Failed = $failed } }
    return [pscustomobject]@{ Status = 'ok'; Message = ''; Failed = 0 }
}

function Test-PckitVerifyDevReg {
    param($Verify)
    $targets = @(Get-PckitDevRegTargets -Step $Verify)
    if ($targets.Count -eq 0) { return [pscustomobject]@{ Ok = $false; NotApplicable = $true; Detail = 'нет подходящих устройств' } }
    $kind = if ($Verify.valueType) { [string]$Verify.valueType } else { 'DWord' }
    $bad = 0
    foreach ($p in $targets) {
        $s = Get-PckitRegState -Path $p -Name ([string]$Verify.name)
        if (-not (Test-PckitRegMatch -State $s -Expected $Verify.value -Kind $kind)) { $bad++ }
    }
    return [pscustomobject]@{ Ok = ($bad -eq 0); Partial = ($bad -gt 0 -and $bad -lt $targets.Count); Detail = ('{0}: {1} из {2} устройств' -f $Verify.name, ($targets.Count - $bad), $targets.Count) }
}

function Invoke-PckitStepNetPower {
    param($Step, $Journal, [switch]$Run)

    $adapters = @(Get-PckitNetPowerAdapters)
    if (-not $adapters.Count) { return [pscustomobject]@{ Status = 'skip'; Message = 'нет адаптеров с доступной настройкой питания'; Failed = 0 } }
    $todo = @($adapters | Where-Object { $_.Allow -eq 'Enabled' })
    if ($todo.Count -eq 0) { return [pscustomobject]@{ Status = 'ok'; Message = 'уже так'; Failed = 0 } }
    if (-not $Run) {
        return [pscustomobject]@{ Status = 'dry'; Message = ('не отключать для экономии: {0}' -f ((@($todo | ForEach-Object { $_.Name })) -join ', ')); Failed = 0 }
    }

    $failed = 0
    $msgs = New-Object System.Collections.ArrayList
    foreach ($a in $todo) {
        try {
            if ($a.Wmi) {
                # без -f: фигурные скобки скрипта сломали бы форматирование
                $cmd = "Get-CimInstance -Namespace 'root\wmi' -ClassName MSPower_DeviceEnable | Where-Object { `$_.InstanceName -eq '" + ([string]$a.Wmi.InstanceName).Replace("'", "''") + "' } | Set-CimInstance -Property @{ Enable = `$true }"
            } else {
                $cmd = "Set-NetAdapterPowerManagement -Name '{0}' -AllowComputerToTurnOffDevice Enabled" -f $a.Name.Replace("'", "''")
            }
            if ($Journal) {
                $b64 = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($cmd))
                Add-PckitCommandTracked -Journal $Journal -Undo ('powershell -NoProfile -NonInteractive -EncodedCommand {0}' -f $b64) -Note ('сетевая карта {0}' -f $a.Name) `
                    -Probe ('netpower:' + $a.Name) -Previous 'Enabled' -Expected 'Disabled'
            }
            if ($a.Wmi) { Set-CimInstance -InputObject $a.Wmi -Property @{ Enable = $false } -ErrorAction Stop }
            else { Set-NetAdapterPowerManagement -Name $a.Name -AllowComputerToTurnOffDevice Disabled -ErrorAction Stop }
        } catch {
            $failed++; [void]$msgs.Add(('{0}: {1}' -f $a.Name, $_.Exception.Message))
        }
    }
    if ($failed -gt 0) { return [pscustomobject]@{ Status = 'fail'; Message = ($msgs -join '; '); Failed = $failed } }
    return [pscustomobject]@{ Status = 'ok'; Message = ''; Failed = 0 }
}

function Invoke-PckitAction {
    param(
        $Action,
        $Journal,
        [switch]$Run
    )

    $results = New-Object System.Collections.ArrayList
    $failed = 0

    $gate = $null
    if ($Action.myth) {
        $gate = 'информационная карточка: применить нельзя'
    } elseif ($Action.retired) {
        $gate = 'больше не предлагается: пользы в играх не подтвердилось. Вернуть прежнее значение можно в «Истории»'
    } elseif (-not (Test-PckitActionSupported -Action $Action)) {
        $gate = 'не для этой версии Windows'
    } else {
        $nf = Get-PckitActionNotFitReason -Action $Action
        if ($nf) { $gate = ('не подходит этому ПК: {0}' -f $nf) }
    }
    if ($gate) {
        [void]$results.Add([pscustomobject]@{ Step = [pscustomobject]@{ type = 'skip' }; Status = 'skip'; Message = $gate })
        return [pscustomobject]@{ Action = $Action; Results = $results.ToArray(); Failed = 0; Run = [bool]$Run }
    }

    foreach ($step in @($Action.steps)) {
        if (-not $step) { continue }
        $status = 'dry'
        $msg = ''

        switch ([string]$step.type) {
            'reg' {
                $path = [string]$step.path
                $name = [string]$step.name
                $value = $step.value
                $type = if ($step.valueType) { [string]$step.valueType } else { 'DWord' }
                if ($type -eq 'Binary') { $value = ConvertTo-PckitByteArray -Value $step.value }
                if ($Run) {
                    try {
                        Add-PckitRegTracked -Journal $Journal -Path $path -Name $name -Value $value -Type $type
                        $status = 'ok'
                    } catch {
                        $status = 'fail'; $failed++; $msg = Format-PckitRegError -Err $_ -Path $path
                    }
                } else {
                    $msg = ('{0} = {1}' -f $name, (@($value) -join ','))
                }
            }
            { $_ -in 'nvidia', 'cs2cfg', 'cs2launch', 'workgpu' } {
                $r = switch ([string]$step.type) {
                    'workgpu'   { Invoke-PckitStepWorkGpu -Step $step -Journal $Journal -Run:$Run }
                    'nvidia'    { Invoke-PckitStepNvidia -Step $step -Journal $Journal -Run:$Run }
                    'cs2cfg'    { Invoke-PckitStepCs2Cfg -Step $step -Journal $Journal -Run:$Run }
                    'cs2launch' { Invoke-PckitStepCs2Launch -Step $step -Journal $Journal -Run:$Run }
                }
                $status = $r.Status; $msg = $r.Message; $failed += $r.Failed
            }
            'regkv' {
                $path = [string]$step.path
                $name = Expand-PckitActionText -Text ([string]$step.name)
                $key = [string]$step.key
                $kvValue = [string]$step.value
                $curText = ''
                if ($null -ne $name) {
                    $cur = Get-PckitRegState -Path $path -Name $name
                    if ($cur.Exists) { $curText = [string]$cur.Value }
                }
                $newText = Set-PckitKvValue -Text $curText -Key $key -Value $kvValue
                if ($null -eq $name) {
                    $status = 'skip'; $msg = $(if ([string]$step.name -match 'dotaexe') { 'Dota 2 не найдена' } else { 'CS2 не найдена' })
                } elseif ($Run) {
                    try {
                        Add-PckitRegTracked -Journal $Journal -Path $path -Name $name -Value $newText -Type 'String' -Field $key
                        $status = 'ok'
                    } catch {
                        $status = 'fail'; $failed++; $msg = $_.Exception.Message
                    }
                } else {
                    $msg = ('{0}: {1}={2}' -f $name, $key, $kvValue)
                }
            }
            'service' {
                $r = Invoke-PckitStepService -Step $step -Journal $Journal -Run:$Run
                $status = $r.Status; $msg = $r.Message; $failed += $r.Failed
            }
            'task' {
                $r = Invoke-PckitStepTask -Step $step -Journal $Journal -Run:$Run
                $status = $r.Status; $msg = $r.Message; $failed += $r.Failed
            }
            'powercfg' {
                $r = Invoke-PckitStepPowercfg -Step $step -Journal $Journal -Run:$Run
                $status = $r.Status; $msg = $r.Message; $failed += $r.Failed
            }
            'hibernate' {
                $r = Invoke-PckitStepHibernate -Step $step -Journal $Journal -Run:$Run
                $status = $r.Status; $msg = $r.Message; $failed += $r.Failed
            }
            'devreg' {
                $r = Invoke-PckitStepDevReg -Step $step -Journal $Journal -Run:$Run
                $status = $r.Status; $msg = $r.Message; $failed += $r.Failed
            }
            'netpower' {
                $r = Invoke-PckitStepNetPower -Step $step -Journal $Journal -Run:$Run
                $status = $r.Status; $msg = $r.Message; $failed += $r.Failed
            }
            'powerplan' {
                if ($Run) {
                    try {
                        $prev = Get-PckitActivePowerPlan
                        if (-not $prev) { throw 'не удалось определить текущую схему питания' }
                        if ($prev -notin $script:PckitPerformancePowerPlans) {
                            if ($Journal) {
                                Add-PckitCommandTracked -Journal $Journal -Undo ('powercfg /setactive {0}' -f $prev) -Note 'схема электропитания' -Probe 'plan' -Previous $prev -Expected 'performance'
                            }
                            $ultimate, $high, $own = $script:PckitPerformancePowerPlans
                            Invoke-PckitNative { & powercfg /setactive $ultimate } | Out-Null
                            if ($LASTEXITCODE -ne 0) { Invoke-PckitNative { & powercfg /setactive $high } | Out-Null }
                            if ($LASTEXITCODE -ne 0) {
                                # на части ПК Windows прячет обе схемы: создаём свою копию; откат вернёт прежнюю и удалит копию
                                if ($Journal) {
                                    Add-PckitCommandTracked -Journal $Journal -Undo ('powercfg /setactive {0} && (powercfg /delete {1} & exit /b 0)' -f $prev, $own) -Note 'схема электропитания Nolagi' -Probe 'plan' -Previous $prev -Expected 'performance'
                                }
                                Invoke-PckitNative { & powercfg /duplicatescheme $ultimate $own } | Out-Null
                                Invoke-PckitNative { & powercfg /setactive $own } | Out-Null
                            }
                            if ($LASTEXITCODE -ne 0) { throw 'Windows не даёт включить схему высокой производительности на этом ПК (так бывает на ноутбуках с современным режимом сна)' }
                        }
                        $status = 'ok'
                    } catch {
                        $status = 'fail'; $failed++; $msg = $_.Exception.Message
                    }
                } else {
                    $msg = 'powercfg /setactive <максимальная производительность>'
                }
            }
            default {
                $status = 'skip'; $msg = ('неизвестный шаг: {0}' -f $step.type)
            }
        }
        if ($Run -and $Journal) {
            try { Confirm-PckitNewEntries -Journal $Journal }
            catch { $status = 'fail'; $failed++; $msg = $_.Exception.Message }
        }
        [void]$results.Add([pscustomobject]@{ Step = $step; Status = $status; Message = $msg })
    }

    return [pscustomobject]@{
        Action  = $Action
        Results = $results.ToArray()
        Failed  = $failed
        Run     = [bool]$Run
    }
}

# действия со схемой питания идут первыми, иначе powercfg-шаги лягут на старую схему
function Sort-PckitActionsPowerFirst {
    param([object[]]$Actions)

    $first = New-Object System.Collections.ArrayList
    $rest = New-Object System.Collections.ArrayList
    foreach ($a in @($Actions)) {
        $hasPlan = $false
        foreach ($s in @($a.steps)) { if ($s -and [string]$s.type -eq 'powerplan') { $hasPlan = $true; break } }
        if ($hasPlan) { [void]$first.Add($a) } else { [void]$rest.Add($a) }
    }
    return , @(@($first.ToArray()) + @($rest.ToArray()))
}

function Invoke-PckitActions {
    param(
        [object[]]$Actions,
        [switch]$Run
    )

    $journal = Read-PckitJournal
    $results = New-Object System.Collections.ArrayList
    $i = 0
    # граница партии: всё, что запишется в журнал с этого момента, можно откатить отдельно
    $since = (Get-Date).ToString('yyyy-MM-ddTHH:mm:ss.fffffff')
    $countBefore = Get-PckitJournalCount -Journal $journal
    $ordered = Sort-PckitActionsPowerFirst -Actions $Actions
    $total = @($ordered).Count

    $script:PckitBatchSince = $since
    # окно применяет весь список одной операцией и задаёт номер само; отдельный вызов — отдельная операция
    $ownOperation = -not $script:PckitOperationId
    if ($ownOperation) { $script:PckitOperationId = New-PckitOperationId }
    $script:PckitUnverified = @()
    try {
        foreach ($action in $ordered) {
            $i++
            Write-Progress -Activity 'Применение настроек' -Status $action.title -PercentComplete (($i / $total) * 100)
            $script:PckitCurrentAct = [string]$action.id
            $script:PckitCurrentTitle = [string](Expand-PckitActionText -Action $action -Text ([string]$action.title))
            [void]$results.Add((Invoke-PckitAction -Action $action -Journal $journal -Run:$Run))
        }
    } finally {
        $script:PckitCurrentAct = $null
        $script:PckitCurrentTitle = $null
        $script:PckitBatchSince = $null
        if ($ownOperation) { $script:PckitOperationId = $null }
        Write-Progress -Activity 'Применение настроек' -Completed
    }

    $journalPath = $null
    if ($Run -and -not (Test-PckitJournalEmpty -Journal $journal)) {
        $journalPath = Join-Path (Get-PckitStateRoot) 'undo.json'
        # партию запоминаем, только если она что-то записала — иначе «откатить последнее» указывало бы в пустоту
        if ((Get-PckitJournalCount -Journal $journal) -gt $countBefore) {
            try { Save-PckitLastBatch -Since $since -Ids @($ordered | ForEach-Object { [string]$_.id }) } catch { }
        }
    }

    $failed = 0
    foreach ($r in $results) { $failed += $r.Failed }

    return [pscustomobject]@{
        Results     = $results.ToArray()
        Failed      = $failed
        JournalPath = $journalPath
        Run         = [bool]$Run
    }
}

function Get-PckitActionSummary {
    param($Action)

    $steps = 0
    foreach ($s in @($Action.steps)) { if ($s) { $steps++ } }
    return [pscustomobject]@{
        Id      = [string]$Action.id
        Title   = [string]$Action.title
        Group   = [string]$Action.group
        What    = [string]$Action.what
        Effect  = [string]$Action.effect
        Level   = [string]$Action.effectLevel
        Risk    = [string]$Action.risk
        Steps   = $steps
        Expert  = [bool]$Action.expert
        Myth    = [bool]$Action.myth
        MinBuild = if ($Action.minBuild) { [int]$Action.minBuild } else { 0 }
        Note    = [string]$Action.note
    }
}

# умный подбор, железо, CS2 (используются шагами и проверками выше)
. (Join-Path $PSScriptRoot 'Hardware.ps1')
. (Join-Path $PSScriptRoot 'Cs2.ps1')
. (Join-Path $PSScriptRoot 'Smart.ps1')
. (Join-Path $PSScriptRoot 'Driver.ps1')
. (Join-Path $PSScriptRoot 'Work.ps1')
