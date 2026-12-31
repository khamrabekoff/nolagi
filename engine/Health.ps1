#Requires -Version 5.1
# pckit engine | health: read-only diagnostics for the "Отчёт" tab
# (ported in spirit from CleanPC 2.1 item 1: показать, что не так, ничего не меняя)

function New-PckitFinding {
    param(
        [ValidateSet('bad', 'warn', 'info', 'ok', 'error', 'unknown')][string]$Severity,
        [string]$Title,
        [string]$Detail,
        [string]$FixAction = '',
        [string]$Hint = '',
        [string]$Link = ''
    )
    return [pscustomobject]@{
        Severity  = $Severity
        Outcome   = $(if ($Severity -in 'warn','bad') { 'issue' } elseif ($Severity -eq 'info') { 'unknown' } else { $Severity })
        Title     = $Title
        Detail    = $Detail
        FixAction = $FixAction
        Hint      = $Hint
        Link      = $Link
    }
}

function Get-PckitMachineSummary {
    $summary = [ordered]@{}

    try {
        $cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
        $summary.Cpu = ('{0} · {1} ядер / {2} потоков' -f $cpu.Name.Trim(), $cpu.NumberOfCores, $cpu.NumberOfLogicalProcessors)
    } catch { $summary.Cpu = 'не определено' }

    try {
        $modules = @(Get-CimInstance Win32_PhysicalMemory)
        $total = ($modules | Measure-Object -Property Capacity -Sum).Sum / 1GB
        $sizes = ($modules | ForEach-Object { [math]::Round($_.Capacity / 1GB) }) -join '+'
        $speeds = ($modules | ForEach-Object { $_.Speed } | Sort-Object -Unique) -join '/'
        $summary.Ram = ('{0:N0} ГБ ({1} планки: {2}; {3} МГц)' -f $total, $modules.Count, $sizes, $speeds)
        $summary.RamModules = $modules.Count
        # объём по каналам из подписи слота: «P0 CHANNEL A», «ChannelB-DIMM0», «DIMM_A1» …
        $channels = @{}
        foreach ($m in $modules) {
            $label = ('{0} {1}' -f $m.BankLabel, $m.DeviceLocator)
            $ch = $null
            if ($label -match '(?i)channel\s*([A-H])\b') { $ch = $matches[1].ToUpper() }
            elseif ($label -match '(?i)\bDIMM[_\s]?([A-H])\d') { $ch = $matches[1].ToUpper() }
            if (-not $ch) { $channels = $null; break }
            if (-not $channels.ContainsKey($ch)) { $channels[$ch] = 0 }
            $channels[$ch] += [math]::Round($m.Capacity / 1GB)
        }
        $summary.RamChannels = $channels
        $summary.RamSpeeds = @($modules | ForEach-Object { $_.Speed } | Sort-Object -Unique)
    } catch { $summary.Ram = 'не определено'; $summary.RamModules = 0 }

    try {
        $gpus = @(Get-CimInstance Win32_VideoController)
        $main = $gpus | Sort-Object -Property AdapterRAM -Descending | Select-Object -First 1
        $summary.Gpu = ('{0} · драйвер {1} от {2}' -f $main.Name, $main.DriverVersion,
            $(if ($main.DriverDate) { ([datetime]$main.DriverDate).ToString('dd.MM.yyyy') } else { '—' }))
        $summary.GpuDriverDate = $main.DriverDate
        $summary.GpuName = $main.Name
    } catch { $summary.Gpu = 'не определено'; $summary.GpuDriverDate = $null }

    try {
        $os = Get-CimInstance Win32_OperatingSystem
        $summary.Os = ('{0} · build {1}' -f $os.Caption, $os.BuildNumber)
        $summary.Uptime = ('{0:N0} ч' -f ((Get-Date) - $os.LastBootUpTime).TotalHours)
    } catch { $summary.Os = 'не определено' }

    try {
        $summary.DiskFreePercent = $null
        $sys = Get-PSDrive -Name ($env:SystemDrive.Substring(0, 1)) -ErrorAction Stop
        if ($sys -and $null -ne $sys.Free -and $null -ne $sys.Used -and ($sys.Free + $sys.Used) -gt 0) {
            $summary.Disk = ('{0}: свободно {1:N1} ГБ из {2:N0} ГБ' -f $env:SystemDrive.Substring(0, 1),
                ($sys.Free / 1GB), (($sys.Free + $sys.Used) / 1GB))
            $summary.DiskFreePercent = [math]::Round(($sys.Free / ($sys.Free + $sys.Used)) * 100, 1)
        }
    } catch { $summary.Disk = 'не определено'; $summary.DiskFreePercent = $null; $summary.DiskError = $true }

    return [pscustomobject]$summary
}


