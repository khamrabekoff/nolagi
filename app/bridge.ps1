#Requires -Version 5.1
# pckit.exe <-> engine bridge. One command per run; every stdout line is one JSON message:
#   {"t":"step","text":"..."}                       - scan stage
#   {"t":"progress","i":3,"n":7,"text":"..."}       - long operation progress
#   {"t":"item","id":"...","ok":true,"msg":"..."}  - result for one item
#   {"t":"result", ...}                             - final payload
#   {"t":"error","msg":"..."}
param(
    [Parameter(Mandatory)][string]$Cmd,
    [string]$IdsFile = '',
    [string]$Root = '',
    [ValidatePattern('^([1-9][0-9]{0,9})?$')][string]$SteamAccount = '',
    [switch]$ConfirmLegacy,    # старые записи журнала без владельца — мои
    [switch]$Force,            # вернуть прежнее, даже если значение потом изменили не через Nolagi
    [switch]$NoRestorePoint   # пользователь сам согласился применить без точки восстановления Windows
)

if (-not $Root) { $Root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path) }
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)

function Out-Msg($obj) { [Console]::Out.WriteLine(($obj | ConvertTo-Json -Depth 10 -Compress)); [Console]::Out.Flush() }
# ids come in a UTF-8 JSON file: names of startup entries may contain commas and quotes
function Get-IdList {
    if (-not $IdsFile -or -not (Test-Path -LiteralPath $IdsFile)) { return @() }
    $raw = [IO.File]::ReadAllText($IdsFile, [Text.Encoding]::UTF8)
    return @((ConvertFrom-Json $raw) | ForEach-Object { [string]$_ } | Where-Object { $_ })
}

