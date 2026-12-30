#Requires -Version 5.1
# pckit engine | journal: every change is recorded so it can be undone exactly
# (ported from CleanPC 2.1: Set-RegTracked / undo.json)

. (Join-Path $PSScriptRoot 'Identity.ps1')
$script:PckitStateRoot = $null
$script:PckitJournalKinds = @('registry', 'regkeys', 'files', 'commands', 'nvidia', 'cs2')

# Журнал старого формата может содержать команды. Не принимаем каталог или файл,
# права на изменение которого есть у обычной учётной записи, даже если он доступен.
function Assert-PckitJournalPath {
    param([string]$Path)
    if ([IO.File]::GetAttributes($Path) -band [IO.FileAttributes]::ReparsePoint) { throw 'путь содержит ссылку' }
    $acl = Get-Acl -LiteralPath $Path -ErrorAction Stop
    $trusted = @('S-1-5-18','S-1-5-32-544')
    $sid = [Security.Principal.SecurityIdentifier]
    if ($acl.GetOwner($sid).Value -notin $trusted) { throw 'проверьте владельца журнала' }
    $write = [Security.AccessControl.FileSystemRights]'Write, Delete, ChangePermissions, TakeOwnership, DeleteSubdirectoriesAndFiles'
    foreach ($rule in $acl.GetAccessRules($true,$true,$sid)) {
        if ($rule.AccessControlType -eq 'Allow' -and ($rule.FileSystemRights -band $write) -and $rule.IdentityReference.Value -notin $trusted) {
            throw 'другие пользователи могут изменить журнал'
        }
    }
}

function Get-PckitStateRoot {
    if ($script:PckitStateRoot) { return $script:PckitStateRoot }
    try {
        $dir = Join-Path $env:ProgramData 'pckit'
        if (-not (Test-PckitAdmin)) { throw 'нужны права администратора' }
        if (-not [IO.Directory]::Exists($dir)) {
            $acl = New-Object Security.AccessControl.DirectorySecurity
            $acl.SetAccessRuleProtection($true,$false)
            foreach ($id in 'S-1-5-18','S-1-5-32-544') {
                $sid = [Security.Principal.SecurityIdentifier]::new($id)
                $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,'FullControl','ContainerInherit, ObjectInherit','None','Allow'))
            }
            $acl.SetOwner($sid)
            [void][IO.Directory]::CreateDirectory($dir,$acl)
        }
        Assert-PckitJournalPath $dir
        foreach ($child in 'undo.json','backup') {
            $p = Join-Path $dir $child
            if (Test-Path -LiteralPath $p -ErrorAction Stop) { Assert-PckitJournalPath $p }
        }
        $probe = Join-Path $dir ([guid]::NewGuid().ToString('N') + '.tmp')
        $stream = [IO.File]::Open($probe,'CreateNew','Write','None')
        try { $stream.WriteByte(1); $stream.Flush($true) }
        finally { $stream.Dispose(); [IO.File]::Delete($probe) }
        $script:PckitStateRoot = $dir
        return $dir
    } catch {
        throw ("Журнал недоступен. Ничего не меняли. Проверьте права на папку {0} и свободное место. Подробности: {1}" -f $dir, $_.Exception.Message)
    }
}

function New-PckitJournal {
    return [ordered]@{
        created  = (Get-Date).ToString('s')
        computer = $env:COMPUTERNAME
        registry = New-Object System.Collections.ArrayList
        regkeys  = New-Object System.Collections.ArrayList
        files    = New-Object System.Collections.ArrayList
        commands = New-Object System.Collections.ArrayList
        nvidia   = New-Object System.Collections.ArrayList
        cs2      = New-Object System.Collections.ArrayList
    }
}

