#Requires -Version 5.1
# Операция = одно нажатие «Применить» или «Вернуть». У каждого шага записано «было», «поставили» и «проверили»,
# поэтому прерванную операцию можно закончить, а чужую правку — заметить и не затереть.
# Поля только добавляются: журнал читает и 2.2.1, для неё остаются value/existed и готовая команда undo.

function New-PckitOperationId { return [guid]::NewGuid().ToString('N') }

function Set-PckitEntryField {
    param($Entry, [string]$Name, $Value)
    if ($Entry.PSObject.Properties[$Name]) { $Entry.$Name = $Value }
    else { $Entry | Add-Member -NotePropertyName $Name -NotePropertyValue $Value }
}

# одинаковое представление значения до и после JSON: DWord 4294967295 читается из реестра как -1, байты — как object[]
function ConvertTo-PckitRegText {
    param($Value, [string]$Type)
    switch ($Type) {
        'DWord'       { return [string]([int64]$Value -band [int64]4294967295) }
        'QWord'       { return [string][int64]$Value }
        'Binary'      { return ((@($Value) | ForEach-Object { '{0:X2}' -f [int]$_ }) -join ' ') }
        'MultiString' { return ((@($Value) | ForEach-Object { [string]$_ }) -join "`n") }
        default       { return [string]$Value }
    }
}

function Test-PckitSameText {
    param($Left, $Right)
    if ($null -eq $Left -or $null -eq $Right) { return ($null -eq $Left -and $null -eq $Right) }
    return ([string]$Left -ceq [string]$Right)
}

# вернуть в составной строке («a=1;b=2;») только своё поле, остальное оставить символ в символ
function Get-PckitRestoredText {
    param($Entry, [string]$Text)
    $field = [string]$Entry.field
    $before = if ($Entry.existed) { Get-PckitKvValue -Text ([string]$Entry.value) -Key $field } else { $null }
    $out = New-Object System.Collections.ArrayList
    $done = $false
    foreach ($part in ($Text -split ';')) {
        $i = $part.IndexOf('=')
        if ($i -gt 0 -and $part.Substring(0, $i).Trim() -ieq $field) {
            if ($null -ne $before -and -not $done) { [void]$out.Add($part.Substring(0, $i + 1) + $before); $done = $true }
            continue
        }
        [void]$out.Add($part)
    }
    $new = $out -join ';'
    if ($null -ne $before -and -not $done) {
        if ($new -and -not $new.EndsWith(';')) { $new += ';' }
        $new += ('{0}={1};' -f $field, $before)
    }
    return $new
}

# текущее состояние того, что меняет команда отката. $null — объекта больше нет (служба удалена, задача пропала)
function Read-PckitProbe {
    param([string]$Probe)
    $kind, $rest = $Probe -split ':', 2
    switch ($kind) {
        'service'   { $s = Get-PckitServiceInfo -Name $rest; if ($s.Exists) { return [string]$s.Mode } }
        'run'       { $s = Get-PckitServiceInfo -Name $rest; if ($s.Exists) { return $(if ($s.Running) { 'running' } else { 'stopped' }) } }
        'task'      { $t = Get-PckitTaskByPath -Path $rest; if ($t) { return $(if ([string]$t.State -eq 'Disabled') { 'disabled' } else { 'enabled' }) } }
        'power'     {
            $scheme, $sub, $set = $rest -split '\|'
            $v = Get-PckitPowerSetting -Scheme $scheme -Subgroup $sub -Setting $set
            if ($v) { return ('{0},{1}' -f $v.Ac, $v.Dc) }
        }
        'plan'      { return [string](Get-PckitActivePowerPlan) }
        'hibernate' { return $(if (Get-PckitHibernateEnabled) { 'on' } else { 'off' }) }
        'netpower'  { $a = @(Get-PckitNetPowerAdapters | Where-Object { $_.Name -eq $rest })[0]; if ($a) { return [string]$a.Allow } }
    }
    return $null
}

function Compare-PckitProbe {
    param([string]$Probe, $Current, [string]$Before, [string]$After)
    if ($Probe -eq 'plan' -and $After -eq 'performance') {
        if ($Current -eq $Before) { return 'restored' }
        return $(if ($Current -in $script:PckitPerformancePowerPlans) { 'ok' } else { 'conflict' })
    }
    if ($Current -ceq $After) { return 'ok' }
    if ($Current -ceq $Before) { return 'restored' }
    if ($Probe -like 'power:*') {
        # значения «от сети» и «от батареи» пишутся по очереди: обрыв между ними — не чужая правка
        $c = $Current -split ','; $b = $Before -split ','; $a = $After -split ','
        if ($c.Count -eq 2 -and $c[0] -in $a[0], $b[0] -and $c[1] -in $a[1], $b[1]) { return 'ok' }
    }
    return 'conflict'
}

