#Requires -Version 5.1
# pckit engine | clean: what can be deleted, how much it frees, and safe deletion
# (ported from CleanPC 2.1 items 3-4: чистка диска и игровая чистка)
#
# Kind цели: 'dir' (содержимое папок), 'recycle' (корзина), 'files' (файлы по маскам Patterns, не рекурсивно),
# 'dism' (штатная очистка WinSxS, размер заранее неизвестен: SizeMb = -1), 'info' (ничего не удаляет, только Link).

function Get-PckitChromiumProfileCachePaths {
    # папки кэша внутри одного профиля Chromium (только существующие)
    param([string]$ProfileDir)

    $out = New-Object System.Collections.ArrayList
    if (-not $ProfileDir -or -not (Test-Path -LiteralPath $ProfileDir)) { return @() }
    $cacheData = Join-Path $ProfileDir 'Cache\Cache_Data'
    $cacheOld = Join-Path $ProfileDir 'Cache'
    if (Test-Path -LiteralPath $cacheData) { [void]$out.Add($cacheData) }
    elseif (Test-Path -LiteralPath $cacheOld) { [void]$out.Add($cacheOld) }
    foreach ($name in 'Code Cache', 'GPUCache') {
        $p = Join-Path $ProfileDir $name
        if (Test-Path -LiteralPath $p) { [void]$out.Add($p) }
    }
    return $out.ToArray()
}

function Get-PckitChromiumCachePaths {
    # корень "User Data": все профили (Default, Profile *, Guest Profile)
    param([string]$UserDataRoot)

    $out = New-Object System.Collections.ArrayList
    if (-not $UserDataRoot -or -not (Test-Path -LiteralPath $UserDataRoot)) { return @() }
    $profiles = @(Get-ChildItem -LiteralPath $UserDataRoot -Directory -Force -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -eq 'Default' -or $_.Name -eq 'Guest Profile' -or $_.Name -like 'Profile *' })
    foreach ($pr in $profiles) {
        foreach ($p in @(Get-PckitChromiumProfileCachePaths -ProfileDir $pr.FullName)) { [void]$out.Add($p) }
    }
    return $out.ToArray()
}

function Get-PckitStandardTempPath {
    param([string]$Id)
    # Не доверяем переменным TEMP, LOCALAPPDATA и SystemRoot при проверке разрешённой папки.
    if ($Id -eq 'temp.user') { $base = [Environment]::GetFolderPath('LocalApplicationData') }
    elseif ($Id -eq 'temp.windows') { $base = [Environment]::GetFolderPath('Windows') }
    else { return '' }
    if (-not $base) { return '' }
    return [IO.Path]::Combine($base, 'Temp')
}