function Read-PckitJournal {
    $path = Join-Path (Get-PckitStateRoot) 'undo.json'
    # A sharing violation, access error or invalid document must never reset the undo history.
    try {
        $raw = [IO.File]::ReadAllText($path, [Text.Encoding]::UTF8)
    } catch [IO.FileNotFoundException] {
        return (New-PckitJournal)
    } catch {
        throw ("Журнал отката недоступен. Закройте другие копии Nolagi и повторите попытку. Файл: {0}" -f $path)
    }
    try {
        if (-not $raw.TrimStart().StartsWith('{')) { throw 'not an object' }
        $jsonOptions = @{}
        if ((Get-Command ConvertFrom-Json).Parameters.ContainsKey('DateKind')) { $jsonOptions.DateKind = 'String' }
        $data = ConvertFrom-Json $raw @jsonOptions -ErrorAction Stop
        $known = 0
        foreach ($k in $script:PckitJournalKinds) {
            if ($data.PSObject.Properties[$k]) {
                if ($data.$k -isnot [array]) { throw 'invalid collection' }
                $known++
            }
        }
        if (-not $known) { throw 'no collections' }
    } catch {
        throw ("Не удалось прочитать журнал отката. Исходный файл сохранён. Проверьте резервную копию: {0}" -f $path)
    }

    $journal = New-PckitJournal
    if ($data.created) { $journal.created = [string]$data.created }
    foreach ($k in $script:PckitJournalKinds) {
        foreach ($e in @($data.$k)) { if ($e) { [void]$journal.$k.Add($e) } }
    }
    return $journal
}