# Сверка записи журнала с тем, что в Windows сейчас:
#   ok — стоит то, что поставила Nolagi; restored — уже как было; conflict — потом изменил кто-то другой;
#   unknown — сравнить не с чем (старая запись или объекта больше нет); unreadable — не удалось прочитать.
function Get-PckitEntryState {
    param([string]$Kind, $Entry)
    $before = $null; $after = $null; $current = $null; $status = 'unknown'
    try {
        switch ($Kind) {
            'registry' {
                $info = Get-PckitRegValueInfo -Path ([string]$Entry.path) -Name ([string]$Entry.name)
                $field = [string]$Entry.field
                $typed = $null -ne $Entry.PSObject.Properties['expectedExists']
                if ($field) {
                    if ($info) { $current = Get-PckitKvValue -Text ([string]$info.Value) -Key $field }
                    if ($Entry.existed) { $before = Get-PckitKvValue -Text ([string]$Entry.value) -Key $field }
                    if ($typed -and $Entry.expectedExists) { $after = Get-PckitKvValue -Text ([string]$Entry.expected) -Key $field }
                } else {
                    if ($info) { $current = ConvertTo-PckitRegText -Value $info.Value -Type $info.Type }
                    if ($Entry.existed) { $before = ConvertTo-PckitRegText -Value $Entry.value -Type ([string]$Entry.type) }
                    if ($typed -and $Entry.expectedExists) { $after = ConvertTo-PckitRegText -Value $Entry.expected -Type ([string]$Entry.expectedType) }
                }
                if ($typed) {
                    $sameType = { param($type) $field -or -not $info -or [string]$info.Type -eq [string]$type }
                    if ((Test-PckitSameText $current $after) -and (& $sameType $Entry.expectedType)) { $status = 'ok' }
                    elseif ((Test-PckitSameText $current $before) -and (& $sameType $Entry.type)) { $status = 'restored' }
                    else { $status = 'conflict' }
                }
            }
            'commands' {
                if ($Entry.PSObject.Properties['expected']) {
                    $before = [string]$Entry.previous; $after = [string]$Entry.expected
                    if ($Entry.dnsId) {
                        $current = Get-PckitDnsCommandState $Entry
                        $status = Compare-PckitProbe -Probe 'dns' -Current $current -Before $before -After $after
                    } elseif ($Entry.probe) {
                        $current = Read-PckitProbe ([string]$Entry.probe)
                        if ($current) { $status = Compare-PckitProbe -Probe ([string]$Entry.probe) -Current $current -Before $before -After $after }
                    }
                }
            }
            'nvidia' {
                if ([string]$Entry.expected) {
                    $after = [string]$Entry.expected
                    $before = if ([string]$Entry.restore -eq 'value') { [string]$Entry.value } else { 'как в драйвере' }
                    $cur = Get-PckitNvSetting -Exe ([string]$Entry.exe) -Id ([uint32]$Entry.id)
                    if ($cur.Status -eq 'ok') { $current = [string]$cur.Value }
                    elseif ($cur.Status -eq 'default') { $current = 'как в драйвере' }
                    if ($current) {
                        $status = if ($current -eq $after) { 'ok' } elseif ($current -eq $before -or ($cur.Status -eq 'ok' -and -not $cur.UserSet -and [string]$Entry.restore -ne 'value')) { 'restored' } else { 'conflict' }
                    }
                }
            }
            'cs2' {
                $file = [string]$Entry.file
                if ([string]$Entry.kind -eq 'launch') { $after = (@($Entry.added) -join ' ') }
                if ($file -and [IO.File]::Exists($file)) {
                    $text = (Read-PckitGameImage $file).Text
                    if ([string]$Entry.kind -eq 'launch') {
                        # чужие параметры не трогаем никогда, поэтому спорить не о чем: либо наши ещё есть, либо их уже убрали
                        $current = Get-PckitVdfLaunchText -Text $text
                        if ($null -ne $current) {
                            $left = @($Entry.added | Where-Object { (' ' + $current + ' ').Contains(' ' + ([string]$_).Trim() + ' ') })
                            $status = if ($left.Count) { 'ok' } else { 'restored' }
                        }
                    } elseif ([string]$Entry.afterBlock) {
                        $clean = { param($t) ([string]$t).Replace("`r", '').Trim() }
                        $block = & $clean ([regex]::Match($text, $script:PckitCfgPattern).Value)
                        $before = & $clean $Entry.previousBlock; $after = & $clean $Entry.afterBlock; $current = $block
                        $status = if ($block -ceq $after) { 'ok' } elseif ($block -ceq $before) { 'restored' } else { 'conflict' }
                    }
                }
            }
        }
    } catch {
        $status = 'unreadable'; $current = $_.Exception.Message
    }
    return [pscustomobject]@{ Status = $status; Before = $before; After = $after; Current = $current }
}

