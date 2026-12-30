#Requires -Version 5.1
# pckit engine | journal: every change is recorded so it can be undone exactly
# (ported from CleanPC 2.1: Set-RegTracked / undo.json)

. (Join-Path $PSScriptRoot 'Identity.ps1')
. (Join-Path $PSScriptRoot 'Operations.ps1')
$script:PckitUnverified = @()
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
        pending  = $null         # прерванная операция этого пользователя
        pendingOthers = @()      # и других пользователей этого ПК: их увидят они сами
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
        throw ("История изменений недоступна. Закройте другие копии Nolagi и повторите попытку. Файл: {0}" -f $path)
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
        throw ("Не удалось прочитать историю изменений. Исходный файл сохранён. Проверьте резервную копию: {0}" -f $path)
    }

    $journal = New-PckitJournal
    if ($data.created) { $journal.created = [string]$data.created }
    foreach ($k in $script:PckitJournalKinds) {
        foreach ($e in @($data.$k)) { if ($e) { [void]$journal.$k.Add($e) } }
    }
    foreach ($p in @($data.pending) + @($data.pendingOthers)) {
        if (-not $p -or -not $p.id) { continue }
        if (-not $journal.pending -and (Test-PckitVisibleEntry $p) -and -not (Test-PckitLegacyEntry $p)) { $journal.pending = $p }
        else { $journal.pendingOthers += $p }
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

    Set-PckitEntryField $Entry 'ownerSid' (Get-PckitOwnerSid)
    if ($script:PckitOperationId) { Set-PckitEntryField $Entry 'operationId' $script:PckitOperationId }
    if ($script:PckitCurrentTitle) { Set-PckitEntryField $Entry 'actTitle' $script:PckitCurrentTitle }
    if ($script:PckitCurrentAct) {
        Set-PckitEntryField $Entry 'act' $script:PckitCurrentAct
        $Entry.at = (Get-Date).ToString('yyyy-MM-ddTHH:mm:ss.fffffff')
    }
    $entries = $Journal.$Kind
    $index = $entries.Add($Entry)
    if ($script:PckitCurrentAct -or $script:PckitWriteJournalBeforeChange) {
        try { [void](Save-PckitJournal -Journal $Journal) }
        catch {
            $entries.RemoveAt($index)
            throw ('Не удалось сохранить прежние значения: {0}' -f $_.Exception.Message)
        }
    }
    if ($Kind -ne 'registry') { $script:PckitUnverified = @($script:PckitUnverified) + [pscustomobject]@{ Kind = $Kind; Entry = $Entry } }
}

function Test-PckitJournalEmpty {
    param($Journal)
    return (Get-PckitJournalCount -Journal $Journal) -eq 0
}

# сколько изменений может вернуть этот пользователь; чужие записи не считаем и не показываем
function Get-PckitJournalCount {
    param($Journal)
    $n = 0
    foreach ($k in $script:PckitJournalKinds) { $n += @($Journal.$k | Where-Object { Test-PckitVisibleEntry $_ }).Count }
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
        # переменные вида %SystemRoot% не раскрываем: иначе возврат записал бы готовый путь
        Value   = $item.GetValue($Name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
    }
}

# запись этой же операции и этого же действия об этом же значении: «как было» храним одно, первое.
# В новой операции запись новая — иначе вернуть только её было бы нельзя. Чужие и старые записи не трогаем.
function Test-PckitSameBatch {
    param($Entry)
    if (-not (Test-PckitVisibleEntry $Entry) -or (Test-PckitLegacyEntry $Entry)) { return $false }
    if ($script:PckitOperationId) { if ([string]$Entry.operationId -ne $script:PckitOperationId) { return $false } }
    elseif ($script:PckitBatchSince -and [string]$Entry.at -lt $script:PckitBatchSince) { return $false }
    # запись другого действия — не наша: у каждого действия своё «до» (возврат по одному)
    return (-not $script:PckitCurrentAct -or -not [string]$Entry.act -or [string]$Entry.act -eq $script:PckitCurrentAct)
}