try {
    foreach ($f in Get-ChildItem -LiteralPath (Join-Path $Root 'engine') -Filter *.ps1) { . $f.FullName }
    try { Assert-PckitOwnerSession }
    catch { Out-Msg @{ t = 'error'; code = 'identity'; msg = $_.Exception.Message }; exit 1 }
    $script:PckitConfirmLegacy = [bool]$ConfirmLegacy
    $dataDir = Join-Path $Root 'data'
    $script:PckitSteamAccount = $SteamAccount

    function Get-HwPayload($hw) {
        return [pscustomobject]@{
            line    = (Format-PckitHardwareLine -Hw $hw)
            cpu     = [string]$hw.CpuName
            gpu     = [string]$hw.GpuName
            ramGb   = $hw.RamGb
            ramType = [string]$hw.RamType
            ramMhz  = $hw.RamMhz
            ssd     = $hw.SystemSsd
            hz      = $hw.PrimaryHz
            laptop  = [bool]$hw.Laptop
            os      = $(try { ((Get-CimInstance Win32_OperatingSystem).Caption -replace '^Microsoft ','') + ' ' + (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').DisplayVersion } catch { '' })
            build   = [string]$hw.Build
            driver  = $($v = [string]$hw.GpuDriverVersion; if ($hw.GpuVendor -eq 'nvidia') { try { $n = ConvertTo-PckitNvidiaVersion -WindowsVersion $v; if ($n) { $v = [string]$n } } catch { } }; $v)
            wired   = [bool]$hw.WiredNetwork
            wifi    = [bool]$hw.WifiOnly
            cs2     = [bool]$hw.Cs2Path
            dota    = [bool]$hw.DotaPath
            raw     = $hw
        }
    }

    # бенчмарк CS2: включена ли запись консоли, новые результаты (забираются при каждом вызове) и прошлый результат
    function Get-BenchPayload {
        $new = @(); $readError = ''
        try { $new = @(Import-PckitCs2Bench) } catch { $readError = $_.Exception.Message }
        $last = Get-PckitBenchLatest -NewCount $new.Count
        return [pscustomobject]@{
            cs2       = [bool](Find-PckitCs2)
            condebug  = (Test-PckitCs2Condebug)
            chooseAccount = (Test-PckitSteamChoiceRequired)
            newCount  = $new.Count
            latest    = $last.Latest
            previous  = $last.Previous
            readError = $readError
            log       = [string](Get-PckitCs2ConsoleLog)
        }
    }

    # action ids that have journal entries: only these can be rolled back one by one
    function Get-UndoableIds {
        $j = Read-PckitJournal
        $set = @{}
        foreach ($k in $script:PckitJournalKinds) { foreach ($e in @($j.$k)) { if ((Test-PckitVisibleEntry $e) -and $e.act) { $set[[string]$e.act] = $true } } }
        return $set
    }

    function Get-ActionRows($actions, $hw, [switch]$Progress) {
        $PckitReadInventory = New-PckitReadInventory $actions
        $undoable = Get-UndoableIds
        $rows = New-Object System.Collections.ArrayList
        $n = @($actions).Count; $i = 0
        foreach ($a in $actions) {
            $i++
            if ($Progress -and ($i % 5 -eq 1)) { Out-Msg @{ t = 'progress'; i = $i; n = $n; text = [string]$a.title } }
            if ($a.myth) { continue }
            # больше не предлагаем: видна только тем, кто её включил, — чтобы могли вернуть
            if ($a.retired -and $Cmd -ne 'undo' -and -not $undoable[[string]$a.id]) { continue }
            $st = Test-PckitActionState -Action $a
            if ($st.Status -eq 'unsupported') {
                if ($Cmd -ne 'undo' -and -not $undoable[[string]$a.id]) { continue }
                $st = [pscustomobject]@{ Status = 'notfit'; Checks = @([pscustomobject]@{ Detail = 'после смены версии Windows можно только вернуть' }) }
            }
            $manual = $null
            if ($st.Status -in 'notApplied', 'partial') { $manual = Get-PckitActionManual -Action $a }
            if ($manual) {
                $st = if ($manual.Done) { [pscustomobject]@{ Status = 'applied'; Checks = @() } }
                else { [pscustomobject]@{ Status = 'manual'; Checks = @([pscustomobject]@{ Detail = $manual.Text }) } }
            }
            $adv = $null
            try { $adv = Get-PckitSmartAdvice -Action $a -Hw $hw } catch { }
            [void]$rows.Add([pscustomobject]@{
                    id          = [string]$a.id
                    group       = [string]$a.group
                    title       = (Expand-PckitActionText -Action $a -Text ([string]$a.title))
                    what        = (Expand-PckitActionText -Action $a -Text ([string]$a.what))
                    effect      = [string]$a.effect
                    level       = [string]$a.effectLevel
                    impact      = [string]$a.impact
                    benefit     = [string]$a.benefit
                    restart     = [string]$a.restart
                    source      = [string]$a.source
                    retired     = [bool]$a.retired
                    risk        = [string]$a.risk
                    danger      = [bool]$a.danger
                    note        = [string]$a.note
                    expert      = [bool]$a.expert
                    status      = [string]$st.Status
                    needsSteamClosed = [bool](@($a.steps | Where-Object { [string]$_.type -eq 'cs2launch' }).Count)
                    manualUri   = $(if ($st.Status -eq 'manual') { $manual.Uri } else { '' })
                    notFit      = $(if ($st.Status -in 'notfit', 'manual') { [string](@($st.Checks)[0].Detail) } else { '' })
                    checkDetail = ((@($st.Checks) | Where-Object { -not $_.Ok -and $_.Available -and $_.Detail } | Select-Object -First 3 -ExpandProperty Detail) -join '; ')
                    recommended = [bool]($st.Status -notin 'notfit', 'manual' -and $adv -and $adv.Recommended)
                    reason      = $(if ($adv) { [string]$adv.Reason } else { '' })
                    undoable    = [bool]$undoable[[string]$a.id]
                })
        }
        return $rows.ToArray()
    }

    # команды, которые пишут журнал отката, — строго по одной: иначе две копии моста затрут записи друг друга
    if ($Cmd -in 'repair-legacy', 'clean', 'apps-remove', 'repair-system', 'repair-network', 'bios-restart', 'apply', 'undo', 'undoall', 'undo-operation', 'forget-operation', 'resume', 'startup-off', 'startup-on', 'bench-enable', 'dns-set', 'prio-set', 'prio-unset') {
        $journalLock = New-Object System.Threading.Mutex($false, 'Global\NolagiJournal')
        try { if (-not $journalLock.WaitOne(30000)) { throw 'Журнал занят. Закройте другую копию Nolagi и повторите.' } }
        catch [System.Threading.AbandonedMutexException] { }
        # До любых изменений, включая создание точки восстановления.
        [void](Read-PckitJournal)
    }
    $script:PckitWriteJournalBeforeChange = $Cmd -in 'startup-off', 'startup-on', 'dns-set', 'prio-set', 'prio-unset'
    # Новые изменения поверх прерванных запутали бы «как было»: сначала закончить или вернуть прошлую операцию.
    if ($Cmd -in 'apply', 'undo', 'startup-off', 'startup-on', 'dns-set', 'prio-set', 'prio-unset', 'bench-enable', 'forget-operation') { Assert-PckitNoPending }
    # одно нажатие — одна операция; для «Применить» номер задаёт Start-PckitOperation
    if ($script:PckitWriteJournalBeforeChange -or $Cmd -eq 'bench-enable') { $script:PckitOperationId = New-PckitOperationId }

    function Get-ActionTitles {
        $t = @{}
        foreach ($a in @(Get-PckitActions -Directory $dataDir)) { $t[[string]$a.id] = [string](Expand-PckitActionText -Action $a -Text ([string]$a.title)) }
        return $t
    }

    # Применить список настроек одной операцией. Повторный вызов с тем же номером заканчивает прерванную.
    function Invoke-ApplyOperation($ids, $operationId, $restorePoint) {
        $all = @(Get-PckitActions -Directory $dataDir)
        # no @() around it: the function returns , @(...) and @() would nest the array
        $sel = Sort-PckitActionsPowerFirst -Actions @($all | Where-Object { $ids -contains $_.id })
        $script:PckitOperationId = $operationId
        $n = $sel.Count + 1; $i = 0
        foreach ($a in $sel) {
            $i++
            Out-Msg @{ t = 'progress'; i = $i; n = $n; text = (Expand-PckitActionText -Action $a -Text ([string]$a.title)) }
            try {
                $res = Invoke-PckitActions -Actions @($a) -Run
                $r = @($res.Results)[0]
                $fails = @($r.Results | Where-Object { $_.Status -eq 'fail' })
                $skips = @($r.Results | Where-Object { $_.Status -eq 'skip' })
                if ($fails.Count) { Out-Msg @{ t = 'item'; id = [string]$a.id; ok = $false; msg = (($fails | ForEach-Object { $_.Message }) -join '; ') } }
                # пропуск (службы или задачи нет на этом ПК) — не ошибка: итог решает проверка после применения
                elseif ($skips.Count) {
                    $hasAppliedStep = [bool](@($r.Results | Where-Object { $_.Status -eq 'ok' }).Count)
                    Out-Msg @{ t = 'item'; id = [string]$a.id; ok = $hasAppliedStep; msg = ('пропущено: {0}' -f (($skips | ForEach-Object { $_.Message }) -join '; ')) }
                }
                else { Out-Msg @{ t = 'item'; id = [string]$a.id; ok = $true; msg = '' } }
            } catch {
                Out-Msg @{ t = 'item'; id = [string]$a.id; ok = $false; msg = $_.Exception.Message }
            }
        }
        # после обновления программы настройки могло не стать в каталоге: говорим об этом, а не молчим
        foreach ($id in @($ids | Where-Object { @($sel | ForEach-Object { [string]$_.id }) -notcontains $_ })) {
            Out-Msg @{ t = 'item'; id = [string]$id; ok = $false; msg = 'этой настройки больше нет в Nolagi' }
        }
        Out-Msg @{ t = 'progress'; i = $n; n = $n; text = 'Проверяю, что всё применилось' }
        Confirm-PckitOperation -OperationId $operationId
        Complete-PckitOperation
        $hw = Get-PckitHardwareProfile
        Out-Msg @{ t = 'result'; operationId = $operationId; actions = (Get-ActionRows $sel $hw); restorePoint = [string]$restorePoint.Status; restorePointMessage = [string]$restorePoint.Message; undoCount = (Get-PckitJournalCount -Journal (Read-PckitJournal)) }
    }

    # Вернуть: $target = action | operation | all. Прерванный возврат заканчивается этим же вызовом: уже возвращённых записей в журнале нет.
    function Invoke-UndoOperation($target, $ids, $force) {
        $titles = Get-ActionTitles
        $sum = @{ ok = 0; failed = 0; skipped = 0; conflicts = 0; unconfirmed = 0 }
        $rank = @{ dry = 0; ok = 0; skip = 1; conflict = 2; fail = 3 }
        $list = if ($target -eq 'all') { @('') } else { @($ids) }
        $i = 0
        foreach ($id in $list) {
            $i++
            Out-Msg @{ t = 'progress'; i = $i; n = $list.Count; text = $(if ($target -eq 'action' -and $titles[$id]) { $titles[$id] } else { 'Возвращаю прежние значения' }) }
            $which = @{}
            if ($target -eq 'action') { $which.ActionId = $id } elseif ($target -eq 'operation') { $which.OperationId = $id }
            $r = Restore-PckitJournal -Journal (Read-PckitJournal) -Run -Force:$force @which
            $sum.ok += $r.Ok; $sum.failed += $r.Failed; $sum.skipped += $r.Skipped; $sum.conflicts += $r.Conflicts; $sum.unconfirmed += $r.Unconfirmed
            # одна строка на настройку: худший исход её шагов
            foreach ($g in @($r.Items | Group-Object Act)) {
                $worst = @($g.Group | Sort-Object { $rank[$_.Status] } -Descending)[0]
                $title = if ($titles[$g.Name]) { $titles[$g.Name] } elseif ($worst.ActTitle) { $worst.ActTitle } else { $worst.Title }
                $text = @($g.Group | Where-Object { $_.Status -eq $worst.Status -and $_.Message } | ForEach-Object { $_.Message } | Select-Object -Unique) -join '; '
                Out-Msg @{ t = 'item'; id = [string]$g.Name; title = $title; status = $worst.Status; ok = ($worst.Status -eq 'ok'); msg = $text }
            }
            if ($target -eq 'action' -and -not $r.Items.Count) {
                $sum.skipped++
                Out-Msg @{ t = 'item'; id = $id; title = [string]$titles[$id]; status = 'skip'; ok = $false; msg = 'возвращать нечего: настройку включили не через Nolagi' }
            }
        }
        Complete-PckitOperation
        $sum.t = 'result'
        $sum.undoCount = (Get-PckitJournalCount -Journal (Read-PckitJournal))
        if ($target -eq 'action') {
            $sum.actions = (Get-ActionRows @(Get-PckitActions -Directory $dataDir | Where-Object { $ids -contains $_.id }) (Get-PckitHardwareProfile))
        }
        Out-Msg $sum
    }

    function Test-PckitLegacyChanges {
        return @{
            dota = [bool](Remove-PckitDotaFpsCounter -CheckOnly)
            tips = [bool](Repair-PckitBalloonTips -CheckOnly)
        }
    }

    switch ($Cmd) {
        'repair-legacy' {
            $choice = @(Get-IdList)
            $available = Test-PckitLegacyChanges
            $fixed = $false
            if ($choice.Count -eq 1 -and $choice[0] -eq 'tips' -and $available.tips) { $fixed = [bool](Repair-PckitBalloonTips) }
            if ($choice.Count -eq 1 -and $choice[0] -eq 'dota' -and $available.dota) { $fixed = [bool](Remove-PckitDotaFpsCounter) }
            Out-Msg @{ t = 'result'; fixed = $fixed; legacy = (Test-PckitLegacyChanges); undoCount = (Get-PckitJournalCount -Journal (Read-PckitJournal)) }
        }
        'scan' {
            Out-Msg @{ t = 'step'; key = 'cpu'; text = 'Процессор и память' }
            $hw = Get-PckitHardwareProfile
            Out-Msg @{ t = 'step'; key = 'gpu'; text = 'Видеокарта и драйвер' }
            Out-Msg @{ t = 'step'; key = 'disk'; text = 'Диски и сеть' }
            Out-Msg @{ t = 'step'; key = 'cs2'; text = 'Steam, CS2 и Dota 2' }
            $actions = @(Get-PckitActions -Directory $dataDir)
            Out-Msg @{ t = 'step'; key = 'tweaks'; text = 'Текущие настройки Windows' }
            $rows = Get-ActionRows $actions $hw -Progress
            $j = Read-PckitJournal
            Out-Msg @{ t = 'result'; pending = (Get-PckitPendingInfo $j); hw = (Get-HwPayload $hw); actions = $rows; legacy = (Test-PckitLegacyChanges); undoCount = (Get-PckitJournalCount -Journal $j); myths = @($actions | Where-Object { $_.myth } | ForEach-Object { [pscustomobject]@{ title = [string]$_.title; what = [string]$_.what; effect = [string]$_.effect } }) }
        }
        'state' {
            $hw = Get-PckitHardwareProfile
            $want = Get-IdList
            $actions = @(Get-PckitActions -Directory $dataDir | Where-Object { -not $want.Count -or $want -contains $_.id })
            Out-Msg @{ t = 'result'; actions = (Get-ActionRows $actions $hw); undoCount = (Get-PckitJournalCount -Journal (Read-PckitJournal)) }
        }
        'apply' {
            $want = @(Get-IdList)
            $sel = @(Get-PckitActions -Directory $dataDir | Where-Object { $want -contains $_.id })
            if (-not $sel.Count) { throw 'Нет выбранных настроек для применения.' }
            Out-Msg @{ t = 'progress'; i = 0; n = $sel.Count + 1; text = 'Точка восстановления Windows' }
            if ($NoRestorePoint) { $rp = [pscustomobject]@{ Status = 'skipped'; Message = 'Применено без точки восстановления Windows. Прежние значения сохранены' } }
            else {
                try { $rp = New-PckitRestorePoint -Run } catch { $rp = [pscustomobject]@{ Status = 'failed'; Message = $_.Exception.Message } }
                if ($rp.Status -notin 'created', 'exists') {
                    # ничего ещё не меняли: окно объяснит причину и спросит, продолжать ли с одним журналом Nolagi
                    Out-Msg @{ t = 'error'; code = 'restorepoint'; msg = [string]$rp.Message }
                    exit 1
                }
            }
            $steam = [bool](@($sel | ForEach-Object { $_.steps } | Where-Object { [string]$_.type -eq 'cs2launch' }).Count)
            $ids = @($sel | ForEach-Object { [string]$_.id })
            $operation = Start-PckitOperation -Kind apply -Ids $ids -NeedsSteamClosed $steam
            Invoke-ApplyOperation $ids $operation $rp
        }
        'resume' {
            $p = (Read-PckitJournal).pending
            if (-not $p) { throw 'Прерванной операции больше нет. Откройте «Историю» снова.' }
            $asked = @(Get-IdList)
            if ($asked.Count -and $asked[0] -ne [string]$p.id) { throw 'Прервана другая операция. Откройте «Историю» снова.' }
            if ($p.kind -eq 'undo') {
                if ($p.confirmLegacy) { $script:PckitConfirmLegacy = $true }
                Invoke-UndoOperation ([string]$p.target) @($p.ids) ([bool]$p.force)
            } else {
                Invoke-ApplyOperation @($p.ids) ([string]$p.id) ([pscustomobject]@{ Status = 'exists'; Message = '' })
            }
        }
        'undo' {
            $want = @(Get-IdList)
            if (-not $want.Count) { throw 'Не выбрано, что вернуть.' }
            [void](Start-PckitOperation -Kind undo -Target action -Ids $want -Force ([bool]$Force))
            Invoke-UndoOperation 'action' $want ([bool]$Force)
        }
        'undo-operation' {
            $want = @(Get-IdList)
            if ($want.Count -ne 1) { throw 'Не выбрана операция.' }
            $p = (Read-PckitJournal).pending
            # прерванное применение можно сразу вернуть; любую другую операцию — только когда прерванной нет
            if ($p -and [string]$p.id -ne $want[0]) { Assert-PckitNoPending }
            [void](Start-PckitOperation -Kind undo -Target operation -Ids $want -Force ([bool]$Force))
            Invoke-UndoOperation 'operation' $want ([bool]$Force)
        }
        'undoall' {
            [void](Start-PckitOperation -Kind undo -Target all -Force ([bool]$Force))
            Invoke-UndoOperation 'all' @() ([bool]$Force)
        }
        'forget-operation' {
            $n = 0
            foreach ($id in @(Get-IdList)) { $n += Remove-PckitStuckEntries -OperationId $id }
            Out-Msg @{ t = 'result'; removed = $n; undoCount = (Get-PckitJournalCount -Journal (Read-PckitJournal)) }
        }
        'history' {
            $j = Read-PckitJournal
            Out-Msg @{ t = 'result'; operations = @(Get-PckitHistory -Journal $j -Titles (Get-ActionTitles)); pending = (Get-PckitPendingInfo $j); undoCount = (Get-PckitJournalCount -Journal $j) }
        }
        'clean-list' {
            $targets = @(Get-PckitCleanTargets | Where-Object { $_.Kind -notin 'info', 'dism' -or $_.Id -in 'temp.windows','temp.user' })
            $rows = New-Object System.Collections.ArrayList
            $i = 0
            foreach ($t in $targets) {
                $i++
                Out-Msg @{ t = 'progress'; i = $i; n = $targets.Count; text = [string]$t.Title }
                $s = Get-PckitCleanSize -Target $t
                [void]$rows.Add([pscustomobject]@{ id = [string]$t.Id; group = [string]$t.Group; title = [string]$t.Title; what = [string]$t.What; risk = [string]$t.Risk; note = [string]$t.Note
                    sizeMb = [math]::Round([double]$s.SizeMb, 1); count = [int]$s.Files
                    where = [string]$s.Where; token = [string]$s.Token
                    readOnly = [bool]($t.Kind -eq 'info' -or $s.SizeMb -lt 0)
                    suggested = [bool]($t.Risk -eq 'low' -and ($t.Group -eq 'Браузеры' -or $t.Id -in 'steam.web','epic.cache','battlenet.cache'))
                 })
            }
            Out-Msg @{ t = 'result'; items = $rows.ToArray() }
        }
        'clean' {
            # Только идентификаторы из каталога. Путь, маска и имя драйвера никогда не берутся из окна.
            $tokens = @{}
            foreach ($choice in @(Get-IdList)) {
                if ($choice -notmatch '^([^:]+):([0-9a-f]{64}(?:-\d{18})?)$' -or $tokens.ContainsKey($matches[1])) {
                    throw 'Список очистки не подтверждён. Ничего не удалено. Проверьте список снова.'
                }
                $tokens[$matches[1]] = $matches[2]
            }
            $sel = @(Get-PckitCleanTargets | Where-Object { $tokens.ContainsKey($_.Id) -and $_.Kind -in 'dir','files','recycle','drivers' })
            if (-not $sel.Count -or $sel.Count -ne $tokens.Count) { throw 'Список изменился. Ничего не удалено. Проверьте список снова.' }
            $i = 0; $total = 0.0
            foreach ($t in $sel) {
                $i++
                Out-Msg @{ t = 'progress'; i = $i; n = $sel.Count; text = [string]$t.Title }
                try {
                    $r = @((Invoke-PckitClean -Targets @($t) -Run -PreviewToken $tokens[$t.Id]).Results)[0]
                    if ($r.FreedMb -gt 0) { $total += $r.FreedMb }
                    $message = if ($r.Status -eq 'fail') { $r.Message } else { ('Освобождено {0} МБ. {1}' -f $r.FreedMb, $r.Message).Trim() }
                    Out-Msg @{ t = 'item'; id = [string]$t.Id; ok = ($r.Status -eq 'ok'); msg = [string]$message }
                } catch { Out-Msg @{ t = 'item'; id = [string]$t.Id; ok = $false; msg = $_.Exception.Message } }
            }
            Out-Msg @{ t = 'result'; freedMb = [math]::Round($total, 1) }
        }
        'startup-list' {
            $rows = @(Get-PckitStartupEntries | ForEach-Object {
                    # окно ждёт off/keep/'' (движок отдаёт русский текст совета)
                    $adv = switch ([string]$_.Advice) { 'можно отключить' { 'off' } 'нужно' { 'keep' } default { '' } }
                    $kind = $(if ($_.PSObject.Properties['Kind'] -and $_.Kind) { [string]$_.Kind } else { 'app' })
                    [pscustomobject]@{ id = [string]$_.Id; kind = $kind; name = [string]$_.Name; description = [string]$_.Description; publisher = [string]$_.Publisher; where = [string]$_.Where; enabled = [bool]$_.Enabled; advice = $adv; adviceNote = [string]$_.AdviceNote }
                })
            Out-Msg @{ t = 'result'; items = $rows }
        }
        { $_ -in 'startup-off', 'startup-on' } {
            $want = Get-IdList
            $on = ($Cmd -eq 'startup-on')
            $sel = @(Get-PckitStartupEntries | Where-Object { $want -contains $_.Id })
            $journal = Read-PckitJournal
            $ok = 0; $failed = 0; $i = 0
            foreach ($e in $sel) {
                $i++
                Out-Msg @{ t = 'progress'; i = $i - 1; n = $sel.Count; text = [string]$e.Name }
                $script:PckitCurrentAct = 'startup.' + $e.Id; $script:PckitCurrentTitle = $(if ($on) { 'Автозагрузка включена · ' } else { 'Автозагрузка отключена · ' }) + $e.Name
                $r = Set-PckitStartupEnabled -Entry $e -Enabled $on -Journal $journal
                if ($r.Status -eq 'ok') { $ok++ } else { $failed++ }
                Out-Msg @{ t = 'item'; id = [string]$e.Id; name = [string]$e.Name; ok = ($r.Status -eq 'ok'); msg = [string]$r.Message }
            }
            Out-Msg @{ t = 'result'; ok = $ok; failed = $failed }
        }
        'health' {
            $rep = Get-PckitHealthReport
            $rows = @($rep.Findings | ForEach-Object { [pscustomobject]@{ outcome = [string]$_.Outcome; severity = [string]$_.Severity; title = [string]$_.Title; detail = [string]$_.Detail; hint = [string]$_.Hint; link = [string]$_.Link; fix = [string]$_.FixAction } })
            Out-Msg @{ t = 'result'; items = $rows }
        }
        'repair-system' {
            $r = Invoke-PckitRepairSystem -OnStep { param($text) Out-Msg @{ t = 'progress'; i = 0; n = 0; text = $text } }
            Out-Msg @{ t = 'result'; dism = $r.DismCode; sfcCode = $r.SfcCode; sfc = $r.Sfc }
        }
        'repair-network' {
            $steps = @(Invoke-PckitRepairNetwork)
            foreach ($s in $steps) { Out-Msg @{ t = 'item'; id = $s.Text; name = $s.Text; ok = $s.Ok; msg = '' } }
            Out-Msg @{ t = 'result'; ok = @($steps | Where-Object { $_.Ok }).Count; failed = @($steps | Where-Object { -not $_.Ok }).Count }
        }
        'dns-adapters' {
            # работает и без интернета: по этому списку возвращают прежний DNS
            $undoable = Get-UndoableIds
            $rows = @(Get-PckitDnsAdapters | ForEach-Object {
                    [pscustomobject]@{ id = [string]$_.Id; name = [string]$_.Alias; servers = (@($_.Servers) -join ', '); ready = [bool]$_.Ready
                        reason = [string]$_.Reason; dhcp = [bool]$_.Dhcp; undoable = [bool]$undoable['dns.' + $_.Id] }
                })
            Out-Msg @{ t = 'result'; items = $rows }
        }
        'dns-bench' {
            # ids: [adapterId]
            $b = Get-PckitDnsBenchmark -AdapterId ([string]@(Get-IdList)[0]) -OnStep { param($text) Out-Msg @{ t = 'progress'; i = 0; n = 0; text = $text } }
            $rows = @($b.Rows | ForEach-Object { [pscustomobject]@{ key = $_.Key; name = $_.Name; servers = $_.Servers; ms = $(if ($null -eq $_.Ms) { -1 } else { $_.Ms }); current = [bool]$_.Current; doh = [bool]$_.Doh; note = [string]$_.Note } })
            Out-Msg @{ t = 'result'; items = $rows; snapshot = [string]$b.Snapshot; win11 = ([Environment]::OSVersion.Version.Build -ge 22000) }
        }
        'dns-set' {
            # ids: [adapterId, key, snapshot, "doh"?]
            $want = @(Get-IdList)
            if ($want.Count -lt 3) { throw 'Сначала выберите сетевой адаптер и DNS. Ничего не изменено.' }
            $script:PckitCurrentTitle = 'DNS сетевого адаптера'
            $done = @(Set-PckitDns -AdapterId $want[0] -Key $want[1] -ExpectedState $want[2] -Doh ($want -contains 'doh') -Journal (Read-PckitJournal))
            foreach ($d in $done) { Out-Msg @{ t = 'item'; id = $d.Alias; name = $d.Alias; ok = $d.Ok; msg = $d.Message } }
            Out-Msg @{ t = 'result'; ok = @($done | Where-Object { $_.Ok }).Count; failed = @($done | Where-Object { -not $_.Ok }).Count; undoCount = (Get-PckitJournalCount -Journal (Read-PckitJournal)) }
        }
        'apps-list' {
            $rows = @(Get-PckitBloatApps | ForEach-Object { [pscustomobject]@{ id = $_.Id; name = $_.Name; level = $_.Level; note = $_.Note } })
            Out-Msg @{ t = 'result'; items = $rows }
        }
        'apps-remove' {
            $want = @(Get-IdList)
            $all = @(Get-PckitBloatApps)
            $sel = @($all | Where-Object { $want -contains $_.Id })
            $ok = 0; $failed = 0; $i = 0
            foreach ($a in $sel) {
                Out-Msg @{ t = 'progress'; i = $i; n = $sel.Count; text = [string]$a.Name }
                $i++
                $r = Remove-PckitBloatApp -Id $a.Id
                if ($r.Ok) { $ok++ } else { $failed++ }
                Out-Msg @{ t = 'item'; id = [string]$a.Id; name = [string]$a.Name; ok = [bool]$r.Ok; msg = [string]$r.Message }
            }
            Out-Msg @{ t = 'result'; ok = $ok; failed = $failed }
        }
        'prio-list' {
            $set = @(Get-PckitPriorityExes)
            $games = @(Get-PckitSteamGames | ForEach-Object { [pscustomobject]@{ name = $_.Name; exe = $_.Exe; path = $_.Path; high = ($set -contains $_.Exe) } })
            Out-Msg @{ t = 'result'; games = $games; high = $set }
        }
        { $_ -in 'prio-set', 'prio-unset' } {
            $want = @(Get-IdList)
            $high = ($Cmd -eq 'prio-set')
            $journal = Read-PckitJournal
            $ok = 0; $failed = 0
            foreach ($exe in $want) {
                $script:PckitCurrentAct = 'prio.' + $exe; $script:PckitCurrentTitle = 'Приоритет процессора · ' + $exe
                $r = Set-PckitGamePriority -Exe ([string]$exe) -High $high -Journal $journal
                if ($r.Ok) { $ok++ } else { $failed++ }
                Out-Msg @{ t = 'item'; id = [string]$exe; name = [string]$exe; ok = [bool]$r.Ok; msg = [string]$r.Message }
            }
            Out-Msg @{ t = 'result'; ok = $ok; failed = $failed; undoCount = (Get-PckitJournalCount -Journal (Read-PckitJournal)) }
        }
        'steam-accounts' {
            [void](Read-PckitJournal) # до предложения закрыть Steam
            $accounts = @(Get-PckitSteamAccounts | ForEach-Object { [pscustomobject]@{ id = $_.Id; label = $_.Label } })
            $selected = Get-PckitSteamUserDir
            Out-Msg @{ t = 'result'; accounts = $accounts; selected = $(if ($selected) { Split-Path $selected -Leaf } else { '' }) }
        }
        'fps-status' {
            Out-Msg @{
                t       = 'result'
                bench   = (Get-BenchPayload)
                history = @(Get-PckitFpsHistory -Game 'cs2' -Source 'bench')
            }
        }
        'bench-check' { Out-Msg @{ t = 'result'; bench = (Get-BenchPayload) } }
        'bench-enable' {
            $a = @(Get-PckitActions -Directory $dataDir | Where-Object { $_.id -eq 'cs2.condebug' })
            $res = Invoke-PckitActions -Actions $a -Run
            $fails = @(@(@($res.Results)[0].Results) | Where-Object { $_.Status -in 'fail', 'skip' })
            if ($fails.Count) { throw ([string]$fails[0].Message) }
            # всё, что уже лежит в console.log, — старое: в историю попадут только следующие прогоны.
            # Сам Reset при нечитаемом логе запоминает его длину; сюда долетает только ошибка записи состояния.
            $warn = ''
            try { Reset-PckitCs2BenchState } catch { $warn = ('Запись консоли включена, но не удалось запомнить конец console.log ({0}) — первый результат может оказаться старым.' -f $_.Exception.Message) }
            Out-Msg @{ t = 'result'; bench = (Get-BenchPayload); warn = $warn }
        }
        'bios-info' { Out-Msg @{ t = 'result'; bios = (Get-PckitBiosInfo) } }
        'bios-restart' { Restart-PckitToFirmware; Out-Msg @{ t = 'result'; ok = $true } }
        'diag' {
            # отчёт о проблеме: только чтение, отправляет окно
            $rep = Get-PckitDiagReport -DataDir $dataDir -DpcSeconds 10 -OnStep { param($text) Out-Msg @{ t = 'progress'; i = 0; n = 0; text = $text } }
            Out-Msg @{ t = 'result'; report = $rep }
        }
        default { throw "unknown command: $Cmd" }
    }
} catch {
    Out-Msg @{ t = 'error'; msg = $_.Exception.Message }
    exit 1
} finally {
    if ($journalLock) { try { $journalLock.ReleaseMutex() } catch { }; $journalLock.Dispose() }
}