function Get-PckitVdfLaunchText {
    param([string]$Text)
    $tokens = Get-PckitVdfTokens -Text $Text
    $block = Find-PckitVdfBlock -Tokens $tokens -Path $script:PckitCs2AppPath
    if (-not $block) { return $null }
    $value = Find-PckitVdfValue -Tokens $tokens -Block $block -Key 'LaunchOptions'
    return $(if ($value) { [string]$value.Value } else { '' })
}

function Get-PckitEntryKey {
    param([string]$Kind, $Entry)
    switch ($Kind) {
        'registry' { return ('{0}|{1}' -f $Entry.path, $Entry.name).ToLowerInvariant() }
        'nvidia'   { return ('{0}|{1}' -f $Entry.exe, $Entry.id).ToLowerInvariant() }
        'commands' {
            if ($Entry.dnsIp) { return ('doh|' + $Entry.dnsIp) }
            if ($Entry.dnsId) { return ('dns|' + $Entry.dnsId) }
            if ($Entry.probe -and $Entry.probe -ne 'plan') { return ([string]$Entry.probe).ToLowerInvariant() }
        }
    }
    return ''
}

# ближайшая более поздняя запись о том же значении среди $Later (от новых к старым); разные поля одной строки не мешают друг другу
function Find-PckitLaterEntry {
    param([string]$Kind, $Entry, $Later)
    $key = Get-PckitEntryKey $Kind $Entry
    if (-not $key) { return $null }
    for ($i = $Later.Count - 1; $i -ge 0; $i--) {
        $other = $Later[$i]
        if ((Get-PckitEntryKey $Kind $other) -ne $key) { continue }
        if ($Kind -eq 'registry' -and $Entry.field -and $other.field -and $Entry.field -ne $other.field) { continue }
        return $other
    }
    return $null
}

# более поздняя запись началась с того, что поставили мы? Если нет — между ними кто-то менял значение вручную
function Test-PckitEntryFollows {
    param([string]$Kind, $Entry, $Later)
    if ((Test-PckitLegacyEntry $Entry) -or (Test-PckitLegacyEntry $Later)) { return $true }
    switch ($Kind) {
        'registry' {
            if (-not $Entry.PSObject.Properties['expectedExists']) { return $true }
            if ([bool]$Later.existed -ne [bool]$Entry.expectedExists -and -not $Entry.field) { return $false }
            if (-not $Entry.expectedExists) { return $true }
            if ($Entry.field) { return (Test-PckitSameText (Get-PckitKvValue ([string]$Later.value) $Entry.field) (Get-PckitKvValue ([string]$Entry.expected) $Entry.field)) }
            return (Test-PckitSameText (ConvertTo-PckitRegText $Later.value $Later.type) (ConvertTo-PckitRegText $Entry.expected $Entry.expectedType))
        }
        'nvidia' { return ([string]$Later.restore -ne 'value' -or -not $Entry.expected -or [string]$Later.value -eq [string]$Entry.expected) }
        'commands' { return ([string]$Later.previous -ceq [string]$Entry.expected) }
    }
    return $true
}

function Move-PckitEntryBefore {
    param([string]$Kind, $From, $To)
    $names = switch ($Kind) {
        'registry' { 'existed', 'type', 'value', 'createdRoot' }
        'nvidia'   { 'restore', 'value' }
        'commands' { 'undo', 'previous', 'previousAddresses' }
    }
    foreach ($n in $names) { if ($From.PSObject.Properties[$n]) { Set-PckitEntryField $To $n $From.$n } }
}