# записать в журнал «было» и «поставим» для значения реестра. При продолжении прерванной операции запись уже есть:
# если с тех пор значение изменил кто-то другой, не затираем его
function Add-PckitRegEntry {
    param($Journal, [string]$Path, [string]$Name, [string]$Field, [bool]$ExpectedExists, $Expected, [string]$ExpectedType)
    $entry = $null
    foreach ($e in $Journal.registry) {
        if ($e.path -ieq $Path -and $e.name -ieq $Name -and [string]$e.field -ieq $Field -and (Test-PckitSameBatch $e)) { $entry = $e; break }
    }
    if ($entry) {
        if ((Get-PckitEntryState registry $entry).Status -eq 'conflict') { throw 'Значение изменила другая программа. Оставлено как есть.' }
        Set-PckitEntryField $entry 'expectedExists' $ExpectedExists
        Set-PckitEntryField $entry 'expected' $Expected
        Set-PckitEntryField $entry 'expectedType' $ExpectedType
        Set-PckitEntryField $entry 'verified' $false
        return $entry
    }
    $info = Get-PckitRegValueInfo -Path $Path -Name $Name
    # только для значения «по умолчанию» (пустое имя): пустой ключ сам по себе меняет поведение Windows
    $madeRoot = if ($ExpectedExists -and $Name -eq '') { Get-PckitMissingRoot -Path $Path } else { $null }
    $entry = [pscustomobject]@{
        path    = $Path
        name    = $Name
        existed = [bool]($info -and $info.Existed)
        type    = if ($info) { $info.Type } else { $null }
        value   = if ($info) { $info.Value } else { $null }
        at      = (Get-Date).ToString('s')
        field   = $Field
        expectedExists = $ExpectedExists
        expectedType   = $ExpectedType
        expected       = $Expected
        verified       = $false
    }
    # ключи, которых до нас не было: при откате пустые убираем
    if ($madeRoot) { $entry | Add-Member -NotePropertyName createdRoot -NotePropertyValue $madeRoot }
    Add-PckitJournalEntry -Journal $Journal -Kind registry -Entry $entry
    return $entry
}

function Confirm-PckitRegEntry {
    param($Journal, $Entry)
    if ((Get-PckitEntryState registry $Entry).Status -ne 'ok') { throw 'Windows не подтвердила запись значения.' }
    $Entry.verified = $true
    if ($script:PckitCurrentAct -or $script:PckitWriteJournalBeforeChange) { [void](Save-PckitJournal -Journal $Journal) }
}

function Add-PckitRegTracked {
    param(
        $Journal,
        [string]$Path,
        [string]$Name,
        $Value,
        [string]$Type = 'DWord',
        [string]$Field = ''   # поле составной строки («a=1;b=2;»): сравниваем и возвращаем только его
    )
    $entry = Add-PckitRegEntry -Journal $Journal -Path $Path -Name $Name -Field $Field -ExpectedExists $true -Expected $Value -ExpectedType $Type
    if (-not (Test-Path -LiteralPath $Path)) { New-Item -Path $Path -Force -ErrorAction SilentlyContinue | Out-Null }
    Set-PckitRegValueRaw -Path $Path -Name $Name -Value $Value -Type $Type
    Confirm-PckitRegEntry -Journal $Journal -Entry $entry
}