function Get-PckitResizableBar {
    # $null = не NVIDIA или nvidia-smi нет; иначе { Gpu, Bar1Mb, Enabled, Supported }
    $smi = Join-Path $env:windir 'System32\nvidia-smi.exe'
    if (-not (Test-Path -LiteralPath $smi)) { return $null }
    try {
        $name = (Invoke-PckitNative { & $smi --query-gpu=name --format=csv,noheader } | Select-Object -First 1)
        $text = (Invoke-PckitNative { & $smi -q -d MEMORY }) -join "`n"
    } catch { return $null }
    if ($LASTEXITCODE -ne 0 -or -not $text) { return $null }
    $m = [regex]::Match($text, 'BAR1 Memory Usage\s+Total\s*:\s*(\d+)\s*MiB')
    if (-not $m.Success) { return $null }
    $bar1 = [int]$m.Groups[1].Value
    $name = ([string]$name).Trim()
    return [pscustomobject]@{
        Gpu       = $name
        Bar1Mb    = $bar1
        Enabled   = ($bar1 -gt 256)
        # ReBar есть у GeForce RTX 30-й серии и новее (RTX 20 и GTX его не поддерживают)
        Supported = ($name -match 'RTX\s*[3-9]\d{3}\b')
    }
}

# ---- Здоровье дисков (SMART): сбор данных. Только чтение; без админа данных меньше. Ошибка -> пусто.
# Возвращает { Disks = [ { Name, Health, Operational, MediaType, SizeGb, Wear, Temp, ReadErrors } ], PredictFailure = $bool }
function Get-PckitDiskHealthData {
    $disks = New-Object System.Collections.ArrayList
    $failed = $false
    $predict = $false
    try {
        foreach ($pd in @(Get-PhysicalDisk -ErrorAction Stop)) {
            $rel = $null
            try { $rel = $pd | Get-StorageReliabilityCounter -ErrorAction Stop } catch { $rel = $null }
            $wear = $null; $temp = $null; $rerr = $null
            if ($rel) {
                if ($null -ne $rel.Wear) { $wear = [int]$rel.Wear }
                if ($null -ne $rel.Temperature -and [int]$rel.Temperature -gt 0) { $temp = [int]$rel.Temperature }
                if ($null -ne $rel.ReadErrorsUncorrected) { $rerr = [int64]$rel.ReadErrorsUncorrected }
            }
            [void]$disks.Add([pscustomobject]@{
                    Name        = ([string]$pd.FriendlyName).Trim()
                    Health      = [string]$pd.HealthStatus
                    Operational = (@($pd.OperationalStatus) -join ', ')
                    MediaType   = [string]$pd.MediaType
                    SizeGb      = [math]::Round([double]$pd.Size / 1GB)
                    Wear        = $wear
                    Temp        = $temp
                    ReadErrors  = $rerr
                })
        }
    } catch { $failed = $true }
    try {
        $fp = @(Get-CimInstance -Namespace 'root\wmi' -ClassName MSStorageDriver_FailurePredictStatus -ErrorAction Stop)
        if (@($fp | Where-Object { $_.PredictFailure }).Count -gt 0) { $predict = $true }
    } catch { $predict = $false }
    return [pscustomobject]@{ Failed = $failed; Disks = $disks.ToArray(); PredictFailure = $predict }
}