function Get-PckitEntryTitle {
    param([string]$Kind, $Entry)
    switch ($Kind) {
        'registry' {
            $name = if ($Entry.name) { [string]$Entry.name } else { '(по умолчанию)' }
            if ($Entry.field) { $name += ' · ' + $Entry.field }
            return ('{0} :: {1}' -f $Entry.path, $name).Replace('HKEY_CURRENT_USER', 'HKCU').Replace('HKEY_LOCAL_MACHINE', 'HKLM')
        }
        'commands' { return $(if ($Entry.note) { [string]$Entry.note } else { [string]$Entry.undo }) }
        'nvidia'   { return ('NVIDIA {0}: {1}' -f $Entry.exe, $Entry.title) }
        'cs2'      { return (Get-PckitCs2EntryTitle $Entry) }
        'files'    { return [string]$Entry.target }
        'regkeys'  { return [string]$Entry.key }
    }
}

# ---------------------------------------------------------------- проверка после записи

# записи, которые этот шаг добавил в журнал и ещё не сверил с Windows (реестр сверяется сразу при записи)
function Confirm-PckitNewEntries {
    param($Journal)
    $list = @($script:PckitUnverified)
    $script:PckitUnverified = @()
    $changed = $false
    foreach ($x in $list) {
        if ((Get-PckitEntryState $x.Kind $x.Entry).Status -eq 'ok') { Set-PckitEntryField $x.Entry 'verified' $true; $changed = $true }
    }
    if ($changed) { [void](Save-PckitJournal -Journal $Journal) }
}

# после продолжения прерванной операции: досмотреть то, что успели записать до обрыва
function Confirm-PckitOperation {
    param([string]$OperationId)
    $journal = Read-PckitJournal
    $changed = $false
    foreach ($k in $script:PckitJournalKinds) {
        foreach ($e in @($journal.$k)) {
            if (-not $e -or [string]$e.operationId -ne $OperationId -or -not (Test-PckitVisibleEntry $e) -or $e.verified) { continue }
            if ((Get-PckitEntryState $k $e).Status -eq 'ok') { Set-PckitEntryField $e 'verified' $true; $changed = $true }
        }
    }
    if ($changed) { [void](Save-PckitJournal -Journal $journal) }
}

# ---------------------------------------------------------------- незавершённая операция

function Assert-PckitNoPending {
    if ((Read-PckitJournal).pending) {
        throw 'Прошлая операция прервалась. Откройте журнал изменений и закончите её или верните всё как было. Сейчас ничего не меняли.'
    }
}

function Start-PckitOperation {
    param([ValidateSet('apply', 'undo')][string]$Kind, [string]$Id, [string]$Target = '', [string[]]$Ids = @(), [bool]$Force, [bool]$NeedsSteamClosed)
    $journal = Read-PckitJournal
    if (-not $Id) { $Id = New-PckitOperationId }
    $journal.pending = [pscustomobject][ordered]@{
        id = $Id; kind = $Kind; target = $Target; ids = @($Ids); at = (Get-Date).ToString('s'); ownerSid = (Get-PckitOwnerSid)
        confirmLegacy = [bool]$script:PckitConfirmLegacy; force = $Force; needsSteamClosed = $NeedsSteamClosed
    }
    [void](Save-PckitJournal -Journal $journal)
    return $Id
}

function Complete-PckitOperation {
    $journal = Read-PckitJournal
    $journal.pending = $null
    [void](Save-PckitJournal -Journal $journal)
}

# ---------------------------------------------------------------- история

function Get-PckitEntryGroup {
    param($Entry)
    if ($Entry.operationId) { return [string]$Entry.operationId }
    $day = [string]$Entry.at
    return ('legacy:' + $(if ($day.Length -ge 10) { $day.Substring(0, 10) } else { '' }))
}