function Save-PckitJournal {
    param($Journal)
    $path = Join-Path (Get-PckitStateRoot) 'undo.json'
    $pending = '{0}.{1}.tmp' -f $path, [guid]::NewGuid().ToString('N')
    try {
        $json = $Journal | ConvertTo-Json -Depth 8 -ErrorAction Stop
        $bytes = [Text.Encoding]::UTF8.GetBytes($json)
        $stream = [IO.File]::Open($pending, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try {
            $stream.Write($bytes, 0, $bytes.Length)
            $stream.Flush($true)
        } finally { $stream.Dispose() }
        if ([IO.File]::Exists($path)) { [IO.File]::Replace($pending, $path, [NullString]::Value) }
        else { [IO.File]::Move($pending, $path) }
    } finally {
        try { [IO.File]::Delete($pending) } catch { }
    }
    return $path
}

function Add-PckitJournalEntry {
    param($Journal, [string]$Kind, $Entry)

    if ($script:PckitCurrentAct) {
        $Entry | Add-Member -NotePropertyName act -NotePropertyValue $script:PckitCurrentAct
        $Entry.at = (Get-Date).ToString('yyyy-MM-ddTHH:mm:ss.fffffff')
    }
    $entries = $Journal.$Kind
    $index = $entries.Add($Entry)
    if ($script:PckitCurrentAct -or $script:PckitWriteJournalBeforeChange) {
        try { [void](Save-PckitJournal -Journal $Journal) }
        catch {
            $entries.RemoveAt($index)
            throw ('Не удалось записать данные для отката: {0}' -f $_.Exception.Message)
        }
    }
}

function Test-PckitJournalEmpty {
    param($Journal)
    return (Get-PckitJournalCount -Journal $Journal) -eq 0
}

function Get-PckitJournalCount {
    param($Journal)
    $n = 0
    foreach ($k in $script:PckitJournalKinds) { $n += @($Journal.$k | Where-Object { $_ }).Count }
    return $n
}

function Test-PckitRegValue {
    param([string]$Path, [string]$Name)
    if (-not (Test-Path -LiteralPath $Path)) { return $false }
    $item = Get-Item -LiteralPath $Path -ErrorAction SilentlyContinue
    if (-not $item) { return $false }
    return ($item.GetValueNames() -contains $Name)
}

# запись значения; пустое имя = значение «по умолчанию» ключа (New-ItemProperty пустое имя не принимает)
function Set-PckitRegValueRaw {
    param([string]$Path, [string]$Name, $Value, [string]$Type)
    if ($Name -eq '') {
        New-ItemProperty -LiteralPath $Path -Name '(default)' -Value $Value -PropertyType $Type -Force | Out-Null
    } else {
        New-ItemProperty -LiteralPath $Path -Name $Name -Value $Value -PropertyType $Type -Force | Out-Null
    }
}

# удаление значения; пустое имя = только значение «по умолчанию» (Clear-Item стёр бы все значения ключа)
function Remove-PckitRegValueRaw {
    param([string]$Path, [string]$Name)
    if ($Name -eq '') {
        # Remove-ItemProperty не умеет удалять «(по умолчанию)» — через .NET, остальные значения ключа не трогаем
        $full = (Get-Item -LiteralPath $Path -ErrorAction Stop).Name
        $hive = $full.Substring(0, $full.IndexOf('\'))
        $root = switch ($hive) {
            'HKEY_CURRENT_USER'  { [Microsoft.Win32.Registry]::CurrentUser }
            'HKEY_LOCAL_MACHINE' { [Microsoft.Win32.Registry]::LocalMachine }
            'HKEY_CLASSES_ROOT'  { [Microsoft.Win32.Registry]::ClassesRoot }
            'HKEY_USERS'         { [Microsoft.Win32.Registry]::Users }
            default              { throw ('неизвестный раздел реестра: ' + $hive) }
        }
        $key = $root.OpenSubKey($full.Substring($hive.Length + 1), $true)
        if (-not $key) { throw ('нет доступа к ' + $full) }
        try { $key.DeleteValue('', $false) } finally { $key.Close() }
    }
    else { Remove-ItemProperty -LiteralPath $Path -Name $Name -Force -ErrorAction Stop }
}

# самый верхний ещё не существующий родитель пути (его создаст запись) — чтобы откат убрал пустые ключи
function Get-PckitMissingRoot {
    param([string]$Path)
    if (Test-Path -LiteralPath $Path) { return $null }
    $missing = $Path
    $cur = $Path
    while ($true) {
        $parent = Split-Path -Parent $cur
        if (-not $parent -or $parent -eq $cur -or $parent -match '^[A-Za-z]+:\\?$') { break }
        if (Test-Path -LiteralPath $parent) { break }
        $missing = $parent
        $cur = $parent
    }
    return $missing
}

function Get-PckitRegValueInfo {
    param([string]$Path, [string]$Name)
    $item = Get-Item -LiteralPath $Path -ErrorAction SilentlyContinue
    if (-not $item) { return $null }
    if (-not ($item.GetValueNames() -contains $Name)) { return $null }
    return [pscustomobject]@{
        Existed = $true
        Type    = $item.GetValueKind($Name).ToString()
        Value   = $item.GetValue($Name)
    }
}

function Add-PckitRegTracked {
    param(
        $Journal,
        [string]$Path,
        [string]$Name,
        $Value,
        [string]$Type = 'DWord'
    )

    $already = $null
    # одно значение пишем один раз за партию; в новой партии — снова (её «до» нужно для отката только этой партии)
    foreach ($e in $Journal.registry) {
        if ($script:PckitBatchSince -and [string]$e.at -lt $script:PckitBatchSince) { continue }
        # запись другого действия этой же партии — не наша: у каждого действия своё «до» (откат по одному)
        if ($script:PckitCurrentAct -and [string]$e.act -and [string]$e.act -ne $script:PckitCurrentAct) { continue }
        if ($e.path -ieq $Path -and $e.name -ieq $Name) { $already = $e; break }
    }
    if (-not $already) {
        $info = Get-PckitRegValueInfo -Path $Path -Name $Name
        # только для значения «по умолчанию» (пустое имя): пустой ключ сам по себе меняет поведение Windows
        $madeRoot = if ($Name -eq '') { Get-PckitMissingRoot -Path $Path } else { $null }
        $entry = [pscustomobject]@{
            path    = $Path
            name    = $Name
            existed = [bool]($info -and $info.Existed)
            type    = if ($info) { $info.Type } else { $null }
            value   = if ($info) { $info.Value } else { $null }
            at      = (Get-Date).ToString('s')
        }
        # ключи, которых до нас не было: при откате пустые убираем
        if ($madeRoot) { $entry | Add-Member -NotePropertyName createdRoot -NotePropertyValue $madeRoot }
        Add-PckitJournalEntry -Journal $Journal -Kind registry -Entry $entry
    }

    if (-not (Test-Path -LiteralPath $Path)) { New-Item -Path $Path -Force -ErrorAction SilentlyContinue | Out-Null }
    Set-PckitRegValueRaw -Path $Path -Name $Name -Value $Value -Type $Type
}

function Remove-PckitRegTracked {
    param($Journal, [string]$Path, [string]$Name)

    $already = $null
    # одно значение пишем один раз за партию; в новой партии — снова (её «до» нужно для отката только этой партии)
    foreach ($e in $Journal.registry) {
        if ($script:PckitBatchSince -and [string]$e.at -lt $script:PckitBatchSince) { continue }
        # запись другого действия этой же партии — не наша: у каждого действия своё «до» (откат по одному)
        if ($script:PckitCurrentAct -and [string]$e.act -and [string]$e.act -ne $script:PckitCurrentAct) { continue }
        if ($e.path -ieq $Path -and $e.name -ieq $Name) { $already = $e; break }
    }
    if (-not $already -and (Test-PckitRegValue -Path $Path -Name $Name)) {
        $info = Get-PckitRegValueInfo -Path $Path -Name $Name
        Add-PckitJournalEntry -Journal $Journal -Kind registry -Entry ([pscustomobject]@{
                path    = $Path
                name    = $Name
                existed = $true
                type    = $info.Type
                value   = $info.Value
                at      = (Get-Date).ToString('s')
            })
    }
    if (Test-PckitRegValue -Path $Path -Name $Name) {
        try { Remove-PckitRegValueRaw -Path $Path -Name $Name } catch { }
    }
}

function Add-PckitFileTracked {
    param($Journal, [string]$Target, [string]$BackupPath)
    if (-not $BackupPath) { return }
    [void]$Journal.files.Add([pscustomobject]@{
            target = $Target
            backup = $BackupPath
            at     = (Get-Date).ToString('s')
        })
}

function Add-PckitRegKeyTracked {
    param($Journal, [string]$Key, [string]$BackupFile)
    [void]$Journal.regkeys.Add([pscustomobject]@{
            key    = $Key
            backup = $BackupFile
            at     = (Get-Date).ToString('s')
        })
}

function Add-PckitCommandTracked {
    param($Journal, [string]$Undo, [string]$Note = '')
    Add-PckitJournalEntry -Journal $Journal -Kind commands -Entry ([pscustomobject]@{
            undo = $Undo
            note = $Note
            at   = (Get-Date).ToString('s')
        })
}

function Get-PckitUndoPlan {
    param($Journal)

    $plan = New-Object System.Collections.ArrayList
    foreach ($e in @($Journal.files)) {
        if (-not $e) { continue }
        [void]$plan.Add([pscustomobject]@{
                Kind  = 'файл'
                Title = [string]$e.target
                Detail = if (Test-Path -LiteralPath $e.backup) { 'вернуть из бэкапа' } else { 'бэкап не найден — пропустить' }
            })
    }
    foreach ($e in @($Journal.regkeys)) {
        if (-not $e) { continue }
        [void]$plan.Add([pscustomobject]@{
                Kind  = 'ветка реестра'
                Title = [string]$e.key
                Detail = if (Test-Path -LiteralPath $e.backup) { 'импортировать сохранённую копию' } else { 'копия не найдена — пропустить' }
            })
    }
    foreach ($e in @($Journal.registry)) {
        if (-not $e) { continue }
        $what = if ($e.existed) { 'вернуть значение' } else { 'удалить значение (его не было)' }
        [void]$plan.Add([pscustomobject]@{
                Kind  = 'параметр'
                Title = ('{0} :: {1}' -f $e.path, $e.name).Replace('HKEY_CURRENT_USER', 'HKCU').Replace('HKEY_LOCAL_MACHINE', 'HKLM')
                Detail = $what
            })
    }
    foreach ($e in @($Journal.commands)) {
        if (-not $e) { continue }
        [void]$plan.Add([pscustomobject]@{
                Kind  = 'команда'
                Title = [string]$e.undo
                Detail = [string]$e.note
            })
    }
    foreach ($e in @($Journal.nvidia)) {
        if (-not $e) { continue }
        [void]$plan.Add([pscustomobject]@{
                Kind  = 'видеокарта'
                Title = ('NVIDIA {0}: {1}' -f $e.exe, $e.title)
                Detail = if ([string]$e.restore -eq 'value') { 'вернуть прежнее значение' } else { 'вернуть «как в драйвере»' }
            })
    }
    foreach ($e in @($Journal.cs2)) {
        if (-not $e) { continue }
        [void]$plan.Add([pscustomobject]@{ Kind = 'CS2'; Title = (Get-PckitCs2EntryTitle $e); Detail = 'убрать только то, что добавил pckit' })
    }
    return $plan.ToArray()
}

# одна команда отката: { Status = ok|skip|fail; Message }
# то, чего в системе больше нет (задачу удалило обновление Windows, службу — удаление программы), вернуть нельзя: это пропуск, а не ошибка
function Invoke-PckitUndoCommand {
    param([string]$Undo)
    $res = { param($s, $m) [pscustomobject]@{ Status = $s; Message = $m } }

    # запуск службы — средствами PowerShell: «уже запущена» не считаем ошибкой (net start вернул бы код 2)
    if ($Undo -match '^net start "(.+)"$') {
        $name = $matches[1]
        $svc = Get-Service -Name $name -ErrorAction SilentlyContinue
        if (-not $svc) { return (& $res 'skip' 'службы больше нет') }
        if ([string]$svc.Status -eq 'Running') { return (& $res 'ok' 'уже запущена') }
        try { Start-Service -Name $name -ErrorAction Stop; return (& $res 'ok' '') }
        catch { return (& $res 'fail' $_.Exception.Message) }
    }
    if ($Undo -match '^del /f /q "(.+)"$' -and -not (Test-Path -LiteralPath $matches[1])) { return (& $res 'skip' 'файла уже нет') }

    Invoke-PckitNative { & cmd /c $Undo } | Out-Null
    $code = $LASTEXITCODE
    if ($code -eq 0) { return (& $res 'ok' '') }

    if ($Undo -match '^schtasks /Change /TN "(.+)" /(ENABLE|DISABLE)$') {
        Invoke-PckitNative { & schtasks /Query /TN $matches[1] } | Out-Null
        if ($LASTEXITCODE -ne 0) { return (& $res 'skip' 'задачи больше нет') }
    }
    if ($Undo -match '^sc config "(.+?)" ') {
        Invoke-PckitNative { & sc.exe query $matches[1] } | Out-Null
        if ($LASTEXITCODE -eq 1060) { return (& $res 'skip' 'службы больше нет') }
    }
    return (& $res 'fail' ("код $code"))
}

# порядок отката команд: последнее изменение — первым (иначе прежняя схема питания перекрывалась бы более новой записью);
# запуск служб — в самом конце, когда им уже вернули тип запуска
function Get-PckitUndoCommandOrder {
    param($Commands)
    $list = @($Commands | Where-Object { $_ })
    [array]::Reverse($list)
    $late = @($list | Where-Object { [string]$_.undo -match '^net start ' })
    $early = @($list | Where-Object { [string]$_.undo -notmatch '^net start ' })
    return , @($early + $late)
}

function Restore-PckitJournal {
    param($Journal, [switch]$Run, [string]$Since, [string]$ActionId)

    # -Since: откатить только то, что записано начиная с этого времени (последняя партия)
    # -ActionId: откатить только записи одного действия (поле act, ставит Invoke-PckitActions)
    $sel = New-PckitJournal
    $rest = New-PckitJournal
    $rest.created = [string]$Journal.created
    foreach ($k in $script:PckitJournalKinds) {
        foreach ($e in @($Journal.$k)) {
            if (-not $e) { continue }
            $pick = if ($ActionId) { [string]$e.act -eq $ActionId } else { -not $Since -or [string]$e.at -ge $Since }
            if ($pick) { [void]$sel.$k.Add($e) } else { [void]$rest.$k.Add($e) }
        }
    }
    # откат одного действия, когда то же значение потом меняло другое действие: значение не трогаем
    # (оно сейчас принадлежит более позднему), а наше «как было до pckit» передаём его записи —
    # тогда выключение позднего действия вернёт настоящее исходное значение
    $chained = 0
    if ($ActionId) {
        $keyOf = @{
            registry = { param($x) ('{0}|{1}' -f ([string]$x.path).ToLowerInvariant(), ([string]$x.name).ToLowerInvariant()) }
            nvidia   = { param($x) ('{0}|{1}' -f ([string]$x.exe).ToLowerInvariant(), [string]$x.id) }
        }
        foreach ($k in $keyOf.Keys) {
            $keepSel = New-Object System.Collections.ArrayList
            # Journal order resolves ties when several writes share the same second.
            $owners = @{}
            $entries = @($Journal.$k)
            [array]::Reverse($entries)
            foreach ($e in $entries) {
                if (-not $e) { continue }
                $key = & $keyOf[$k] $e
                if ($e.act -ne $ActionId) { $owners[$key] = $e; continue }
                $later = $owners[$key]
                if (-not $later) { $keepSel.Insert(0, $e); continue }
                if ($k -eq 'registry') { $later.existed = $e.existed; $later.type = $e.type; $later.value = $e.value; if ($e.createdRoot) { $later | Add-Member -NotePropertyName createdRoot -NotePropertyValue $e.createdRoot -Force } }
                else { $later.restore = $e.restore; $later.value = $e.value }
                $chained++
            }
            $sel.$k = $keepSel
        }
    }
    $original = $Journal
    $Journal = $sel
    # что не получилось вернуть — остаётся в журнале для повтора; вернувшееся и невозвратимое (skip) — убираем
    $keep = New-PckitJournal

    $result = New-Object System.Collections.ArrayList
    $ok = 0
    $failed = 0
    $note = {
        param($Kind, $Title, $Status, $Msg, $ListName, $Entry)
        if ($Status -eq 'ok') { $script:__ok++ } elseif ($Status -eq 'fail') { $script:__failed++; [void]$keep.$ListName.Add($Entry) }
        [void]$result.Add([pscustomobject]@{ Kind = $Kind; Title = $Title; Status = $Status; Message = $Msg; Act = $(if ($Entry) { [string]$Entry.act } else { '' }) })
    }
    $script:__ok = 0; $script:__failed = 0
    # переданное более поздней настройке — тоже «вернули»: значение уже не наше
    for ($c = 0; $c -lt $chained; $c++) { & $note 'параметр' 'передан более поздней настройке' 'ok' '' 'registry' $null }

    # CS2: убрать только своё (параметр запуска, блок в autoexec.cfg), остальное пользователя не трогаем
    $cs2 = @($Journal.cs2)
    [array]::Reverse($cs2)
    foreach ($e in $cs2) {
        if (-not $e) { continue }
        $status = 'dry'; $msg = ''
        if ($Run) { $r = Restore-PckitCs2Entry -Entry $e; $status = $r.Status; $msg = $r.Message }
        & $note 'CS2' (Get-PckitCs2EntryTitle $e) $status $msg 'cs2' $e
    }

    # files: newest first
    $files = @($Journal.files)
    [array]::Reverse($files)
    foreach ($e in $files) {
        if (-not $e) { continue }
        $status = 'dry'
        $msg = ''
        if ($Run) {
            try {
                if (Test-Path -LiteralPath $e.backup) {
                    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $e.target) -ErrorAction Stop | Out-Null
                    $saved = $null
                    if (Test-Path -LiteralPath $e.target -ErrorAction Stop) {
                        $side = $e.target.TrimEnd([char[]]@('/', '\')) + '.nolagi-' + [guid]::NewGuid().ToString('N')
                        Move-Item -LiteralPath $e.target -Destination $side -ErrorAction Stop
                        $saved = $side
                        $msg = "предыдущая версия сохранена: $saved"
                    }
                    try {
                        Move-Item -LiteralPath $e.backup -Destination $e.target -ErrorAction Stop
                    } catch {
                        if ($saved -and !(Test-Path -LiteralPath $e.target)) {
                            try { Move-Item -LiteralPath $saved -Destination $e.target -ErrorAction Stop }
                            catch { throw "Не удалось вернуть текущую версию. Она сохранена: $saved" }
                        } elseif ($saved) { throw "Ошибка восстановления. Текущая версия сохранена: $saved" }
                        throw
                    }
                    $status = 'ok'
                } else {
                    $status = 'fail'; $msg = 'резервная копия файла не найдена'
                }
            } catch {
                $status = 'fail'; $msg = $_.Exception.Message
            }
        }
        & $note 'файл' ([string]$e.target) $status $msg 'files' $e
    }

    # registry keys
    $keys = @($Journal.regkeys)
    [array]::Reverse($keys)
    foreach ($e in $keys) {
        if (-not $e) { continue }
        $status = 'dry'
        $msg = ''
        if ($Run) {
            try {
                if (Test-Path -LiteralPath $e.backup) {
                    Invoke-PckitNative { & reg import $e.backup } | Out-Null
                    if ($LASTEXITCODE -eq 0) { $status = 'ok' } else { $status = 'fail'; $msg = "reg код $LASTEXITCODE" }
                } else {
                    $status = 'fail'; $msg = 'резервная копия ветки реестра не найдена'
                }
            } catch {
                $status = 'fail'; $msg = $_.Exception.Message
            }
        }
        & $note 'ветка реестра' ([string]$e.key) $status $msg 'regkeys' $e
    }

    # registry values: reverse order
    $values = @($Journal.registry)
    [array]::Reverse($values)
    foreach ($e in $values) {
        if (-not $e) { continue }
        $status = 'dry'
        $msg = ''
        if ($Run) {
            try {
                if ($e.existed) {
                    if (-not (Test-Path -LiteralPath $e.path)) { New-Item -Path $e.path -Force | Out-Null }
                    # после JSON массивы приходят как object[] — возвращаем нужный тип реестра
                    $val = $e.value
                    switch ([string]$e.type) {
                        'Binary'      { $val = [byte[]]@($val) }
                        'MultiString' { $val = [string[]]@($val) }
                        'DWord'       { $val = [int]$val }
                        'QWord'       { $val = [long]$val }
                    }
                    Set-PckitRegValueRaw -Path $e.path -Name ([string]$e.name) -Value $val -Type ([string]$e.type)
                } else {
                    if (Test-PckitRegValue -Path $e.path -Name $e.name) {
                        Remove-PckitRegValueRaw -Path $e.path -Name ([string]$e.name)
                    }
                    # ключи, созданные самим pckit: убираем, если в них не осталось значений
                    if ($e.createdRoot -and (Test-Path -LiteralPath $e.createdRoot)) {
                        $left = @(Get-Item -LiteralPath $e.createdRoot) + @(Get-ChildItem -LiteralPath $e.createdRoot -Recurse -ErrorAction SilentlyContinue)
                        $busy = @($left | Where-Object { $_.ValueCount -gt 0 })
                        if ($busy.Count -eq 0) { Remove-Item -LiteralPath $e.createdRoot -Recurse -Force -ErrorAction SilentlyContinue }
                    }
                }
                $status = 'ok'
            } catch {
                $status = 'fail'
                $msg = if (Get-Command Format-PckitRegError -ErrorAction SilentlyContinue) { Format-PckitRegError -Err $_ -Path ([string]$e.path) } else { $_.Exception.Message }
            }
        }
        & $note 'параметр' ('{0} :: {1}' -f $e.path, $e.name) $status $msg 'registry' $e
    }

    # commands
    foreach ($e in (Get-PckitUndoCommandOrder -Commands $Journal.commands)) {
        $status = 'dry'
        $msg = ''
        if ($Run) {
            try { $r = Invoke-PckitUndoCommand -Undo ([string]$e.undo); $status = $r.Status; $msg = $r.Message }
            catch { $status = 'fail'; $msg = $_.Exception.Message }
        }
        & $note 'команда' ([string]$e.undo) $status $msg 'commands' $e
    }

    # профиль драйвера NVIDIA
    if (@($Journal.nvidia | Where-Object { $_ }).Count) {
        foreach ($r in @(Restore-PckitNvidiaJournal -Entries @($Journal.nvidia) -Run:$Run)) {
            & $note $r.Kind $r.Title $r.Status $r.Message 'nvidia' $r.Entry
        }
    }
    $ok = $script:__ok; $failed = $script:__failed

    if ($Run) {
        # в журнале остаются более ранние партии и то, что не удалось вернуть
        # Retrying in reverse order twice would restore the wrong values on stacked changes.
        foreach ($k in $script:PckitJournalKinds) {
            if (-not $keep.$k.Count) { continue }
            $remaining = New-Object System.Collections.ArrayList
            foreach ($e in $original.$k) {
                if ($rest.$k.Contains($e) -or $keep.$k.Contains($e)) { [void]$remaining.Add($e) }
            }
            $rest.$k = $remaining
        }
        Save-PckitJournal -Journal $rest | Out-Null
    }

    return [pscustomobject]@{
        Items  = $result.ToArray()
        Ok     = $ok
        Failed = $failed
        Run    = [bool]$Run
    }
}
function Get-PckitJournalSummary {
    param($Journal)

    $rows = New-Object System.Collections.ArrayList
    $short = {
        param($Path)
        ([string]$Path).Replace('HKEY_CURRENT_USER', 'HKCU').Replace('HKEY_LOCAL_MACHINE', 'HKLM')
    }

    foreach ($e in @($Journal.registry)) {
        if (-not $e) { continue }
        $was = if ($e.existed) { '{0}' -f $e.value } else { 'не было' }
        [void]$rows.Add([pscustomobject]@{
                At     = [string]$e.at
                Kind   = 'параметр'
                Title  = ('{0} :: {1}' -f (& $short $e.path), $e.name)
                Detail = ('было: {0}' -f $was)
            })
    }
    foreach ($e in @($Journal.regkeys)) {
        if (-not $e) { continue }
        [void]$rows.Add([pscustomobject]@{
                At = [string]$e.at; Kind = 'ветка реестра'; Title = (& $short $e.key); Detail = 'импортирована копия'
            })
    }
    foreach ($e in @($Journal.files)) {
        if (-not $e) { continue }
        [void]$rows.Add([pscustomobject]@{
                At = [string]$e.at; Kind = 'файл'; Title = [string]$e.target; Detail = 'заменён, старая версия в бэкапе'
            })
    }
    foreach ($e in @($Journal.commands)) {
        if (-not $e) { continue }
        [void]$rows.Add([pscustomobject]@{
                At = [string]$e.at; Kind = 'команда'; Title = [string]$e.undo; Detail = [string]$e.note
            })
    }
    foreach ($e in @($Journal.nvidia)) {
        if (-not $e) { continue }
        $was = if ([string]$e.restore -eq 'value') { ('0x{0:X}' -f [uint32]$e.value) } else { 'как в драйвере' }
        [void]$rows.Add([pscustomobject]@{
                At = [string]$e.at; Kind = 'видеокарта'; Title = ('NVIDIA {0}: {1}' -f $e.exe, $e.title); Detail = ('было: {0}' -f $was)
            })
    }

    foreach ($e in @($Journal.cs2)) {
        if (-not $e) { continue }
        [void]$rows.Add([pscustomobject]@{
                At = [string]$e.at; Kind = 'CS2'; Title = (Get-PckitCs2EntryTitle $e)
                Detail = $(if ([string]$e.kind -eq 'launch') { 'было: без этих параметров' } elseif ($e.created) { 'было: файла не было' } else { 'было: без блока pckit' })
            })
    }
    return $rows.ToArray()
}
# профиль драйвера NVIDIA: запись и откат (journal.nvidia)
. (Join-Path $PSScriptRoot 'Nvidia.ps1')
# CS2: autoexec.cfg и параметры запуска (journal.cs2)
. (Join-Path $PSScriptRoot 'Cs2.ps1')