# ---- Здоровье дисков: выводы по собранным данным (чистая функция, без обращения к системе)
function Get-PckitDiskHealthFindings {
    param($Data)

    $out = New-Object System.Collections.ArrayList
    try {
        $disks = @($Data.Disks | Where-Object { $_ })
        if ($Data.Failed) { [void]$out.Add((New-PckitFinding -Severity error -Title 'Состояние дисков' -Hint 'Повторите проверку.')) }
        elseif (-not $disks.Count -and -not $Data.PredictFailure) { return New-PckitFinding -Severity unknown -Title 'Состояние дисков' }
        elseif (@($disks | Where-Object { $_.Health -notin 'Healthy','Warning','Unhealthy' }).Count) {
            [void]$out.Add((New-PckitFinding -Severity unknown -Title 'Не все диски сообщили о своём состоянии'))
        }
        $advice = 'Сохраните важные файлы (сделайте копию на другой диск или в облако) и замените диск, пока он не отказал.'
        $problems = 0
        $badNames = New-Object System.Collections.ArrayList

        foreach ($d in $disks) {
            $label = if ($d.Name) { [string]$d.Name } else { 'без названия' }
            if ([string]$d.Health -eq 'Unhealthy') {
                $problems++; [void]$badNames.Add($label)
                [void]$out.Add((New-PckitFinding -Severity 'bad' -Title ('Диск {0} может скоро отказать' -f $label) `
                            -Detail 'Windows считает состояние диска неисправным (SMART).' -Hint $advice))
                continue
            }
            $isSsd = ([string]$d.MediaType -eq 'SSD')
            if ($null -ne $d.Wear -and $d.Wear -ge 80 -and $isSsd) {
                $problems++
                [void]$out.Add((New-PckitFinding -Severity 'warn' -Title ('SSD {0} изношен на {1}%' -f $label, $d.Wear) `
                            -Detail 'Ресурс записи SSD почти выработан: диск может начать сбоить.' `
                            -Hint 'Сделайте резервную копию важных файлов и подумайте о замене диска.'))
            }
            elseif ([string]$d.Health -eq 'Warning') {
                $problems++
                [void]$out.Add((New-PckitFinding -Severity 'warn' -Title ('Диск {0}: есть предупреждение SMART' -f $label) `
                            -Detail 'Windows видит у диска признаки износа или ошибок.' `
                            -Hint 'Сделайте резервную копию важных файлов и следите за состоянием диска.'))
            }
            if ($null -ne $d.Temp -and $d.Temp -ge 60) {
                $problems++
                [void]$out.Add((New-PckitFinding -Severity 'warn' -Title ('Диск {0} горячий: {1} °C' -f $label, $d.Temp) `
                            -Detail 'Выше 60 °C диск быстрее изнашивается и может сбрасывать скорость.' `
                            -Hint 'Проверьте обдув корпуса и радиатор на M.2-диске.'))
            }
        }

        if ($Data.PredictFailure -and $badNames.Count -eq 0) {
            $problems++
            [void]$out.Add((New-PckitFinding -Severity 'bad' -Title 'Диск может скоро отказать' `
                        -Detail 'SMART предсказывает скорый отказ одного из дисков.' -Hint $advice))
        }

        if (-not $out.Count -and $problems -eq 0 -and $disks.Count -gt 0) {
            [void]$out.Add((New-PckitFinding -Severity 'ok' -Title 'Диски исправны (SMART)' `
                        -Detail ('проверено дисков: {0}' -f $disks.Count)))
        }
    } catch { [void]$out.Add((New-PckitFinding -Severity error -Title 'Состояние дисков')) }
    return $out.ToArray()
}

function Get-PckitPlanFinding {
    param([string]$Plan)
    switch (Get-PckitPlanKind $Plan) {
        'performance' { return New-PckitFinding -Severity ok -Title 'Включена производительная схема питания' }
        'unknown' { return New-PckitFinding -Severity unknown -Title 'Активная схема питания' }
        'custom' { return New-PckitFinding -Severity unknown -Title 'Своя схема питания' -Detail 'Не знаем, как она влияет на производительность.' }
        'balanced' { $name = 'Сбалансированная' }
        'saving' { $name = 'Экономия энергии' }
    }
    return New-PckitFinding -Severity warn -Title "Схема питания «$name»" -FixAction 'power.plan' -Detail 'Может ограничивать частоту процессора. Высокая производительность расходует больше энергии.'
}

function Get-PckitHealthReport {
    param([string]$ActionsDir)

    $findings = New-Object System.Collections.ArrayList
    $machine = Get-PckitMachineSummary

    foreach ($part in @('Cpu','Ram','Gpu','Os')) {
        if ($machine.$part -eq 'не определено') {
            $title = @{ Cpu='Процессор'; Ram='Память'; Gpu='Видеокарта'; Os='Версия Windows' }[$part]
            [void]$findings.Add((New-PckitFinding -Severity error -Title $title))
        }
    }
    if (-not $machine.GpuDriverDate) { [void]$findings.Add((New-PckitFinding -Severity unknown -Title 'Возраст драйвера видеокарты')) }
    if (-not $machine.RamChannels -and $machine.RamModules -ne 1) { [void]$findings.Add((New-PckitFinding -Severity unknown -Title 'Каналы памяти')) }
    # ---- RAM: каналы
    $chanKnown = ($machine.RamChannels -and $machine.RamChannels.Count -ge 1 -and $machine.RamModules -gt 1)
    if ($chanKnown) {
        $sizes = @($machine.RamChannels.Values | Sort-Object -Unique)
        $desc = (@($machine.RamChannels.Keys | Sort-Object | ForEach-Object { '{0}: {1} ГБ' -f $_, $machine.RamChannels[$_] }) -join ', ')
        if ($machine.RamChannels.Count -eq 1) {
            [void]$findings.Add((New-PckitFinding -Severity 'warn' -Title 'Вся память в одном канале' `
                        -Detail ('Планки стоят в одном канале ({0}) — это одноканальный режим, минус 5–15% fps в CS2.' -f $desc) `
                        -Hint 'Переставьте планки в слоты разных каналов (обычно A2 и B2 — смотрите инструкцию к плате).'))
        } elseif ($sizes.Count -eq 1) {
            [void]$findings.Add((New-PckitFinding -Severity 'ok' -Title 'Память в двухканальном режиме' -Detail ('Каналы поровну: {0}.' -f $desc)))
        } else {
            [void]$findings.Add((New-PckitFinding -Severity 'warn' -Title 'Каналы памяти заполнены неравномерно' `
                        -Detail ('{0}. Равная часть работает в двухканале, остаток — в одноканале.' -f $desc) `
                        -Hint 'Для полного двухканала нужен одинаковый объём в каждом канале.'))
        }
    }
    if ($machine.RamModules -gt 0 -and -not $chanKnown) {
        if ($machine.RamModules -eq 1) {
            [void]$findings.Add((New-PckitFinding -Severity 'warn' -Title 'Одна планка памяти — одноканальный режим' `
                        -Detail 'Одна планка = половина пропускной способности памяти. В CS2 это обычно минус 5–15% fps.' `
                        -Hint 'Добавьте вторую такую же планку в слоты A2/B2.'))
        }
        elseif (($machine.RamModules % 2) -eq 1) {
            [void]$findings.Add((New-PckitFinding -Severity 'warn' -Title ('Планек памяти: {0} — часть работает в одноканале' -f $machine.RamModules) `
                        -Detail 'Нечётное число планок почти всегда означает, что часть памяти идёт в одноканальном режиме.' `
                        -Hint 'Проверьте в CPU-Z: вкладка Memory, Channel. Для симметрии ставят 2 или 4 планки в A2/B2.'))
        }
    }
    if ($machine.RamModules -gt 0) {
        if (@($machine.RamSpeeds).Count -gt 1) {
            [void]$findings.Add((New-PckitFinding -Severity 'warn' -Title 'Планки памяти с разной частотой' `
                        -Detail ('Обнаружены частоты: {0} МГц. Система работает по самой медленной.' -f (@($machine.RamSpeeds) -join ', ')) `
                        -Hint 'Либо оставьте одинаковые планки, либо включите XMP и проверьте, что все держат одну частоту.'))
        }
    }

    # ---- Resizable BAR (только NVIDIA: размер BAR1 из nvidia-smi; 256 МБ = выключен)
    $rebar = Get-PckitResizableBar
    if ($rebar) {
        if ($rebar.Enabled) {
            [void]$findings.Add((New-PckitFinding -Severity 'ok' -Title 'Resizable BAR включён' -Detail ('Процессор видит всю память видеокарты: {0} МБ.' -f $rebar.Bar1Mb)))
        }
        elseif ($rebar.Supported) {
            [void]$findings.Add((New-PckitFinding -Severity 'warn' -Title 'Resizable BAR выключен' `
                        -Detail ('{0} умеет Resizable BAR, но процессор видит только {1} МБ её памяти.' -f $rebar.Gpu, $rebar.Bar1Mb) `
                        -Hint 'Включается в BIOS материнской платы: «Above 4G Decoding» и «Re-Size BAR Support» (у AMD — «Smart Access Memory»), CSM должен быть выключен. Nolagi сам BIOS не меняет.'))
        }
    }

    # ---- Диск
    if ($null -eq $machine.DiskFreePercent) {
        $state = if ($machine.DiskError) { 'error' } else { 'unknown' }
        [void]$findings.Add((New-PckitFinding -Severity $state -Title 'Свободное место на системном диске' -Hint 'Повторите проверку.'))
    }
    elseif ($machine.DiskFreePercent -lt 10) {
        [void]$findings.Add((New-PckitFinding -Severity 'bad' -Title ('Мало места на диске {0} свободно {1}%' -f $env:SystemDrive, $machine.DiskFreePercent) `
                    -Detail 'При заполнении ниже 10% Windows и игры начинают тормозить: файл подкачки и кэш некуда писать.' `
                    -Hint 'Освободите место: временные файлы, кэш обновлений, старые игры.' -Link 'pckit:clean'))
    }
    elseif ($machine.DiskFreePercent -lt 20) {
        [void]$findings.Add((New-PckitFinding -Severity 'warn' -Title ('На диске {0} свободно {1}%' -f $env:SystemDrive, $machine.DiskFreePercent) `
                    -Detail 'Для CS2 и Windows рекомендуют держать не меньше 15–20% свободного места.' `
                    -Hint 'Можно почистить кэши и временные файлы.' -Link 'pckit:clean'))
    }
    else {
        [void]$findings.Add((New-PckitFinding -Severity 'ok' -Title 'Места на диске достаточно' -Detail $machine.Disk))
    }

    # ---- Здоровье дисков (SMART)
    try {
        foreach ($f in @(Get-PckitDiskHealthFindings -Data (Get-PckitDiskHealthData))) { if ($f) { [void]$findings.Add($f) } }
    } catch { [void]$findings.Add((New-PckitFinding -Severity error -Title 'Состояние дисков')) }

    try { [void]$findings.Add((Get-PckitPlanFinding (Get-PckitActivePowerPlan))) }
    catch { [void]$findings.Add((New-PckitFinding -Severity error -Title 'Схема питания')) }

    # ---- Game DVR / ускорение мыши / MMCSS / Power Throttling (через действия)
    $known = @{}
    if ($ActionsDir -and (Test-Path -LiteralPath (Join-Path $ActionsDir 'actions.json'))) {
        $actions = Get-PckitActions -Directory $ActionsDir
        foreach ($a in $actions) {
            $state = Test-PckitActionState -Action $a
            $known[[string]$a.id] = $state
            if ($state.Status -ne 'notApplied') { continue }

            switch ([string]$a.id) {
                'gamedvr.off' {
                    [void]$findings.Add((New-PckitFinding -Severity 'info' -Title 'Game DVR записывает игру в фоне' `
                                -Detail 'Фоновая запись забирает диск и память, иногда съедает 1–3% fps.' `
                                -FixAction 'gamedvr.off' -Hint 'Можно отключить во разделе «Настройки».'))
                }
                'mouse.accel.off' {
                    [void]$findings.Add((New-PckitFinding -Severity 'info' -Title 'Включено ускорение мыши' `
                                -Detail 'Прицел «догоняет» движение: аим менее предсказуем. На fps не влияет.' `
                                -FixAction 'mouse.accel.off' -Hint 'Отключается во разделе «Настройки».'))
                }
                'mmcss.games' {
                    [void]$findings.Add((New-PckitFinding -Severity 'info' -Title 'Приоритет игр в планировщике не настроен' `
                                -Detail 'Игра конкурирует с фоновыми задачами за процессор.' `
                                -FixAction 'mmcss.games' -Hint 'Настраивается во разделе «Настройки».'))
                }
            }
        }
    }

    # ---- умные советы по железу и настройкам CS2
    if (Get-Command Get-PckitSmartFindings -ErrorAction SilentlyContinue) {
        try { foreach ($sf in @(Get-PckitSmartFindings)) { [void]$findings.Add($sf) } } catch { [void]$findings.Add((New-PckitFinding -Severity error -Title 'Экран и игры')) }
    }

    # ---- старые версии драйверов в хранилище Windows
    if (-not (Get-Command Get-PckitOldDrivers -ErrorAction SilentlyContinue)) {
        $cleanFile = Join-Path $PSScriptRoot 'Clean.ps1'
        if (Test-Path -LiteralPath $cleanFile) { . $cleanFile }
    }
    if (Get-Command Get-PckitOldDrivers -ErrorAction SilentlyContinue) {
        try {
            $oldDrv = @(Get-PckitOldDriversCached)
            if ($oldDrv.Count) {
                $oldMb = ($oldDrv | Measure-Object -Property SizeMb -Sum).Sum
                $names = (@($oldDrv | ForEach-Object { $_.Title } | Select-Object -Unique) | Select-Object -First 4) -join ', '
                [void]$findings.Add((New-PckitFinding -Severity 'info' -Title ('Старые версии драйверов: {0} шт., {1:N0} МБ' -f $oldDrv.Count, $oldMb) `
                            -Detail ('Заменены более новыми и не используются: {0}.' -f $names) `
                            -Hint 'Можно удалить: «Чистка» → «Старые версии драйверов». Новейшие и используемые версии останутся.' -Link 'pckit:clean'))
            }
        } catch { }
    }

    # ---- Драйвер видеокарты
    if ($machine.GpuDriverDate) {
        try {
            $age = ((Get-Date) - [datetime]$machine.GpuDriverDate).TotalDays
            if ($age -gt 240) {
                [void]$findings.Add((New-PckitFinding -Severity 'warn' -Title ('Драйвер видеокарты старый: {0:N0} дней' -f $age) `
                            -Detail ('{0} · версия {1}' -f $machine.GpuName, $machine.Gpu) `
                            -Hint 'Свежий драйвер часто даёт больше, чем любые твики реестра.' -Link 'pckit:driver'))
            }
            else {
                [void]$findings.Add((New-PckitFinding -Severity 'ok' -Title ('Драйвер видеокарты не старый: {0:N0} дн.' -f $age) -Detail $machine.Gpu))
            }
        } catch { [void]$findings.Add((New-PckitFinding -Severity error -Title 'Возраст драйвера видеокарты')) }
    }

    # ---- Незавершённая перезагрузка
    $pending = $false
    foreach ($k in @(
            'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending'
            'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired'
        )) {
        if (Test-Path -LiteralPath $k) { $pending = $true }
    }
    if (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager' ) {
        $pfro = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager' -Name PendingFileRenameOperations -ErrorAction SilentlyContinue)
        if ($pfro) { $pending = $true }
    }
    if ($pending) {
        [void]$findings.Add((New-PckitFinding -Severity 'warn' -Title 'Windows ждёт перезагрузку' `
                    -Detail 'После обновлений часть изменений не применяется, пока не перезагрузитесь.' `
                    -Hint 'Перезагрузите ПК перед игрой.' -Link 'ms-settings:windowsupdate'))
    }

    # ---- Временные файлы
    $tempMb = 0
    foreach ($dir in @($env:TEMP, (Join-Path $env:SystemRoot 'Temp'))) {
        if (-not (Test-Path -LiteralPath $dir)) { continue }
        try {
            $sum = (Get-ChildItem -LiteralPath $dir -Recurse -File -Force -ErrorAction SilentlyContinue |
                    Measure-Object -Property Length -Sum).Sum
            if ($sum) { $tempMb += ($sum / 1MB) }
        } catch { }
    }
    if ($tempMb -gt 5120) {
        [void]$findings.Add((New-PckitFinding -Severity 'info' -Title ('Временных файлов на {0:N1} ГБ' -f ($tempMb / 1024)) `
                    -Detail 'Их можно удалить: место освободится, системе станет легче.' `
                    -Hint 'Удаляется в разделе «Чистка».' -Link 'pckit:clean'))
    }

    # ---- Автозагрузка
    $startupCount = 0
    foreach ($k in @(
            'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
            'HKLM:\Software\Microsoft\Windows\CurrentVersion\Run'
            'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run'
        )) {
        $props = Get-ItemProperty -Path $k -ErrorAction SilentlyContinue
        if ($props) { $startupCount += @($props.PSObject.Properties | Where-Object { $_.Name -notlike 'PS*' }).Count }
    }
    foreach ($dir in @(
            (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Startup')
            (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Startup')
        )) {
        if (Test-Path -LiteralPath $dir) {
            $startupCount += @(Get-ChildItem -LiteralPath $dir -File -ErrorAction SilentlyContinue).Count
        }
    }
    if ($startupCount -gt 15) {
        [void]$findings.Add((New-PckitFinding -Severity 'info' -Title ('В автозагрузке {0} программ' -f $startupCount) `
                    -Detail 'Каждая стартует вместе с Windows и занимает память и диск в первые минуты.' `
                    -Hint 'Раздел «Автозагрузка»: выключите лишнее.' -Link 'pckit:startup'))
    }

    # ---- Виртуализация (VBS/HVCI)
    $vbs = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\DeviceGuard' -Name EnableVirtualizationBasedSecurity -ErrorAction SilentlyContinue)
    if ($vbs -and $vbs.EnableVirtualizationBasedSecurity -eq 1) {
        [void]$findings.Add((New-PckitFinding -Severity 'info' -Title 'Включена изоляция ядра (VBS/HVCI)' `
                    -Detail 'Это защита, но в играх она иногда стоит 3–8% fps.' `
                    -Hint 'Выключать или нет — ваш выбор: безопасность против производительности. Программа этого не трогает.'))
    }

    # ---- CS2
    $cs2 = Find-PckitCs2
    if ($cs2) {
        [void]$findings.Add((New-PckitFinding -Severity 'ok' -Title 'CS2 найдена' -Detail $cs2))
        $onSystemDrive = $cs2.StartsWith($env:SystemDrive, [StringComparison]::OrdinalIgnoreCase)
        if (-not $onSystemDrive) {
            [void]$findings.Add((New-PckitFinding -Severity 'info' -Title 'CS2 установлена не на системный диск' `
                        -Detail 'Это нормально и даже хорошо: система и игра не мешают друг другу.'))
        }
    }
    else {
        [void]$findings.Add((New-PckitFinding -Severity 'info' -Title 'CS2 не найдена' `
                    -Detail 'Искал в библиотеках Steam. Если игра установлена — проверьте путь Steam.'))
    }

    # ---- Dota 2: только если установлена — не у всех она есть, «не найдена» не шумим
    $dota = Find-PckitDota2
    if ($dota) {
        [void]$findings.Add((New-PckitFinding -Severity 'ok' -Title 'Dota 2 найдена' -Detail $dota))
    }

    # ---- Журнал (что уже сделано программой)
    $journal = Read-PckitJournal
    $journalCount = Get-PckitJournalCount -Journal $journal
    if ($journalCount -gt 0) {
        [void]$findings.Add((New-PckitFinding -Severity 'info' -Title ('В журнале {0} изменений — их можно отменить' -f $journalCount) `
                    -Detail $(try { 'Первое изменение: {0:dd.MM.yyyy}.' -f [datetime](Get-PckitFirstVisibleDate $journal) } catch { '' }) `
                    -Hint 'Вкладка «Откат»: можно вернуть всё или по одной настройке.' -Link 'pckit:undo'))
    }

    $bad = @($findings | Where-Object { $_.Severity -eq 'bad' }).Count
    $warn = @($findings | Where-Object { $_.Severity -eq 'warn' }).Count
    $info = @($findings | Where-Object { $_.Severity -eq 'info' }).Count
    $okCount = @($findings | Where-Object { $_.Severity -eq 'ok' }).Count

    return [pscustomobject]@{
        Created    = (Get-Date).ToString('s')
        Machine    = $machine
        Findings   = $findings.ToArray()
        Bad        = $bad
        Warn       = $warn
        Info       = $info
        Ok         = $okCount
        Cs2Path    = $cs2
        JournalAge = (Get-PckitFirstVisibleDate $journal)
        JournalCount = $journalCount
    }
}

function Save-PckitHealthReport {
    param(
        $Report,
        [string]$Directory,
        [ValidateSet('txt', 'html')][string]$Format = 'txt'
    )

    if (-not $Directory) {
        $Directory = Join-Path $env:USERPROFILE 'Documents\pckit\Отчёты'
    }
    if (-not (Test-Path -LiteralPath $Directory)) { New-Item -ItemType Directory -Force -Path $Directory | Out-Null }

    $stamp = (Get-Date).ToString('yyyy-MM-dd_HHmm')
    $labels = @{ 'bad' = 'проблема'; 'warn' = 'предупреждение'; 'info' = 'заметка'; 'ok' = 'в порядке' }

    if ($Format -eq 'html') {
        $file = Join-Path $Directory ('pckit-{0}.html' -f $stamp)
        $sb = New-Object System.Text.StringBuilder

        [void]$sb.AppendLine('<!doctype html><html lang="ru"><head><meta charset="utf-8">')
        [void]$sb.AppendLine('<title>pckit by odilbek — отчёт</title><style>')
        [void]$sb.AppendLine('body{font-family:"Segoe UI",Arial,sans-serif;max-width:900px;margin:24px auto;padding:0 16px;color:#222;line-height:1.45}')
        [void]$sb.AppendLine('h1{font-size:22px;margin:0 0 4px} h2{font-size:15px;margin:26px 0 8px;color:#444}')
        [void]$sb.AppendLine('.muted{color:#777;font-size:13px} .bad{color:#b42828} .warn{color:#a06e0f} .info{color:#1e6496} .ok{color:#1e7832}')
        [void]$sb.AppendLine('table{border-collapse:collapse;width:100%;font-size:14px} td{padding:7px 0;border-bottom:1px solid #eee;vertical-align:top}')
        [void]$sb.AppendLine('td.k{color:#777;width:150px} .f{padding:10px 0;border-bottom:1px solid #f0f0f0}')
        [void]$sb.AppendLine('.f b{font-size:14px} .f .d{font-size:13px;color:#444} .f .h{font-size:13px;color:#666;font-style:italic}')
        [void]$sb.AppendLine('.sum{display:flex;gap:18px;font-size:14px;margin:8px 0 0}')
        [void]$sb.AppendLine('</style></head><body>')

        [void]$sb.AppendLine('<h1>pckit by odilbek — отчёт о проверке</h1>')
        [void]$sb.AppendLine(('<p class="muted">{0}</p>' -f (Get-Date).ToString('dd.MM.yyyy HH:mm')))

        [void]$sb.AppendLine('<h2>Компьютер</h2><table>')
        foreach ($p in $Report.Machine.PSObject.Properties) {
            if ($p.Name -in 'RamModules', 'RamSpeeds', 'RamChannels', 'GpuDriverDate', 'GpuName', 'DiskFreePercent') { continue }
            [void]$sb.AppendLine(('<tr><td class="k">{0}</td><td>{1}</td></tr>' -f $p.Name, [System.Net.WebUtility]::HtmlEncode([string]$p.Value)))
        }
        [void]$sb.AppendLine('</table>')

        [void]$sb.AppendLine('<h2>Итог</h2>')
        [void]$sb.AppendLine(('<div class="sum"><span class="bad">проблем: {0}</span><span class="warn">предупреждений: {1}</span><span class="info">заметок: {2}</span><span class="ok">в порядке: {3}</span></div>' -f `
                    $Report.Bad, $Report.Warn, $Report.Info, $Report.Ok))

        foreach ($group in @(@('Проблемы', 'bad'), @('Предупреждения', 'warn'), @('Заметки', 'info'), @('В порядке', 'ok'))) {
            $items = @($Report.Findings | Where-Object { $_.Severity -eq $group[1] })
            if (-not $items.Count) { continue }
            [void]$sb.AppendLine(('<h2 class="{0}">{1}</h2>' -f $group[1], $group[0]))
            foreach ($f in $items) {
                [void]$sb.AppendLine(('<div class="f"><b class="{0}">{1}</b>' -f $group[1], [System.Net.WebUtility]::HtmlEncode([string]$f.Title)))
                if ($f.Detail) { [void]$sb.AppendLine(('<div class="d">{0}</div>' -f [System.Net.WebUtility]::HtmlEncode([string]$f.Detail))) }
                if ($f.Hint) { [void]$sb.AppendLine(('<div class="h">что делать: {0}</div>' -f [System.Net.WebUtility]::HtmlEncode([string]$f.Hint))) }
                [void]$sb.AppendLine('</div>')
            }
        }

        if ($Report.JournalCount -gt 0) {
            [void]$sb.AppendLine('<h2>Журнал изменений</h2>')
            [void]$sb.AppendLine(('<p class="muted">записей: {0}, от {1}. Откат — кнопка «Отменить всё» во вкладке «История и отмена».</p>' -f $Report.JournalCount, $Report.JournalAge))
        }

        [void]$sb.AppendLine('</body></html>')
        [IO.File]::WriteAllText($file, $sb.ToString(), (New-Object System.Text.UTF8Encoding($true)))
        return $file
    }

    $file = Join-Path $Directory ('pckit-{0}.txt' -f $stamp)
    $lines = New-Object System.Collections.ArrayList

    [void]$lines.Add('pckit by odilbek — отчёт о проверке')
    [void]$lines.Add(('Дата: {0}' -f (Get-Date).ToString('dd.MM.yyyy HH:mm')))
    [void]$lines.Add('')
    [void]$lines.Add('КОМПЬЮТЕР')
    foreach ($p in $Report.Machine.PSObject.Properties) {
        if ($p.Name -in 'RamModules', 'RamSpeeds', 'RamChannels', 'GpuDriverDate', 'GpuName', 'DiskFreePercent') { continue }
        [void]$lines.Add(('  {0,-10} {1}' -f ($p.Name + ':'), $p.Value))
    }
    [void]$lines.Add('')
    [void]$lines.Add(('ИТОГ: проблем {0} · предупреждений {1} · заметок {2} · в порядке {3}' -f $Report.Bad, $Report.Warn, $Report.Info, $Report.Ok))
    [void]$lines.Add('')

    foreach ($group in @(
            @('ПРОБЛЕМЫ', 'bad'), @('ПРЕДУПРЕЖДЕНИЯ', 'warn'), @('ЗАМЕТКИ', 'info'), @('В ПОРЯДКЕ', 'ok')
        )) {
        $items = @($Report.Findings | Where-Object { $_.Severity -eq $group[1] })
        if (-not $items.Count) { continue }
        [void]$lines.Add('--- ' + $group[0] + ' ---')
        foreach ($f in $items) {
            [void]$lines.Add(('  • {0}' -f $f.Title))
            if ($f.Detail) { [void]$lines.Add(('      {0}' -f $f.Detail)) }
            if ($f.Hint) { [void]$lines.Add(('      что делать: {0}' -f $f.Hint)) }
        }
        [void]$lines.Add('')
    }

    if ($Report.JournalCount -gt 0) {
        [void]$lines.Add('ЖУРНАЛ ИЗМЕНЕНИЙ')
        [void]$lines.Add(('  записей: {0} (от {1})' -f $Report.JournalCount, $Report.JournalAge))
        [void]$lines.Add('  откат: кнопка «Отменить всё» или pckit.ps1 undo -Run')
    }

    [IO.File]::WriteAllText($file, ($lines -join "`r`n"), (New-Object System.Text.UTF8Encoding($true)))
    return $file
}