function Remove-PckitRegTracked {
    param($Journal, [string]$Path, [string]$Name)
    if (-not (Test-PckitRegValue -Path $Path -Name $Name)) { return }
    $entry = Add-PckitRegEntry -Journal $Journal -Path $Path -Name $Name -ExpectedExists $false
    Remove-PckitRegValueRaw -Path $Path -Name $Name
    Confirm-PckitRegEntry -Journal $Journal -Entry $entry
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
    # -Probe: что прочитать, чтобы сравнить (см. Read-PckitProbe); -Previous/-Expected — было и поставили
    param($Journal, [string]$Undo, [string]$Note = '', [string]$Probe = '', [string]$Previous = '', [string]$Expected = '')
    # продолжение прерванной операции: первое «как было» уже записано
    foreach ($e in @($Journal.commands)) {
        if ($Probe -and $script:PckitOperationId -and [string]$e.probe -eq $Probe -and (Test-PckitSameBatch $e) -and ($Probe -ne 'plan' -or [string]$e.undo -eq $Undo)) { return }
    }
    $entry = [pscustomobject]@{ undo = $Undo; note = $Note; at = (Get-Date).ToString('s') }
    if ($Probe) {
        $entry | Add-Member -NotePropertyMembers ([ordered]@{ probe = $Probe; previous = $Previous; expected = $Expected; verified = $false })
    }
    Add-PckitJournalEntry -Journal $Journal -Kind commands -Entry $entry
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

# вернуть прежнее значение реестра; в составной строке — только своё поле
function Restore-PckitRegistryEntry {
    param($Entry, [bool]$AlreadyBack)
    if (-not $AlreadyBack) {
        $value = $Entry.value; $type = [string]$Entry.type; $write = [bool]$Entry.existed
        if ($Entry.field) {
            $now = Get-PckitRegValueInfo -Path $Entry.path -Name ([string]$Entry.name)
            $value = Get-PckitRestoredText -Entry $Entry -Text $(if ($now) { [string]$now.Value } else { '' })
            $type = 'String'
            # строку, которой до нас не было, убираем, только если в ней не осталось чужих полей
            $write = $Entry.existed -or [bool]$value.Trim(';', ' ')
        }
        if ($write) {
            if (-not (Test-Path -LiteralPath $Entry.path)) { New-Item -Path $Entry.path -Force | Out-Null }
            # после JSON массивы приходят как object[] — возвращаем нужный тип реестра
            switch ($type) {
                'Binary'      { $value = [byte[]]@($value) }
                'MultiString' { $value = [string[]]@($value) }
                'DWord'       { $value = [int]$value }
                'QWord'       { $value = [long]$value }
            }
            Set-PckitRegValueRaw -Path $Entry.path -Name ([string]$Entry.name) -Value $value -Type $type
        } elseif (Test-PckitRegValue -Path $Entry.path -Name $Entry.name) {
            Remove-PckitRegValueRaw -Path $Entry.path -Name ([string]$Entry.name)
        }
        if ($Entry.PSObject.Properties['expectedExists']) {
            $state = Get-PckitEntryState registry $Entry
            if (-not (Test-PckitSameText $state.Current $state.Before)) { throw 'Windows не подтвердила возврат значения.' }
        }
    }
    # ключи, созданные самим pckit: убираем, если в них не осталось значений
    if (-not $Entry.existed -and $Entry.createdRoot -and (Test-Path -LiteralPath $Entry.createdRoot)) {
        $left = @(Get-Item -LiteralPath $Entry.createdRoot) + @(Get-ChildItem -LiteralPath $Entry.createdRoot -Recurse -ErrorAction SilentlyContinue)
        $busy = @($left | Where-Object { $_.ValueCount -gt 0 })
        if ($busy.Count -eq 0) { Remove-Item -LiteralPath $Entry.createdRoot -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

function Restore-PckitFileEntry {
    param($Entry)
    if (-not (Test-Path -LiteralPath $Entry.backup)) { throw 'резервная копия файла не найдена' }
    $msg = ''
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Entry.target) -ErrorAction Stop | Out-Null
    $saved = $null
    if (Test-Path -LiteralPath $Entry.target -ErrorAction Stop) {
        $side = $Entry.target.TrimEnd([char[]]@('/', '\')) + '.nolagi-' + [guid]::NewGuid().ToString('N')
        Move-Item -LiteralPath $Entry.target -Destination $side -ErrorAction Stop
        $saved = $side
        $msg = "предыдущая версия сохранена: $saved"
    }
    try {
        Move-Item -LiteralPath $Entry.backup -Destination $Entry.target -ErrorAction Stop
    } catch {
        if ($saved -and !(Test-Path -LiteralPath $Entry.target)) {
            try { Move-Item -LiteralPath $saved -Destination $Entry.target -ErrorAction Stop }
            catch { throw "Не удалось вернуть текущую версию. Она сохранена: $saved" }
        } elseif ($saved) { throw "Ошибка восстановления. Текущая версия сохранена: $saved" }
        throw
    }
    return $msg
}

# вернуть одну запись: { Status = ok|skip|fail|conflict; Message }
function Restore-PckitEntry {
    param([string]$Kind, $Entry, [switch]$Force)
    $res = { param($s, $m) [pscustomobject]@{ Status = $s; Message = [string]$m } }
    try {
        $state = Get-PckitEntryState $Kind $Entry
        if ($state.Status -eq 'unreadable') { return (& $res 'fail' ('не удалось прочитать текущее значение, ничего не меняли: ' + $state.Current)) }
        if ($state.Status -eq 'conflict' -and -not $Force) { return (& $res 'conflict' 'значение изменили после Nolagi, оставлено как есть') }
        $back = $state.Status -eq 'restored'
        switch ($Kind) {
            'registry' { Restore-PckitRegistryEntry -Entry $Entry -AlreadyBack $back }
            'files'    { return (& $res 'ok' (Restore-PckitFileEntry -Entry $Entry)) }
            'regkeys'  {
                if (-not (Test-Path -LiteralPath $Entry.backup)) { throw 'резервная копия ветки реестра не найдена' }
                Invoke-PckitNative { & reg import $Entry.backup } | Out-Null
                if ($LASTEXITCODE -ne 0) { throw "reg код $LASTEXITCODE" }
            }
            'cs2'      { return (Restore-PckitCs2Entry -Entry $Entry) }
            'nvidia'   { if (-not $back) { return @(Restore-PckitNvidiaJournal -Entries @($Entry) -Run)[0] } }
            'commands' {
                if ($Entry.dnsId) { if (-not $back) { Restore-PckitDnsCommand -Entry $Entry | Out-Null } }
                # для схемы питания команда ещё и удаляет нашу копию схемы, поэтому выполняем её всегда
                elseif (-not $back -or $Entry.probe -eq 'plan') { return (Invoke-PckitUndoCommand -Undo ([string]$Entry.undo)) }
            }
        }
        return (& $res 'ok' '')
    } catch {
        $msg = $_.Exception.Message
        if ($Kind -eq 'registry' -and (Get-Command Format-PckitRegError -ErrorAction SilentlyContinue)) { $msg = Format-PckitRegError -Err $_ -Path ([string]$Entry.path) }
        return (& $res 'fail' $msg)
    }
}

function Restore-PckitJournal {
    param($Journal, [switch]$Run, [string]$Since, [string]$ActionId, [string]$OperationId, [switch]$ConfirmLegacy, [switch]$Force)

    # -Since: только то, что записано начиная с этого времени (последняя партия)
    # -ActionId: только записи одного действия; -OperationId: одна операция («Применить» целиком)
    # -ConfirmLegacy: пользователь подтвердил, что старые записи без владельца — его
    # -Force: вернуть прежнее, даже если значение потом изменили не через Nolagi
    # Чужие записи не выбираются никогда. Каждый возвращённый шаг сразу сохраняется в журнале: обрыв ничего не теряет.
    $labels = @{ registry = 'параметр'; regkeys = 'ветка реестра'; files = 'файл'; commands = 'команда'; nvidia = 'видеокарта'; cs2 = 'CS2' }
    $result = New-Object System.Collections.ArrayList
    $count = @{ ok = 0; fail = 0; skip = 0; conflict = 0; dry = 0 }
    $unconfirmed = 0
    $note = {
        param($Kind, $Entry, $Status, $Msg)
        $count[$Status]++
        [void]$result.Add([pscustomobject]@{ Kind = $labels[$Kind]; Title = (Get-PckitEntryTitle $Kind $Entry); Status = $Status; Message = $Msg; Act = [string]$Entry.act; ActTitle = [string]$Entry.actTitle })
    }
    $sel = @{}
    foreach ($k in $script:PckitJournalKinds) {
        $sel[$k] = New-Object System.Collections.ArrayList
        foreach ($e in @($Journal.$k)) {
            if (-not (Test-PckitVisibleEntry $e)) { continue }
            $pick = if ($OperationId) { (Get-PckitEntryGroup $e) -eq $OperationId } elseif ($ActionId) { [string]$e.act -eq $ActionId } else { -not $Since -or [string]$e.at -ge $Since }
            if (-not $pick) { continue }
            if (-not $ConfirmLegacy -and -not (Test-PckitRestorableEntry $e)) {
                $unconfirmed++
                & $note $k $e 'skip' 'старая запись без владельца: подтвердите, что она ваша'
                continue
            }
            [void]$sel[$k].Add($e)
        }
    }

    # Возвращаем часть операций, а то же значение потом меняла другая операция Nolagi: значение не трогаем
    # (оно сейчас принадлежит более поздней), а наше «как было» передаём ей — тогда её возврат даст настоящее исходное значение.
    $saved = $false
    if ($ActionId -or $OperationId -or $Since) {
        foreach ($k in 'registry', 'nvidia', 'commands') {
            $later = New-Object System.Collections.ArrayList
            $entries = @($Journal.$k)
            [array]::Reverse($entries)
            foreach ($e in $entries) {
                if (-not (Test-PckitVisibleEntry $e)) { continue }
                if (-not $sel[$k].Contains($e)) { [void]$later.Add($e); continue }
                $next = Find-PckitLaterEntry $k $e $later
                if (-not $next) { continue }
                $sel[$k].Remove($e)
                if (-not (Test-PckitEntryFollows $k $e $next)) { & $note $k $e 'conflict' 'между операциями Nolagi значение меняли вручную, оставлено как есть'; continue }
                if ($Run) {
                    Move-PckitEntryBefore $k $e $next
                    $Journal.$k.Remove($e)
                    $saved = $true
                }
                & $note $k $e 'ok' 'это значение позже изменила другая настройка Nolagi, вернётся вместе с ней'
            }
        }
        if ($saved) { [void](Save-PckitJournal -Journal $Journal) }
    }

    foreach ($k in 'cs2', 'files', 'regkeys', 'registry', 'commands', 'nvidia') {
        # новые записи — первыми; у команд запуск служб идёт в самом конце
        $list = @($sel[$k])
        if ($k -eq 'commands') { $list = @(Get-PckitUndoCommandOrder -Commands $list) | ForEach-Object { $_ } } else { [array]::Reverse($list) }
        foreach ($e in $list) {
            if (-not $e) { continue }
            if (-not $Run) { & $note $k $e 'dry' ''; continue }
            $r = Restore-PckitEntry -Kind $k -Entry $e -Force:$Force
            # не получилось, пропущено или изменено не нами — запись остаётся, чтобы можно было повторить
            if ($r.Status -eq 'ok') {
                $Journal.$k.Remove($e)
                [void](Save-PckitJournal -Journal $Journal)
                $saved = $true
            }
            & $note $k $e $r.Status $r.Message
        }
    }
    if ($Run -and -not $saved) { [void](Save-PckitJournal -Journal $Journal) }

    return [pscustomobject]@{
        Items       = $result.ToArray()
        Ok          = $count.ok
        Failed      = $count.fail
        Skipped     = $count.skip
        Conflicts   = $count.conflict
        Unconfirmed = $unconfirmed
        Run         = [bool]$Run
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