function Test-PckitCleanDirectory {
    # Сначала проверяем предков сверху вниз. Нельзя даже начать обход через junction
    # в корне кэша или над ним. Не принимаем относительные, сетевые и служебные пути.
    param([string]$Path)
    try {
        $Path = Get-PckitLongPath $Path
        if (-not [IO.Path]::IsPathRooted($Path)) { return $false }
        if ([IO.Path]::DirectorySeparatorChar -eq '\' -and $Path -notmatch '^[a-z]:\\') { return $false }
        $dir = [IO.DirectoryInfo]::new($Path)
        if (-not $dir.Parent -or -not $dir.FullName.TrimEnd('\','/').Equals($Path.TrimEnd('\','/'), [StringComparison]::OrdinalIgnoreCase)) { return $false }
        $parents = [Collections.Stack]::new()
        while ($dir) { $parents.Push($dir.FullName); $dir = $dir.Parent }
        while ($parents.Count) {
            $attr = [IO.File]::GetAttributes($parents.Pop())
            if (($attr -band [IO.FileAttributes]::ReparsePoint) -or -not ($attr -band [IO.FileAttributes]::Directory)) { return $false }
        }
        return $true
    } catch { return $false }
}

function Test-PckitStandardTemp {
    param([string]$Id, [string]$Path)
    $standard = Get-PckitLongPath (Get-PckitStandardTempPath $Id)
    $Path = Get-PckitLongPath $Path
    return ($standard -and $Path -and $Path.TrimEnd('\').Equals($standard, [StringComparison]::OrdinalIgnoreCase) -and (Test-PckitCleanDirectory $Path))
}

function Get-PckitCleanTargets {
    $steamRoot = $null
    $steamShader = $null
    try {
        $steam = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
        if ($steam) {
            $steamRoot = ($steam -replace '/', '\')
            $candidate = Join-Path $steamRoot 'steamapps\shadercache'
            if (Test-Path -LiteralPath $candidate) { $steamShader = $candidate }
        }
    } catch { }

    $targets = New-Object System.Collections.ArrayList

    $add = {
        param($Id, $Group, $Title, $What, $Paths, $Risk, $Admin, $Kind = 'dir', $Note = '', $Patterns = @(), $Link = '')

        [void]$targets.Add([pscustomobject]@{
                Id       = $Id
                Group    = $Group
                Title    = $Title
                What     = $What
                Paths    = @($Paths | Where-Object { $_ })
                Risk     = $Risk
                Admin    = [bool]$Admin
                Kind     = $Kind
                Note     = $Note
                Patterns = @($Patterns | Where-Object { $_ })
                Link     = $Link
            })
    }

    # добавляет цель, только если хотя бы один из путей существует на этом ПК
    $addIfExists = {
        param($Id, $Group, $Title, $What, $Paths, $Risk, $Admin, $Kind = 'dir', $Note = '', $Patterns = @(), $Link = '')

        $existing = @(@($Paths) | Where-Object { $_ -and (Test-Path -LiteralPath $_) })
        if ($existing.Count -eq 0) { return }
        & $add $Id $Group $Title $What $existing $Risk $Admin $Kind $Note $Patterns $Link
    }

    foreach ($id in 'temp.user','temp.windows') {
        $system = $id -eq 'temp.windows'
        $path = Get-PckitLongPath $(if ($system) { Join-Path $env:SystemRoot 'Temp' } else { $env:TEMP })
        $title = if ($system) { 'Временная папка Windows' } else { 'Временные файлы программ' }
        if (Test-PckitStandardTemp -Id $id -Path $path) {
            & $add $id 'Временные файлы' $title 'Только файлы, созданные и изменённые больше 24 часов назад. Занятые и защищённые файлы останутся.' @($path) 'medium' $system
        } else {
            & $add $id 'Временные файлы' $title 'Только просмотр. Папка не совпадает со стандартной Temp или недоступна. Удалять здесь файлы Nolagi не будет.' @($path) 'medium' $system 'info'
        }
    }

    & $add 'updates.download' 'Обновления' 'Кэш скачанных обновлений Windows' `
        'Уже установленные обновления остаются; удаляется только скачанное. Освобождает чаще всего 1–5 ГБ.' `
        @((Join-Path $env:SystemRoot 'SoftwareDistribution\Download')) 'medium' $true

    & $add 'do.cache' 'Обновления' 'Кэш доставки обновлений (Delivery Optimization)' `
        'Копии обновлений для раздачи другим ПК. Удаление безопасно.' `
        @((Join-Path $env:ProgramData 'Microsoft\Windows\DeliveryOptimization\Cache')) 'low' $true

    & $add 'wer.reports' 'Отчёты' 'Отчёты о падениях программ' `
        'Дампы и отчёты Windows Error Reporting. Нужны только для разбора сбоев.' `
        @((Join-Path $env:ProgramData 'Microsoft\Windows\WER\ReportQueue'),
        (Join-Path $env:ProgramData 'Microsoft\Windows\WER\ReportArchive')) 'low' $true

    & $add 'crash.dumps' 'Отчёты' 'Дампы падений приложений' `
        'Файлы CrashDumps от упавших программ. Могут занимать гигабайты.' `
        @((Join-Path $env:LOCALAPPDATA 'CrashDumps')) 'low' $false

    # --- браузеры на Chromium: все профили ---
    $chromiumDefs = @(
        @{ Id = 'chrome.cache'; Title = 'Кэш Google Chrome'; Root = 'Google\Chrome\User Data'
            What = 'Кэш страниц и скриптов во всех профилях. Закладки, пароли и история не затрагиваются.' },
        @{ Id = 'edge.cache'; Title = 'Кэш Microsoft Edge'; Root = 'Microsoft\Edge\User Data'
            What = 'Кэш страниц и скриптов во всех профилях. Закладки и пароли не затрагиваются.' },
        @{ Id = 'brave.cache'; Title = 'Кэш Brave'; Root = 'BraveSoftware\Brave-Browser\User Data'
            What = 'Кэш страниц и скриптов во всех профилях. Закладки, пароли и история не затрагиваются.' },
        @{ Id = 'yandex.cache'; Title = 'Кэш Яндекс Браузера'; Root = 'Yandex\YandexBrowser\User Data'
            What = 'Кэш страниц и скриптов во всех профилях. Закладки, пароли и история не затрагиваются.' },
        @{ Id = 'vivaldi.cache'; Title = 'Кэш Vivaldi'; Root = 'Vivaldi\User Data'
            What = 'Кэш страниц и скриптов во всех профилях. Закладки, пароли и история не затрагиваются.' }
    )
    foreach ($def in $chromiumDefs) {
        $root = Join-Path $env:LOCALAPPDATA $def.Root
        if (-not (Test-Path -LiteralPath $root)) { continue }
        & $add $def.Id 'Браузеры' $def.Title $def.What @(Get-PckitChromiumCachePaths -UserDataRoot $root) 'low' $false
    }

    # Opera: без профилей, кэш прямо в папке программы
    $operaPaths = @()
    foreach ($op in 'Opera Stable', 'Opera GX Stable') {
        $operaPaths += @(Get-PckitChromiumProfileCachePaths -ProfileDir (Join-Path $env:LOCALAPPDATA ('Opera Software\' + $op)))
    }
    if ($operaPaths.Count -gt 0) {
        & $add 'opera.cache' 'Браузеры' 'Кэш Opera / Opera GX' `
            'Кэш страниц и скриптов. Закладки, пароли и история не затрагиваются.' `
            $operaPaths 'low' $false
    }

    # Firefox: кэш лежит в Local, а куки/пароли/история — в Roaming
    $ffPaths = @()
    $ffProfiles = Join-Path $env:LOCALAPPDATA 'Mozilla\Firefox\Profiles'
    if (Test-Path -LiteralPath $ffProfiles) {
        foreach ($pr in @(Get-ChildItem -LiteralPath $ffProfiles -Directory -Force -ErrorAction SilentlyContinue)) {
            foreach ($n in 'cache2', 'startupCache', 'jumpListCache', 'thumbnails') {
                $p = Join-Path $pr.FullName $n
                if (Test-Path -LiteralPath $p) { $ffPaths += $p }
            }
        }
    }
    if ($ffPaths.Count -gt 0) {
        & $add 'firefox.cache' 'Браузеры' 'Кэш Mozilla Firefox' `
            'Кэш страниц и миниатюры. Куки, пароли, история — в другой папке, не затрагиваются.' `
            $ffPaths 'low' $false
    }

    # --- программы ---
    $discordPaths = @()
    foreach ($d in 'discord', 'discordptb', 'discordcanary') {
        $discordPaths += @(Get-PckitChromiumProfileCachePaths -ProfileDir (Join-Path $env:APPDATA $d))
    }
    if ($discordPaths.Count -gt 0) {
        & $add 'discord.cache' 'Программы' 'Кэш Discord' `
            'Кэш картинок и скриптов. Вход и настройки не теряются.' `
            $discordPaths 'low' $false 'dir' 'Закройте Discord — иначе часть файлов пропустится.'
    }

    # --- игровые кэши (шейдеры): честно про лаги после очистки ---
    $shaderWarn = ' После очистки первые катки/карты будут подлагивать, пока кэш не соберётся заново — чистить, только если есть проблемы с графикой или нужно место.'

    & $add 'shader.nvidia' 'Игровые кэши' 'Кэш шейдеров NVIDIA' `
        ('Кэш скомпилированных шейдеров.' + $shaderWarn) `
        @((Join-Path $env:LOCALAPPDATA 'NVIDIA\DXCache'),
        (Join-Path $env:LOCALAPPDATA 'NVIDIA\GLCache'),
        (Join-Path $env:ProgramData 'NVIDIA Corporation\NV_Cache')) 'medium' $false

    & $add 'shader.dx' 'Игровые кэши' 'Кэш шейдеров DirectX' `
        ('Общий кэш D3D.' + $shaderWarn) `
        @((Join-Path $env:LOCALAPPDATA 'D3DSCache')) 'medium' $false

    & $add 'shader.amd' 'Игровые кэши' 'Кэш шейдеров AMD' `
        ('Кэш видеокарт Radeon.' + $shaderWarn) `
        @((Join-Path $env:LOCALAPPDATA 'AMD\DxCache'),
        (Join-Path $env:LOCALAPPDATA 'AMD\GLCache')) 'medium' $false

    if ($steamShader) {
        & $add 'steam.shader' 'Игровые кэши' 'Кэш шейдеров Steam' `
            ('Кэш шейдеров для игр Steam.' + $shaderWarn) `
            @($steamShader) 'medium' $false
    }

    # --- игровые лаунчеры ---
    $steamWeb = @((Join-Path $env:LOCALAPPDATA 'Steam\htmlcache'))
    $steamLogs = @()
    if ($steamRoot) {
        $steamWeb += (Join-Path $steamRoot 'appcache\httpcache')
        $steamLogs = @((Join-Path $steamRoot 'logs'), (Join-Path $steamRoot 'dumps'))
    }
    & $addIfExists 'steam.web' 'Игровые лаунчеры' 'Веб-кэш Steam' `
        'Кэш встроенного браузера Steam (магазин, сообщество, оверлей). Игры и сохранения не затрагиваются.' `
        $steamWeb 'low' $false
    & $addIfExists 'steam.logs' 'Игровые лаунчеры' 'Логи и дампы Steam' `
        'Служебные журналы и дампы падений Steam. Нужны только для разбора сбоев.' `
        $steamLogs 'low' $false

    $epicPaths = @()
    $epicSaved = Join-Path $env:LOCALAPPDATA 'EpicGamesLauncher\Saved'
    if (Test-Path -LiteralPath $epicSaved) {
        $epicPaths += @(Get-ChildItem -LiteralPath $epicSaved -Directory -Force -ErrorAction SilentlyContinue |
                Where-Object { $_.Name -like 'webcache*' } | ForEach-Object { $_.FullName })
        $epicPaths += (Join-Path $epicSaved 'Logs')
    }
    & $addIfExists 'epic.cache' 'Игровые лаунчеры' 'Кэш Epic Games Launcher' `
        'Веб-кэш и журналы лаунчера. Игры и вход не затрагиваются.' `
        $epicPaths 'low' $false

    & $addIfExists 'battlenet.cache' 'Игровые лаунчеры' 'Кэш Battle.net' `
        'Кэш лаунчера Blizzard. Игры не затрагиваются, кэш соберётся заново.' `
        @((Join-Path $env:ProgramData 'Battle.net\Cache'),
        (Join-Path $env:LOCALAPPDATA 'Battle.net\Cache'),
        (Join-Path $env:APPDATA 'Battle.net\Cache')) 'low' $true

    # --- система ---
    & $add 'thumbs.cache' 'Система' 'Кэш миниатюр и значков Проводника' `
        'Миниатюры картинок пересоберутся; часть файлов занята Проводником и будет пропущена — это нормально.' `
        @((Join-Path $env:LOCALAPPDATA 'Microsoft\Windows\Explorer')) 'low' $false 'files' '' @('thumbcache_*.db', 'iconcache_*.db')

    # маски объединены: *.log в CBS/DISM/DataStore\Logs, *.cab в CBS, *.etl в WindowsUpdate
    # (в этих служебных папках других файлов с такими расширениями, нужных системе, нет)
    $winLogDirs = @(
        (Join-Path $env:SystemRoot 'Logs\CBS'),
        (Join-Path $env:SystemRoot 'Logs\DISM'),
        (Join-Path $env:SystemRoot 'SoftwareDistribution\DataStore\Logs'),
        (Join-Path $env:SystemRoot 'Logs\WindowsUpdate'))
    & $add 'windows.logs' 'Система' 'Журналы обслуживания Windows' `
        'Логи CBS, DISM и Центра обновлений. Нужны только для разбора сбоев обновления.' `
        $winLogDirs 'low' $true 'files' '' @('*.log', '*.cab', '*.etl')

    & $add 'winsxs.cleanup' 'Система' 'Сжать хранилище компонентов Windows (WinSxS)' `
        'Штатная очистка Microsoft: удаляет старые версии системных файлов, заменённые обновлениями. Обычно 0,5–5 ГБ.' `
        @() 'low' $true 'dism' 'Занимает 5–30 минут.'

    & $add 'drivers.old' 'Система' 'Старые версии драйверов' `
        'Устаревшие копии драйверов в хранилище Windows (DriverStore), которые заменены более новой версией того же драйвера. Новейшая версия и всё, что сейчас используется устройствами, остаются. Перед удалением покажу список.' `
        @() 'medium' $true 'drivers' 'Необратимо: удалённую версию можно вернуть только переустановкой драйвера.'

    $windowsOld = Join-Path $env:SystemDrive 'Windows.old'
    if (Test-Path -LiteralPath $windowsOld) {
        & $add 'windows.old' 'Система' 'Предыдущая установка Windows (Windows.old)' `
            'Копия прошлой Windows после обновления. Удалить: Параметры → Система → Память → Временные файлы → «Предыдущие установки Windows». После удаления откат на прошлую версию невозможен.' `
            @($windowsOld) 'medium' $true 'info' '' @() 'ms-settings:storagepolicies'
    }

    # --- разработка ---
    & $addIfExists 'dev.caches' 'Разработка' 'Кэши pip, npm, NuGet' `
        'Пакеты скачаются заново при следующей установке.' `
        @((Join-Path $env:LOCALAPPDATA 'pip\Cache'),
        (Join-Path $env:LOCALAPPDATA 'npm-cache'),
        (Join-Path $env:APPDATA 'npm-cache'),
        (Join-Path $env:LOCALAPPDATA 'NuGet\v3-cache')) 'low' $false

    & $add 'recycle.bin' 'Корзина' 'Корзина' `
        'Файлы, которые вы уже удалили. Восстановить их после очистки нельзя.' `
        @() 'medium' $false 'recycle'

    # кэши найденных рабочих программ (Adobe, Autodesk, Teams, Discord…)
    try { foreach ($wt in @(Get-PckitWorkCleanTargets)) { [void]$targets.Add($wt) } } catch { }

    return (Remove-PckitCleanDuplicates -Targets $targets.ToArray())
}

# одна и та же папка не должна попасть в две цели (кэш Discord есть и в общих целях, и в рабочих программах):
# иначе сумма «освобожу примерно» больше, чем потом удаляется. Путь внутри уже взятого — тоже повтор.
function Remove-PckitCleanDuplicates {
    param([object[]]$Targets)
    $taken = New-Object System.Collections.ArrayList
    $out = New-Object System.Collections.ArrayList
    # Если Temp перенесена, соседняя категория очистки не должна включать её файлы.
    $reserved = @($Targets | Where-Object { $_.Kind -eq 'info' -and $_.Id -in 'temp.user','temp.windows' } |
        ForEach-Object { $_.Paths } | Where-Object { $_ })
    foreach ($t in @($Targets)) {
        if ($t.Kind -notin 'dir', 'files') { [void]$out.Add($t); continue }
        $kept = @()
        foreach ($p in @($t.Paths)) {
            $full = Resolve-PckitPath ([string]$p)
            $dup = $false
            foreach ($excluded in $reserved) {
                if ($full -ieq (Resolve-PckitPath $excluded) -or (Test-PckitUnderRoot -Path $full -Root $excluded) -or
                    (Test-PckitUnderRoot -Path $excluded -Root $full)) { $dup = $true; break }
            }
            if ($dup) { continue }
            foreach ($q in $taken) {
                if ($full -ieq $q.Path -or ($q.Kind -eq 'dir' -and (Test-PckitUnderRoot -Path $full -Root $q.Path))) { $dup = $true; break }
            }
            if (-not $dup) { $kept += $p }
        }
        if (-not $kept.Count) { continue }
        foreach ($p in $kept) { [void]$taken.Add([pscustomobject]@{ Path = (Resolve-PckitPath ([string]$p)); Kind = $t.Kind }) }
        $t.Paths = @($kept)
        [void]$out.Add($t)
    }
    return $out.ToArray()
}

# Когда человек видел список. Кэш открытого браузера меняется каждую минуту, поэтому для папок подтверждаются
# место и время просмотра: всё, что появилось или изменилось позже, остаётся на диске.
function Get-PckitPreviewTime {
    param([string]$Token)
    if ($Token -notmatch '^[0-9a-f]{64}-(\d{18})$') { return $null }
    $time = [datetime]::new([long]$matches[1], [DateTimeKind]::Utc)
    if ($time -gt [datetime]::UtcNow) { return $null }
    return $time
}

function Get-PckitCleanSize {
    # Для подтверждения клиенту нужны только описание и отпечаток списка.
    # Сами имена файлов остаются в памяти этого процесса, а при удалении строятся заново.
    param($Target, [switch]$ForRemoval, [string]$Confirmed)
    $temp = $Target.Id -in 'temp.user','temp.windows'
    $canDelete = $Target.Kind -in 'dir','files','drivers','recycle'
    # Подмена Kind у информационной записи не должна превратить произвольную папку в Temp.
    if ($temp) {
        $canDelete = ($Target.Kind -eq 'dir' -and @($Target.Paths).Count -eq 1 -and
            (Test-PckitStandardTemp -Id $Target.Id -Path $Target.Paths[0]))
    }
    $stamp = [Collections.Generic.List[string]]::new()
    $items = [Collections.ArrayList]::new()
    $places = [Collections.Generic.List[string]]::new()
    $bytes = 0.0; $count = 0; $unknown = $false
    $byPlace = $Target.Kind -in 'dir','files'
    $shown = [datetime]::UtcNow
    if ($byPlace -and $Confirmed) {
        $shown = Get-PckitPreviewTime $Confirmed
        if ($null -eq $shown) { throw 'Сначала посмотрите список файлов. Ничего не удалено.' }
    }
    $limit = $shown.AddHours(-24)
    if ($Target.Kind -eq 'recycle') {
        $places.Add('Корзина текущего пользователя на всех дисках')
        try {
            $shell = New-Object -ComObject Shell.Application
            $bin = $shell.Namespace(10)
            foreach ($item in @($bin.Items())) {
                $bytes += [double]$item.Size
                $count++
                $stamp.Add(('{0}|{1}|{2}' -f $item.Path, $item.Size, $item.ModifyDate))
            }
        } catch { $unknown = $true; $canDelete = $false }
    } elseif ($Target.Kind -eq 'dism') {
        $unknown = $true
    } elseif ($Target.Kind -eq 'drivers') {
        foreach ($o in @(Get-PckitOldDrivers | Sort-Object Published)) {
            $description = ('{0} · {1} · {2} · версия {3} · {4} МБ' -f $o.Published, $o.Inf, $o.Title, $o.Version, $o.SizeMb) + (' · останется {0}' -f $o.Newest)
            $places.Add($description + "`n" + $o.Folder)
            $stamp.Add(('{0}|{1}|{2}' -f $description, $o.Folder, $o.Newest))
            $bytes += [double]$o.SizeMb * 1MB
            $count++
            if ($ForRemoval) { [void]$items.Add($o) }
        }
    } else {
        foreach ($path in @($Target.Paths)) {
            $root = Get-PckitLongPath $(if ($temp) { [string]$path } else { Resolve-PckitPath $path })
            if (-not (Test-PckitCleanDirectory $root) -or -not (Test-PckitSafePath -Path $root -AllowSystem).Safe) {
                if ($temp) { $places.Add($root); $unknown = $true; $canDelete = $false }
                continue
            }
            $places.Add($root)
            $stack = [Collections.Stack]::new()
            $stack.Push([IO.DirectoryInfo]::new($root))
            while ($stack.Count) {
                $directory = $stack.Pop()
                if (-not (Test-PckitCleanDirectory $directory.FullName)) { continue }
                try { $children = $directory.GetFileSystemInfos() }
                catch { if ($directory.FullName -eq $root -and $temp) { $unknown = $true; $canDelete = $false }; continue }
                foreach ($item in $children) {
                    try {
                        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
                        if ($item -is [IO.DirectoryInfo]) {
                            if ($Target.Kind -ne 'files') { $stack.Push($item) }
                            continue
                        }
                        if ($Target.Kind -eq 'files') {
                            $match = $false
                            foreach ($pat in $Target.Patterns) { if ($item.Name -like $pat) { $match = $true; break } }
                            if (-not $match) { continue }
                        }
                        # Созданный сегодня файл может иметь старую дату изменения (например, после распаковки).
                        if ($canDelete) {
                            if ($item.Attributes -band [IO.FileAttributes]::ReadOnly) { continue }
                            if ($temp -and ($item.CreationTimeUtc -ge $limit -or $item.LastWriteTimeUtc -ge $limit)) { continue }
                            if ($item.CreationTimeUtc -ge $shown -or $item.LastWriteTimeUtc -ge $shown) { continue }
                            if ($ForRemoval) { [void]$items.Add($item) }
                        }
                        $bytes += $item.Length
                        $count++
                    } catch { continue }
                }
            }
        }
        if ($Target.Kind -eq 'files') { $places.Add('Только файлы по маскам ' + ($Target.Patterns -join ', ')) }
        if ($temp -and !$places.Count) { $places.Add('Путь не задан'); $unknown = $true }
    }
    $token = ''
    if ($canDelete -and $count -and !$unknown) {
        $stamp.Sort([StringComparer]::Ordinal)
        if ($byPlace) { $stamp.Add([string]$shown.Ticks) }
        $data = [string]$Target.Id + "`n" + $Target.Kind + "`n" + ($places -join "`n") + "`n" + ($stamp -join "`n")
        $hash = [Security.Cryptography.SHA256]::Create()
        try { $token = [BitConverter]::ToString($hash.ComputeHash([Text.Encoding]::UTF8.GetBytes($data))).Replace('-','') }
        finally { $hash.Dispose() }
        if ($byPlace) { $token = $token.ToLowerInvariant() + '-' + $shown.Ticks }
    }
    [pscustomobject]@{
        SizeMb = if ($unknown) { -1 } else { [math]::Round($bytes / 1MB, 1) }
        Files = $count
        Where = $places -join "`n"
        Token = $token
        Items = $items.ToArray()
    }
}

function Get-PckitCleanSizes {
    param($Targets)

    $result = New-Object System.Collections.ArrayList
    foreach ($t in $Targets) {
        $size = Get-PckitCleanSize -Target $t
        [void]$result.Add([pscustomobject]@{
                Target = $t
                SizeMb = $size.SizeMb
                Files  = $size.Files
                Where  = $size.Where
                Token  = $size.Token
            })
    }
    return $result.ToArray()
}

# Работаем только с объектами из проверенного списка. Не заходим в новые папки,
# не снимаем защиту от записи и не удаляем даже сами ссылки или пустые каталоги.
function Remove-PckitReviewedFiles {
    param([object[]]$Items, [switch]$Temp)
    $bytes = 0.0; $deleted = 0; $skipped = 0
    $limit = [datetime]::UtcNow.AddHours(-24)
    foreach ($file in $Items) {
        try {
            if (-not (Test-PckitCleanDirectory $file.DirectoryName)) { $skipped++; continue }
            $now = [IO.FileInfo]::new($file.FullName)
            if (-not $now.Exists -or
                ($now.Attributes -band ([IO.FileAttributes]::ReadOnly -bor [IO.FileAttributes]::ReparsePoint)) -or
                $now.Length -ne $file.Length -or $now.LastWriteTimeUtc -ne $file.LastWriteTimeUtc -or
                $now.CreationTimeUtc -ne $file.CreationTimeUtc -or
                ($Temp -and ($now.LastWriteTimeUtc -ge $limit -or $now.CreationTimeUtc -ge $limit))) {
                $skipped++; continue
            }
            [IO.File]::Delete($now.FullName)
            $bytes += $file.Length
            $deleted++
        } catch { $skipped++ }
    }
    return [pscustomobject]@{ FreedMb = [math]::Round($bytes / 1MB, 1); Deleted = $deleted; Skipped = $skipped }
}

function Invoke-PckitDismCleanup {
    # штатная очистка хранилища компонентов (без /ResetBase); FreedMb = прирост свободного места системного диска
    $letter = $env:SystemDrive.Substring(0, 1)
    $before = (New-Object IO.DriveInfo $letter).AvailableFreeSpace
    $dism = Join-Path $env:SystemRoot 'System32\Dism.exe'
    $out = Invoke-PckitNative -WithErrors { & $dism /Online /Cleanup-Image /StartComponentCleanup }
    $code = $LASTEXITCODE
    $after = (New-Object IO.DriveInfo $letter).AvailableFreeSpace
    $freedMb = [math]::Max(0, [math]::Round(($after - $before) / 1MB, 1))
    return [pscustomobject]@{ ExitCode = $code; FreedMb = $freedMb; Output = (($out | Out-String).Trim()) }
}

function Invoke-PckitClean {
    param(
        [object[]]$Targets,
        [switch]$Run,
        [string]$PreviewToken,
        [hashtable]$PreviewMap
    )

    $results = New-Object System.Collections.ArrayList
    $totalFreed = 0.0

    foreach ($t in $Targets) {
        $status = 'dry'
        $freed = 0.0
        $deleted = 0
        $skipped = 0
        $message = ''

        if ($Run) {
            try {
                $temp = $t.Id -in 'temp.user','temp.windows'
                if ($temp -and ($t.Kind -ne 'dir' -or @($t.Paths).Count -ne 1 -or
                    -not (Test-PckitStandardTemp -Id $t.Id -Path $t.Paths[0]))) {
                    throw 'Это не стандартная папка Temp. Ничего не удалено.'
                }
                if ($t.Kind -notin 'info', 'dism') {
                    $expected = if ($null -ne $PreviewMap) { $PreviewMap[$t.Id] } else { $PreviewToken }
                    if (-not $expected) { throw 'Сначала посмотрите список файлов. Ничего не удалено.' }
                    $before = Get-PckitCleanSize -Target $t -ForRemoval -Confirmed $expected
                    if (-not $before.Token -or $expected -cne $before.Token) {
                        throw 'Список изменился. В этой категории ничего не удалено. Проверьте её снова.'
                    }
                }
                if ($t.Kind -eq 'recycle') {
                    Clear-RecycleBin -Force -ErrorAction Stop
                    $freed = [double]$before.SizeMb
                    $deleted = $before.Files
                    $status = 'ok'
                } elseif ($t.Kind -eq 'info') {
                    $status = 'skip'
                    $message = 'удаляется через Параметры Windows'
                } elseif ($t.Kind -eq 'drivers') {
                    $r = Remove-PckitOldDrivers -Run -Reviewed $before.Items
                    $freed = $r.FreedMb
                    $deleted = $r.Deleted
                    $skipped = $r.Skipped
                    $status = if ($r.Skipped -eq 0) { 'ok' } elseif ($r.Deleted) { 'partial' } else { 'fail' }
                    if ($r.Skipped -gt 0) { $message = ('Windows не дала удалить: {0} (они ещё нужны устройствам)' -f $r.Skipped) }
                } elseif ($t.Kind -eq 'dism') {
                    $r = Invoke-PckitDismCleanup
                    $freed = $r.FreedMb
                    if ($r.ExitCode -eq 0 -or $r.ExitCode -eq 3010) {
                        $status = 'ok'
                        if ($r.ExitCode -eq 3010) { $message = 'нужна перезагрузка' }
                    } else {
                        $status = 'fail'
                        $message = ('Dism.exe завершился с кодом {0}' -f $r.ExitCode)
                    }
                } elseif ($t.Kind -in 'dir','files') {
                    $r = Remove-PckitReviewedFiles -Items $before.Items -Temp:$temp
                    $freed = $r.FreedMb
                    $deleted = $r.Deleted
                    $skipped = $r.Skipped
                    $status = if ($skipped -gt 0) { 'partial' } else { 'ok' }
                    if ($skipped) { $message = ('Заняты или изменились после проверки. Пропущено файлов — {0}.' -f $skipped) }
                } else { throw 'Неизвестный вид очистки. Ничего не удалено.' }
            } catch {
                $status = 'fail'
                $message = $_.Exception.Message
            }
        } else {
            $size = Get-PckitCleanSize -Target $t
            $freed = [double]$size.SizeMb
            $deleted = $size.Files
        }

        if ($freed -gt 0) { $totalFreed += $freed }   # -1 (размер неизвестен) в сумму не идёт
        [void]$results.Add([pscustomobject]@{
                Target  = $t
                Status  = $status
                FreedMb = [math]::Round($freed, 1)
                Deleted = $deleted
                Skipped = $skipped
                Message = $message
            })
    }

    return [pscustomobject]@{
        Results  = $results.ToArray()
        FreedMb  = [math]::Round($totalFreed, 1)
        Run      = [bool]$Run
    }
}

# ---------- старые версии драйверов (DriverStore) ----------
# Берём только сторонние пакеты (не входящие в Windows). Группа = один и тот же драйвер:
# исходное имя .inf + производитель + класс устройства. В группе оставляем новейшую версию,
# остальные — кандидаты на удаление, кроме тех, что сейчас назначены какому-либо устройству.
# Удаление — штатный `pnputil /delete-driver oemNN.inf` БЕЗ /force: занятый драйвер Windows не удалит.

function ConvertTo-PckitDriverVersion {
    param([string]$Text)
    try { return [version]$Text } catch { return [version]'0.0' }
}

function Get-PckitDriversInUse {
    $set = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    try {
        foreach ($d in @(Get-CimInstance Win32_PnPSignedDriver -ErrorAction Stop)) {
            if ($d.InfName) { [void]$set.Add([string]$d.InfName) }
        }
    } catch { return $null }
    if ($set.Count -eq 0) { return $null }
    return , $set
}

# пакеты драйверов в формате движка: { Published, Inf, Provider, Class, Version, Date, Folder }
function Get-PckitDriverPackages {
    $list = New-Object System.Collections.ArrayList
    $raw = @()
    try { $raw = @(Get-WindowsDriver -Online -ErrorAction Stop) } catch { return @() }
    foreach ($d in $raw) {
        if ($d.Inbox) { continue }
        $folder = $null
        if ($d.OriginalFileName) { $folder = Split-Path -Parent ([string]$d.OriginalFileName) }
        [void]$list.Add([pscustomobject]@{
                Published = [string]$d.Driver
                Inf       = if ($d.OriginalFileName) { (Split-Path -Leaf ([string]$d.OriginalFileName)).ToLowerInvariant() } else { '' }
                Provider  = [string]$d.ProviderName
                Class     = [string]$d.ClassName
                Version   = [string]$d.Version
                Date      = $d.Date
                Folder    = $folder
            })
    }
    return $list.ToArray()
}

# чистая логика отбора (тестируется без Windows): $Packages — из Get-PckitDriverPackages, $InUse — HashSet имён oemNN.inf
function Select-PckitOldDrivers {
    param($Packages, $InUse)
    $result = New-Object System.Collections.ArrayList
    $groups = @($Packages | Where-Object { $_ -and $_.Inf -and $_.Published -match '^oem\d+\.inf$' } |
            Group-Object { '{0}|{1}|{2}' -f $_.Inf, $_.Provider, $_.Class })
    foreach ($g in $groups) {
        if ($g.Count -lt 2) { continue }
        $sorted = @($g.Group | Sort-Object -Property @{ Expression = { ConvertTo-PckitDriverVersion $_.Version }; Descending = $true }, @{ Expression = { $_.Date }; Descending = $true })
        $newest = $sorted[0]
        foreach ($p in ($sorted | Select-Object -Skip 1)) {
            if ($InUse -and $InUse.Contains([string]$p.Published)) { continue }
            # одинаковая версия — это не «старая», а дубль; его тоже не трогаем, чтобы не гадать
            if ((ConvertTo-PckitDriverVersion $p.Version) -ge (ConvertTo-PckitDriverVersion $newest.Version)) { continue }
            [void]$result.Add([pscustomobject]@{
                    Published = $p.Published
                    Title     = ('{0} ({1})' -f $p.Provider, $p.Class)
                    Inf       = $p.Inf
                    Version   = $p.Version
                    Newest    = $newest.Version
                    Folder    = $p.Folder
                    SizeMb    = 0.0
                })
        }
    }
    return $result.ToArray()
}

function Get-PckitOldDrivers {
    if (-not (Test-PckitAdmin)) { return @() }
    $active = Get-PckitDriversInUse
    if ($null -eq $active) { return @() }
    $old = @(Select-PckitOldDrivers -Packages @(Get-PckitDriverPackages) -InUse $active)
    foreach ($o in $old) {
        if ($o.Folder -and (Test-Path -LiteralPath $o.Folder)) {
            $sum = (Get-ChildItem -LiteralPath $o.Folder -Recurse -File -Force -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum).Sum
            if ($sum) { $o.SizeMb = [math]::Round($sum / 1MB, 1) }
        }
    }
    return $old
}

# для «Проверки»: тот же список, но не чаще раза в 6 часов (перечисление DriverStore медленное)
function Get-PckitOldDriversCached {
    $file = Join-Path $env:LOCALAPPDATA 'pckit\olddrivers-cache.json'
    if (Test-Path -LiteralPath $file) {
        try {
            if (((Get-Date) - (Get-Item -LiteralPath $file).LastWriteTime).TotalHours -lt 6) {
                return @(Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json | Where-Object { $_ })
            }
        } catch { }
    }
    $list = @(Get-PckitOldDrivers)
    try {
        $dir = Split-Path -Parent $file
        if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
        [IO.File]::WriteAllText($file, (ConvertTo-Json -InputObject @($list) -Depth 3), (New-Object System.Text.UTF8Encoding($false)))
    } catch { }
    return $list
}

function Remove-PckitOldDrivers {
    param([switch]$Run, [object[]]$Reviewed)
    # Не запрашиваем другой список после проверки отпечатка.
    if ($Run) {
        if (-not $Reviewed.Count) { throw 'Не подтверждён список драйверов.' }
        $old = $Reviewed
    } else { $old = @(Get-PckitOldDrivers) }
    $freed = 0.0; $deleted = 0; $skipped = 0
    $items = New-Object System.Collections.ArrayList
    foreach ($o in $old) {
        $status = 'dry'; $msg = ''
        if ($Run) {
            if ($o.Published -notmatch '^oem\d+\.inf$') { throw 'Неожиданное имя пакета драйвера.' }
            $pnputil = Join-Path ([Environment]::SystemDirectory) 'pnputil.exe'
            $out = Invoke-PckitNative -WithErrors { & $pnputil /delete-driver $o.Published }
            if ($LASTEXITCODE -eq 0) { $status = 'ok'; $deleted++; $freed += $o.SizeMb }
            else { $status = 'skip'; $skipped++; $msg = (($out | Out-String).Trim() -split "`r?`n" | Select-Object -Last 1) }
        }
        [void]$items.Add([pscustomobject]@{ Driver = $o; Status = $status; Message = $msg })
    }
    if ($Run) { Remove-Item -LiteralPath (Join-Path $env:LOCALAPPDATA 'pckit\olddrivers-cache.json') -Force -ErrorAction SilentlyContinue }
    return [pscustomobject]@{ Items = $items.ToArray(); FreedMb = [math]::Round($freed, 1); Deleted = $deleted; Skipped = $skipped }
}

# рабочие программы: их кэши тоже чистятся здесь
. (Join-Path $PSScriptRoot 'Work.ps1')
