#Requires -Version 5.1
# pckit engine | cs2: autoexec.cfg и параметры запуска Steam. Только обычные консольные команды игры —
# никаких сторонних файлов в папке игры, ничего, что трогает античит (FACEIT/VAC).

$script:PckitCfgBegin = '// >>> pckit: начало (не редактируйте между этими строками — pckit перезапишет)'
$script:PckitCfgEnd = '// <<< pckit: конец'
$script:PckitCfgPattern = '(?ms)^' + [regex]::Escape($script:PckitCfgBegin) + '\r?\n(.*?)^' + [regex]::Escape($script:PckitCfgEnd) + '(?=\r?$)'

# игры с autoexec.cfg: шаг/проверка с "game": "dota" работают с Dota 2, без поля — с CS2
function Get-PckitGameName {
    param([string]$Game)
    if ($Game -eq 'dota') { return 'Dota 2' }
    return 'CS2'
}

function Get-PckitCs2CfgDir {
    param([string]$Game = 'cs2')
    if ($Game -eq 'dota') { $root = Find-PckitDota2; $sub = 'game\dota\cfg' }
    else { $root = Find-PckitCs2; $sub = 'game\csgo\cfg' }
    if (-not $root) { return $null }
    $dir = Join-Path $root $sub
    if (Test-Path -LiteralPath $dir) { return $dir }
    return $null
}

function Get-PckitBackupDir {
    $dir = Join-Path (Get-PckitStateRoot) 'backup'
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
    return $dir
}

function New-PckitFileBackup {
    param([string]$Path)
    $name = '{0}-{1}-{2}' -f (Get-Date).ToString('yyyyMMdd-HHmmss'), ([guid]::NewGuid().ToString('N').Substring(0, 6)), (Split-Path -Leaf $Path)
    $dest = Join-Path (Get-PckitBackupDir) $name
    Copy-Item -LiteralPath $Path -Destination $dest -Force
    return $dest
}

# текст блока pckit внутри autoexec.cfg
function Get-PckitCs2CfgBlock {
    param([string[]]$Lines)
    return (@($script:PckitCfgBegin) + @($Lines) + @($script:PckitCfgEnd)) -join "`r`n"
}

# вставить/заменить блок pckit, остальной текст пользователя не трогаем
function Set-PckitCfgBlockText {
    param([string]$Text, [string]$Block)
    $pattern = [regex]::new($script:PckitCfgPattern)
    if ($pattern.IsMatch($Text)) {
        return $pattern.Replace($Text, { param($m) $Block }, 1)
    }
    $t = $Text.TrimEnd()
    if ($t) { $t += "`r`n`r`n" }
    return ($t + $Block + "`r`n")
}

