#Requires -Version 5.1
# Только искусственные файлы в новой временной папке. Не запускает Steam и не читает настоящий профиль.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
. "$repo\engine\Hardware.ps1"
. "$repo\engine\Journal.ps1"
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('NolagiFiles-' + [guid]::NewGuid().ToString('N'))
$script:PckitStateRoot = $tmp
$script:PckitCurrentAct = 'cs2.launch'
$steam = Join-Path $tmp 'Мои игры'
function Get-PckitSteamPath { $steam }
function Get-PckitActiveSteamAccount { '' }
function Get-ItemProperty { throw 'В тесте запрещено читать реестр' }
function Get-Process { }
function Get-PckitCs2CfgDir { $steam }
function Assert-Files($ok, $message) { if (-not $ok) { throw $message } }
try {
    $vdf = '"UserLocalConfigStore" { "Software" { "Valve" { "Steam" { "apps" { "730" { "LaunchOptions" "-mine" } } } } } }'
    foreach ($u in '321','457') {
        $dir = Join-Path $steam "userdata\$u\config"
        [void][IO.Directory]::CreateDirectory($dir)
        [IO.File]::WriteAllText((Join-Path $dir 'localconfig.vdf'), $vdf)
    }
    $a = Join-Path $steam 'userdata\321\config\localconfig.vdf'
    $b = Join-Path $steam 'userdata\457\config\localconfig.vdf'
    Assert-Files (-not (Get-PckitLocalConfigPath)) 'При двух аккаунтах нельзя выбирать последний изменённый'
    Assert-Files (@(Get-PckitSteamAccounts).Count -eq 2) 'Не обнаружены оба профиля'
    $script:PckitSteamAccount = '9999'
    Assert-Files (-not (Get-PckitLocalConfigPath)) 'Пропавший аккаунт не заменять другим'
    $script:PckitSteamAccount = '321'
    Assert-Files ((Get-PckitLocalConfigPath) -eq $a) 'Выбран не тот аккаунт'
    $j = New-PckitJournal
    $step = [pscustomobject]@{ add = @('-condebug') }
    $r = Invoke-PckitStepCs2Launch -Step $step -Journal $j -Run
    Assert-Files ($r.Status -eq 'ok' -and [IO.File]::ReadAllText($b) -ceq $vdf) ('Другой профиль затронут или ошибка записи ' + $r.Message)
    $saved = (Read-PckitJournal).cs2[0]
    Assert-Files ($saved.backup -and [IO.File]::ReadAllText($saved.backup) -ceq $vdf -and $saved.beforeHash -and $saved.afterHash) 'Копия VDF не связана с журналом'
    $updated = [IO.File]::ReadAllText($a)
    Assert-Files ($updated -like '*-mine -condebug*') 'Не сохранились исходные параметры'
    $replace = (Get-Item Function:\Complete-PckitGameFile).ScriptBlock
    try {
        function Complete-PckitGameFile { throw 'Обрыв до замены файла' }
        $r = Restore-PckitCs2Entry -Entry $saved
        Assert-Files ($r.Status -eq 'fail' -and [IO.File]::ReadAllText($a) -ceq $updated) 'Обрыв при возврате испортил VDF'
    } finally { Set-Item Function:\Complete-PckitGameFile $replace }
    $r = Restore-PckitCs2Entry -Entry $saved
    Assert-Files ($r.Status -eq 'ok' -and [IO.File]::ReadAllText($a) -ceq $vdf) 'Не вернулись параметры Steam'
    $cfg = Join-Path $steam 'autoexec.cfg'
    $original = 'bind f "+use"'
    [IO.File]::WriteAllText($cfg, $original)
    $step = [pscustomobject]@{ lines = @('rate 786432') }
    try {
        function Complete-PckitGameFile { throw 'Обрыв до замены файла' }
        $r = Invoke-PckitStepCs2Cfg -Step $step -Journal $j -Run
        Assert-Files ($r.Status -eq 'fail' -and [IO.File]::ReadAllText($cfg) -ceq $original) 'Обрыв испортил CFG'
    } finally { Set-Item Function:\Complete-PckitGameFile $replace }
    $r = Invoke-PckitStepCs2Cfg -Step $step -Journal $j -Run
    $saved = (Read-PckitJournal).cs2[-1]
    Assert-Files ($r.Status -eq 'ok' -and [IO.File]::ReadAllText($saved.backup) -ceq $original) ('Копия CFG не связана с журналом ' + $r.Message)
    $changed = [IO.File]::ReadAllText($cfg) + 'echo "моя строка"'
    [IO.File]::WriteAllText($cfg, $changed)
    $r = Restore-PckitCs2Entry -Entry $saved
    Assert-Files ($r.Status -eq 'ok' -and [IO.File]::ReadAllText($cfg).Contains('моя строка')) 'Возврат удалил чужую строку'
    Assert-Files (@(Get-ChildItem -LiteralPath $tmp -Filter '*.tmp' -Recurse).Count -eq 0) 'Остались файлы незавершённой записи'
    [IO.File]::WriteAllText($cfg, $original, [Text.UTF8Encoding]::new($true))
    $r = Invoke-PckitStepCs2Cfg -Step $step -Journal $j -Run
    Assert-Files ($r.Status -eq 'ok' -and [IO.File]::ReadAllBytes($cfg)[0] -eq 0xef) 'Потеряна исходная метка UTF-8'
    $saved = (Read-PckitJournal).cs2[-1]
    $r = Restore-PckitCs2Entry -Entry $saved
    Assert-Files ($r.Status -eq 'ok' -and [IO.File]::ReadAllBytes($cfg)[0] -eq 0xef -and [IO.File]::ReadAllText($cfg) -ceq $original) 'Оригинал восстановлен не полностью'
    $j = New-PckitJournal
    $script:PckitCurrentAct = 'dota.autoexec'
    $step = [pscustomobject]@{ game='dota'; lines=@('cl_showfps 1') }
    $r = Invoke-PckitStepCs2Cfg -Step $step -Journal $j -Run
    $recorded = [IO.File]::ReadAllText($cfg)
    Assert-Files ((Remove-PckitDotaFpsCounter -CheckOnly) -and [IO.File]::ReadAllText($cfg) -ceq $recorded) 'Проверка затронула Dota'
    [void](Save-PckitJournal (New-PckitJournal))
    Assert-Files ((Remove-PckitDotaFpsCounter -CheckOnly) -and [IO.File]::ReadAllText($cfg) -ceq $recorded) 'Проверка затронула Dota без журнала'
    Assert-Files (Remove-PckitDotaFpsCounter) 'Не удалось удалить по запросу блок без журнала'
    $repair = (Read-PckitJournal).cs2[0]
    Assert-Files ($repair.backup -and [IO.File]::ReadAllText($repair.backup) -ceq $recorded) 'Путь к копии до ручной правки не сохранён'
    Write-Host 'PASS Steam files'
} finally {
    if ((Split-Path $tmp -Leaf) -match '^NolagiFiles-[0-9a-f]{32}$' -and (Test-Path -LiteralPath $tmp)) { Remove-Item -LiteralPath $tmp -Recurse -Force }
}