function Get-PckitHistory {
    param($Journal, [hashtable]$Titles = @{})
    $short = {
        param($Value, [string]$Empty)
        if ($null -eq $Value -or [string]$Value -eq '') { return $Empty }
        $t = ([string]$Value).Replace("`r", '').Replace("`n", ' ')
        return $(if ($t.Length -gt 80) { $t.Substring(0, 80) + '…' } else { $t })
    }
    $groups = [ordered]@{}
    foreach ($k in $script:PckitJournalKinds) {
        $later = New-Object System.Collections.ArrayList
        $entries = @($Journal.$k | Where-Object { Test-PckitVisibleEntry $_ })
        [array]::Reverse($entries)
        foreach ($e in $entries) {
            $replaced = [bool](Find-PckitLaterEntry $k $e $later)
            [void]$later.Add($e)
            $state = Get-PckitEntryState $k $e
            $id = Get-PckitEntryGroup $e
            if (-not $groups.Contains($id)) {
                $groups[$id] = [pscustomobject]@{ id = $id; at = [string]$e.at; legacy = $false; needsSteamClosed = $false; acts = [ordered]@{} }
            }
            $g = $groups[$id]
            if ($e.at -and [string]$e.at -lt $g.at) { $g.at = [string]$e.at }
            if (Test-PckitLegacyEntry $e) { $g.legacy = $true }
            if ($k -eq 'cs2' -and [string]$e.kind -eq 'launch') { $g.needsSteamClosed = $true }
            $act = [string]$e.act
            $name = 'act:' + $act
            if (-not $g.acts.Contains($name)) {
                $title = if ($Titles[$act]) { $Titles[$act] } elseif ($e.actTitle) { [string]$e.actTitle } elseif ($act) { $act } else { 'Прежние изменения' }
                $g.acts[$name] = [pscustomobject]@{ id = $act; title = $title; at = [string]$e.at; steps = New-Object System.Collections.ArrayList }
            }
            $a = $g.acts[$name]
            if ($e.at -and [string]$e.at -lt $a.at) { $a.at = [string]$e.at }
            $status = if ($replaced) { 'replaced' } else { $state.Status }
            if ($Journal.pending -and $Journal.pending.id -eq $id -and -not $e.verified) { $status = 'pending' }
            $a.steps.Insert(0, [pscustomobject]@{
                    title   = (Get-PckitEntryTitle $k $e); status = $status
                    before  = (& $short $state.Before $(if ($k -in 'files', 'regkeys') { 'сохранённая копия' } else { 'не задано' }))
                    after   = (& $short $state.After $(if ($status -eq 'unknown') { 'нет данных' } else { 'не задано' }))
                    current = (& $short $state.Current $(if ($status -eq 'unknown') { 'нет данных' } else { 'не задано' }))
                })
        }
    }
    return @($groups.Values | Sort-Object at -Descending | ForEach-Object {
            [pscustomobject]@{ id = $_.id; at = $_.at; legacy = $_.legacy; needsSteamClosed = $_.needsSteamClosed
                actions = @($_.acts.Values | Sort-Object at | ForEach-Object { [pscustomobject]@{ id = $_.id; title = $_.title; steps = $_.steps.ToArray() } }) }
        })
}

function Get-PckitPendingInfo {
    param($Journal)
    $p = $Journal.pending
    if (-not $p) { return $null }
    $legacy = $false; $steam = [bool]$p.needsSteamClosed
    if ($p.kind -eq 'undo') {
        foreach ($k in $script:PckitJournalKinds) {
            foreach ($e in @($Journal.$k)) {
                if (-not (Test-PckitVisibleEntry $e) -or -not (Test-PckitPendingTarget $p $e)) { continue }
                if ((Test-PckitLegacyEntry $e) -and -not $p.confirmLegacy) { $legacy = $true }
                if ($k -eq 'cs2' -and [string]$e.kind -eq 'launch') { $steam = $true }
            }
        }
    }
    return [pscustomobject]@{ id = [string]$p.id; kind = [string]$p.kind; at = [string]$p.at; count = @($p.ids).Count; legacy = $legacy; needsSteamClosed = $steam }
}

function Test-PckitPendingTarget {
    param($Pending, $Entry)
    switch ([string]$Pending.target) {
        'operation' { return @($Pending.ids) -contains (Get-PckitEntryGroup $Entry) }
        'action'    { return @($Pending.ids) -contains [string]$Entry.act }
    }
    return $true
}

# «оставить как есть»: записи, которые вернуть уже нельзя или не нужно, убираем из журнала, сами настройки не трогаем
function Remove-PckitStuckEntries {
    param([string]$OperationId)
    $journal = Read-PckitJournal
    $removed = 0
    foreach ($k in $script:PckitJournalKinds) {
        foreach ($e in @($journal.$k)) {
            if (-not (Test-PckitRestorableEntry $e) -or (Get-PckitEntryGroup $e) -ne $OperationId) { continue }
            if ((Get-PckitEntryState $k $e).Status -in 'ok', 'unreadable') { continue }
            $journal.$k.Remove($e); $removed++
        }
    }
    if ($removed) { [void](Save-PckitJournal -Journal $journal) }
    return $removed
}