function Get-PckitCfgBlockLines {
    param([string]$Text)
    $m = [regex]::Match($Text, $script:PckitCfgPattern)
    if (-not $m.Success) { return $null }
    return @($m.Groups[1].Value -split '\r?\n' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
}

# шаг: { "type": "cs2cfg", "lines": ["rate 786432", ...] }
function Invoke-PckitStepCs2Cfg {
    param($Step, $Journal, [switch]$Run)

    $game = [string]$Step.game
    $dir = Get-PckitCs2CfgDir -Game $game
    if (-not $dir) { return [pscustomobject]@{ Status = 'skip'; Message = ('{0} не найдена' -f (Get-PckitGameName $game)); Failed = 0 } }
    $file = Join-Path $dir 'autoexec.cfg'
    $lines = @($Step.lines | ForEach-Object { [string]$_ })
    $block = Get-PckitCs2CfgBlock -Lines $lines
    $exists = Test-Path -LiteralPath $file
    $old = if ($exists) { [IO.File]::ReadAllText($file) } else { '' }

    $cur = Get-PckitCfgBlockLines -Text $old
    if ($cur -and ((@($cur) -join "`n") -eq ((@($lines | ForEach-Object { $_.Trim() } | Where-Object { $_ })) -join "`n"))) {
        return [pscustomobject]@{ Status = 'ok'; Message = 'уже так'; Failed = 0 }
    }
    if (-not $Run) {
        $what = if ($exists) { 'дописать блок pckit в autoexec.cfg' } else { 'создать autoexec.cfg' }
        return [pscustomobject]@{ Status = 'dry'; Message = $what; Failed = 0 }
    }
    try {
        $new = Set-PckitCfgBlockText -Text $old -Block $block
        # копия на всякий случай; откат же убирает только блок pckit — правки пользователя после этого сохраняются
        if ($exists) { [void](New-PckitFileBackup -Path $file) }
        if ($Journal) {
            $previous = [regex]::Match($old, $script:PckitCfgPattern).Value
            Add-PckitCs2Tracked -Journal $Journal -Kind 'cfg' -File $file -Created (-not $exists) -Game $game -PreviousBlock $previous
        }
        # без BOM: движок Source 2 читает cfg как обычный текст
        [IO.File]::WriteAllText($file, $new, (New-Object System.Text.UTF8Encoding($false)))
        return [pscustomobject]@{ Status = 'ok'; Message = ''; Failed = 0 }
    } catch {
        return [pscustomobject]@{ Status = 'fail'; Message = $_.Exception.Message; Failed = 1 }
    }
}

function Test-PckitVerifyCs2Cfg {
    param($Verify)
    $game = [string]$Verify.game
    $dir = Get-PckitCs2CfgDir -Game $game
    if (-not $dir) { return [pscustomobject]@{ Ok = $false; Detail = ('{0} не найдена' -f (Get-PckitGameName $game)); NotApplicable = $true } }
    $file = Join-Path $dir 'autoexec.cfg'
    if (-not (Test-Path -LiteralPath $file)) { return [pscustomobject]@{ Ok = $false; Detail = 'autoexec.cfg нет'; NotApplicable = $false } }
    $cur = Get-PckitCfgBlockLines -Text ([IO.File]::ReadAllText($file))
    $want = @($Verify.lines | ForEach-Object { ([string]$_).Trim() } | Where-Object { $_ })
    $ok = [bool]($cur -and (-not $want.Count -or (($cur -join "`n") -ceq ($want -join "`n"))))
    $detail = if ($ok) { 'блок Nolagi совпадает' } elseif ($cur) { 'в autoexec.cfg другая версия блока Nolagi' } else { 'в autoexec.cfg нет блока Nolagi' }
    return [pscustomobject]@{ Ok = $ok; Partial = [bool]($cur -and -not $ok); Detail = $detail; NotApplicable = $false }
}

# ---------- localconfig.vdf (параметры запуска) ----------

# токены VDF: строки в кавычках и фигурные скобки, с позициями в тексте
function Get-PckitVdfTokens {
    param([string]$Text)
    $tokens = New-Object System.Collections.ArrayList
    $i = 0; $n = $Text.Length
    while ($i -lt $n) {
        $c = $Text[$i]
        if ($c -eq '"') {
            $start = $i; $i++
            $sb = New-Object System.Text.StringBuilder
            while ($i -lt $n -and $Text[$i] -ne '"') {
                if ($Text[$i] -eq '\' -and $i + 1 -lt $n) { [void]$sb.Append($Text[$i + 1]); $i += 2; continue }
                [void]$sb.Append($Text[$i]); $i++
            }
            $i++
            [void]$tokens.Add([pscustomobject]@{ Kind = 's'; Value = $sb.ToString(); Start = $start; End = $i })
        } elseif ($c -eq '{' -or $c -eq '}') {
            [void]$tokens.Add([pscustomobject]@{ Kind = [string]$c; Value = [string]$c; Start = $i; End = $i + 1 }); $i++
        } elseif ($c -eq '/' -and $i + 1 -lt $n -and $Text[$i + 1] -eq '/') {
            while ($i -lt $n -and $Text[$i] -ne "`n") { $i++ }
        } else { $i++ }
    }
    return $tokens.ToArray()
}

# найти блок по пути ключей (без учёта регистра): индекс токена '{' и '}' блока
function Find-PckitVdfBlock {
    param($Tokens, [string[]]$Path)
    $stack = New-Object System.Collections.ArrayList
    $pendingKey = $null
    for ($t = 0; $t -lt $Tokens.Count; $t++) {
        $tok = $Tokens[$t]
        if ($tok.Kind -eq 's') {
            if ($null -eq $pendingKey) {
                # ключ, если следом идёт '{' или строка-значение
                if ($t + 1 -lt $Tokens.Count -and $Tokens[$t + 1].Kind -eq 's') { $t++; continue }
                $pendingKey = $tok.Value
            }
        } elseif ($tok.Kind -eq '{') {
            [void]$stack.Add([pscustomobject]@{ Key = $pendingKey; Open = $t })
            $pendingKey = $null
            if ($stack.Count -eq $Path.Count) {
                $match = $true
                for ($k = 0; $k -lt $Path.Count; $k++) { if ([string]$stack[$k].Key -ine $Path[$k]) { $match = $false; break } }
                if ($match) {
                    # ищем закрывающую скобку
                    $depth = 0
                    for ($j = $t; $j -lt $Tokens.Count; $j++) {
                        if ($Tokens[$j].Kind -eq '{') { $depth++ }
                        elseif ($Tokens[$j].Kind -eq '}') { $depth--; if ($depth -eq 0) { return [pscustomobject]@{ Open = $t; Close = $j } } }
                    }
                    return $null
                }
            }
        } elseif ($tok.Kind -eq '}') {
            if ($stack.Count) { $stack.RemoveAt($stack.Count - 1) }
            $pendingKey = $null
        }
    }
    return $null
}

# значение ключа верхнего уровня внутри блока: { ValueToken } или $null
function Find-PckitVdfValue {
    param($Tokens, $Block, [string]$Key)
    $depth = 0
    for ($t = $Block.Open + 1; $t -lt $Block.Close; $t++) {
        $tok = $Tokens[$t]
        if ($tok.Kind -eq '{') { $depth++; continue }
        if ($tok.Kind -eq '}') { $depth--; continue }
        if ($depth -eq 0 -and $tok.Kind -eq 's' -and $t + 1 -lt $Block.Close -and $Tokens[$t + 1].Kind -eq 's') {
            if ($tok.Value -ieq $Key) { return $Tokens[$t + 1] }
            $t++
        }
    }
    return $null
}

function ConvertTo-PckitVdfString {
    param([string]$Value)
    return '"' + $Value.Replace('\', '\\').Replace('"', '\"') + '"'
}

function Get-PckitLocalConfigPath {
    $user = Get-PckitSteamUserDir
    if (-not $user) { return $null }
    $f = Join-Path $user 'config\localconfig.vdf'
    if (Test-Path -LiteralPath $f) { return $f }
    return $null
}

$script:PckitCs2AppPath = @('UserLocalConfigStore', 'Software', 'Valve', 'Steam', 'apps', '730')

function Get-PckitCs2LaunchOptions {
    $file = Get-PckitLocalConfigPath
    if (-not $file) { return $null }
    $text = [IO.File]::ReadAllText($file)
    $tokens = Get-PckitVdfTokens -Text $text
    $block = Find-PckitVdfBlock -Tokens $tokens -Path $script:PckitCs2AppPath
    if (-not $block) { return [pscustomobject]@{ File = $file; Value = ''; Found = $false } }
    $v = Find-PckitVdfValue -Tokens $tokens -Block $block -Key 'LaunchOptions'
    return [pscustomobject]@{ File = $file; Value = $(if ($v) { $v.Value } else { '' }); Found = $true }
}

# добавить недостающие параметры к уже заданным пользователем
function Merge-PckitLaunchOptions {
    param([string]$Current, [string[]]$Add)
    $result = $Current.Trim()
    foreach ($opt in $Add) {
        $o = $opt.Trim()
        if (-not $o) { continue }
        if ((' ' + $result + ' ') -like ('* ' + $o + ' *')) { continue }
        $result = ($result + ' ' + $o).Trim()
    }
    return $result
}

# шаг: { "type": "cs2launch", "add": ["+exec autoexec"] }
function Invoke-PckitStepCs2Launch {
    param($Step, $Journal, [switch]$Run)

    $file = Get-PckitLocalConfigPath
    if (-not $file) { return [pscustomobject]@{ Status = 'skip'; Message = 'не найден профиль Steam (localconfig.vdf)'; Failed = 0 } }
    $add = @($Step.add | ForEach-Object { [string]$_ })
    $text = [IO.File]::ReadAllText($file)
    $tokens = Get-PckitVdfTokens -Text $text
    $block = Find-PckitVdfBlock -Tokens $tokens -Path $script:PckitCs2AppPath
    if (-not $block) { return [pscustomobject]@{ Status = 'skip'; Message = 'CS2 ещё ни разу не запускалась в этом Steam'; Failed = 0 } }
    $valTok = Find-PckitVdfValue -Tokens $tokens -Block $block -Key 'LaunchOptions'
    $cur = if ($valTok) { $valTok.Value } else { '' }
    $new = Merge-PckitLaunchOptions -Current $cur -Add $add
    if ($new -eq $cur.Trim()) { return [pscustomobject]@{ Status = 'ok'; Message = 'уже так'; Failed = 0 } }
    if (-not $Run) { return [pscustomobject]@{ Status = 'dry'; Message = ('параметры запуска: {0}' -f $new); Failed = 0 } }

    # Steam держит файл в памяти и перезапишет его при выходе — менять только при закрытом Steam
    if (@(Get-Process -Name 'steam' -ErrorAction SilentlyContinue).Count) {
        return [pscustomobject]@{ Status = 'fail'; Message = 'закройте Steam (значок у часов → Выход) и примените ещё раз'; Failed = 1 }
    }
    try {
        if ($valTok) {
            $out = $text.Substring(0, $valTok.Start) + (ConvertTo-PckitVdfString $new) + $text.Substring($valTok.End)
        } else {
            $open = $tokens[$block.Open]
            # отступ как у соседних строк блока
            $lineStart = $text.LastIndexOf("`n", [math]::Max(0, $open.Start - 1)) + 1
            $indent = ($text.Substring($lineStart, $open.Start - $lineStart) -replace '[^\t ]', '') + "`t"
            $insert = "`n" + $indent + '"LaunchOptions"' + "`t`t" + (ConvertTo-PckitVdfString $new)
            $out = $text.Substring(0, $open.End) + $insert + $text.Substring($open.End)
        }
        [void](New-PckitFileBackup -Path $file)
        # в журнал — только добавленные параметры: откат уберёт их и не вернёт старую копию всего файла Steam
        $added = @($add | Where-Object { $_.Trim() -and (' ' + $cur.Trim() + ' ') -notlike ('* ' + $_.Trim() + ' *') } | ForEach-Object { $_.Trim() })
        if ($Journal) { Add-PckitCs2Tracked -Journal $Journal -Kind 'launch' -File $file -Added $added }
        [IO.File]::WriteAllText($file, $out, (New-Object System.Text.UTF8Encoding($false)))
        return [pscustomobject]@{ Status = 'ok'; Message = ''; Failed = 0 }
    } catch {
        return [pscustomobject]@{ Status = 'fail'; Message = $_.Exception.Message; Failed = 1 }
    }
}

function Test-PckitVerifyCs2Launch {
    param($Verify)
    $lo = $null
    try { $lo = Get-PckitCs2LaunchOptions } catch { }
    if (-not $lo) { return [pscustomobject]@{ Ok = $false; Detail = 'нет профиля Steam'; NotApplicable = $true } }
    if (-not $lo.Found) { return [pscustomobject]@{ Ok = $false; Detail = 'CS2 не запускалась'; NotApplicable = $true } }
    $missing = @(@($Verify.add) | Where-Object { (' ' + $lo.Value + ' ') -notlike ('* ' + ([string]$_).Trim() + ' *') })
    $detail = if ($lo.Value) { ('сейчас: {0}' -f $lo.Value) } else { 'пусто' }
    return [pscustomobject]@{ Ok = ($missing.Count -eq 0); Detail = $detail; NotApplicable = $false }
}

# ---------- журнал CS2 (journal.cs2): откат убирает только то, что добавил pckit ----------

function Add-PckitCs2Tracked {
    param($Journal, [string]$Kind, [string]$File, [bool]$Created = $false, [string[]]$Added = @(), [string]$Game = '', [string]$PreviousBlock = '')
    if (-not $Journal.Contains('cs2')) { $Journal.cs2 = New-Object System.Collections.ArrayList }
    if ($Kind -eq 'launch' -and -not @($Added).Count) { return }
    Add-PckitJournalEntry -Journal $Journal -Kind cs2 -Entry ([pscustomobject]@{
            kind    = $Kind
            file    = $File
            created = $Created
            added   = @($Added)
            game    = $Game
            previousBlock = $PreviousBlock
            at      = (Get-Date).ToString('s')
        })
}

function Get-PckitCs2EntryTitle {
    param($Entry)
    if ([string]$Entry.kind -eq 'launch') { return ('параметры запуска CS2: убрать {0}' -f ((@($Entry.added)) -join ' ')) }
    if ([string]$Entry.game -eq 'dota') { return 'autoexec.cfg Dota 2: убрать блок Nolagi' }
    return 'autoexec.cfg: убрать блок Nolagi'
}

# убрать из строки параметров запуска то, что добавлял pckit
function Remove-PckitLaunchOptions {
    param([string]$Current, [string[]]$Remove)
    $r = ' ' + $Current.Trim() + ' '
    foreach ($opt in @($Remove)) {
        $o = ([string]$opt).Trim()
        if (-not $o) { continue }
        $r = $r.Replace(' ' + $o + ' ', ' ')
    }
    return (($r -replace '\s+', ' ').Trim())
}

# убрать блок pckit из текста autoexec.cfg
function Remove-PckitCfgBlockText {
    param([string]$Text)
    return [regex]::Replace($Text, $script:PckitCfgPattern + '(?:\r?\n)?', '')
}


# 1.5.1: настройку «Dota 2: autoexec со счётчиком fps» убрали — красный счётчик fps (cl_showfps 1) мешал в игре.
# У тех, кто её уже включил, блок Nolagi в autoexec.cfg Dota 2 убирается сам при запуске программы.
function Remove-PckitDotaFpsCounter {
    $j = Read-PckitJournal
    $has = $false
    foreach ($e in @($j.cs2)) { if ($e -and [string]$e.act -eq 'dota.autoexec') { $has = $true } }
    if ($has) {
        $r = Restore-PckitJournal -Journal $j -Run -ActionId 'dota.autoexec'
        return [bool]($r.Ok -gt 0)
    }
    # блок без записи в журнале (например, откат «Вернуть всё» сорвался): убираем по метке, если в нём счётчик fps
    $dir = Get-PckitCs2CfgDir -Game 'dota'
    if (-not $dir) { return $false }
    $file = Join-Path $dir 'autoexec.cfg'
    if (-not (Test-Path -LiteralPath $file)) { return $false }
    $text = [IO.File]::ReadAllText($file)
    $lines = Get-PckitCfgBlockLines -Text $text
    if (-not $lines -or -not (@($lines) -contains 'cl_showfps 1')) { return $false }
    [void](New-PckitFileBackup -Path $file)
    [IO.File]::WriteAllText($file, (Remove-PckitCfgBlockText -Text $text), (New-Object System.Text.UTF8Encoding($false)))
    return $true
}

# откат одной записи: { Status = ok|skip|fail; Message }
function Restore-PckitCs2Entry {
    param($Entry)
    $file = [string]$Entry.file
    try {
        if (-not $file -or -not (Test-Path -LiteralPath $file)) { return [pscustomobject]@{ Status = 'skip'; Message = 'файла уже нет' } }
        $text = [IO.File]::ReadAllText($file)
        $enc = New-Object System.Text.UTF8Encoding($false)

        if ([string]$Entry.kind -eq 'cfg') {
            $new = if ($Entry.previousBlock) { Set-PckitCfgBlockText -Text $text -Block ([string]$Entry.previousBlock) }
            else { Remove-PckitCfgBlockText -Text $text }
            if ($Entry.created -and -not $new.Trim()) { Remove-Item -LiteralPath $file -Force; return [pscustomobject]@{ Status = 'ok'; Message = 'файл удалён (его создал pckit)' } }
            if ($new -ne $text) { [IO.File]::WriteAllText($file, $new, $enc) }
            return [pscustomobject]@{ Status = 'ok'; Message = '' }
        }

        # localconfig.vdf: Steam держит его в памяти и перезапишет при выходе — менять только при закрытом Steam
        if (@(Get-Process -Name 'steam' -ErrorAction SilentlyContinue).Count) {
            return [pscustomobject]@{ Status = 'fail'; Message = 'закройте Steam (значок у часов → Выход) и отмените ещё раз' }
        }
        $tokens = Get-PckitVdfTokens -Text $text
        $block = Find-PckitVdfBlock -Tokens $tokens -Path $script:PckitCs2AppPath
        if (-not $block) { return [pscustomobject]@{ Status = 'skip'; Message = 'CS2 нет в профиле Steam' } }
        $valTok = Find-PckitVdfValue -Tokens $tokens -Block $block -Key 'LaunchOptions'
        if (-not $valTok) { return [pscustomobject]@{ Status = 'skip'; Message = 'параметров запуска уже нет' } }
        $new = Remove-PckitLaunchOptions -Current $valTok.Value -Remove @($Entry.added)
        if ($new -ne $valTok.Value) {
            $out = $text.Substring(0, $valTok.Start) + (ConvertTo-PckitVdfString $new) + $text.Substring($valTok.End)
            [IO.File]::WriteAllText($file, $out, $enc)
        }
        return [pscustomobject]@{ Status = 'ok'; Message = '' }
    } catch {
        return [pscustomobject]@{ Status = 'fail'; Message = $_.Exception.Message }
    }
}
