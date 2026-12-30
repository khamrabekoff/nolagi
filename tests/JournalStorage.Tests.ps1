#Requires -Version 5.1
# Проверка изолирована от реального ProgramData. Папку журнала заменяет обычный файл.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
. "$repo\engine\Journal.ps1"
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('NolagiStorage-' + [guid]::NewGuid().ToString('N'))
$original = $env:ProgramData
function Test-PckitAdmin { $false }
try {
    [void][IO.Directory]::CreateDirectory("$tmp\package\engine")
    $script:PckitEngineDir = "$tmp\package\engine"
    $env:ProgramData = $tmp
    [IO.File]::WriteAllText("$tmp\pckit", 'busy')
    $errorText = ''
    try { [void](Get-PckitStateRoot) } catch { $errorText = $_.Exception.Message }
    if ($errorText -notmatch 'истори|журнал' -or (Test-Path -LiteralPath "$tmp\package\state")) { throw 'Создан запасной журнал или не объяснена причина отказа' }
    $payload = [IO.File]::ReadAllText("$repo\app\src\Core.cs")
    if ($payload -notmatch '(?s)LegacyState\.MigrateInstalled\(baseDir\).*?Directory\.Delete\(Root, true\)') { throw 'Перед заменой пакета отсутствует перенос старых журналов' }
    if ([IO.File]::ReadAllText("$repo\app\src\Install.cs") -notmatch '(?s)LegacyState\.MigrateInstalled\(scripts\).*?Directory\.Delete\(scripts, true\)') { throw 'Удаление программы может затронуть историю' }
    Add-Type -Path "$repo\app\src\LegacyState.cs" -ReferencedAssemblies System.Web.Extensions,System.Core,System
    $old = "$tmp\package\app-aaaaaaaaaa\state"
    [void][IO.Directory]::CreateDirectory("$old\backup")
    $state = "$tmp\state"
    [void][IO.Directory]::CreateDirectory($state)
    [IO.File]::WriteAllText("$old\backup\game", 'Привет')
    $raw = ConvertTo-Json -InputObject @{files=@(@{target='game';backup="$old\backup\game"})}
    [IO.File]::WriteAllText("$old\undo.json",$raw)
    [Pckit.LegacyState]::Migrate("$tmp\package",$state)
    $loaded = [IO.File]::ReadAllText("$state\undo.json") | ConvertFrom-Json
    if (-not $loaded.files[0].backup.StartsWith($state) -or [IO.File]::ReadAllText($loaded.files[0].backup) -cne 'Привет') { throw 'Копия не перенесена' }
    [Pckit.LegacyState]::Migrate("$tmp\package",$state)
    if (@(([IO.File]::ReadAllText("$state\undo.json") | ConvertFrom-Json).files).Count -ne 1) { throw 'Повтор после обрыва удвоил записи' }
    $next = "$tmp\package\app-bbbbbbbbbb\state"
    [void][IO.Directory]::CreateDirectory($next)
    [IO.File]::WriteAllText("$next\undo.json",'{"registry":[{"name":"other"}]}')
    $blocked = $false
    try { [Pckit.LegacyState]::Migrate("$tmp\package",$state) } catch { $blocked = $true }
    if (-not $blocked -or -not (Test-Path -LiteralPath "$next\undo.json") -or [IO.File]::ReadAllText($loaded.files[0].backup) -cne 'Привет') { throw 'Конфликт старых журналов не остановил перенос' }
    # Если очистка старого пакета не удалась, последующие запуски не возвращают уже снятые настройки.
    $repeat = "$tmp\repeat"
    $same = "$tmp\old\app-cccccccccc\state"
    [void][IO.Directory]::CreateDirectory($same)
    [void][IO.Directory]::CreateDirectory($repeat)
    [IO.File]::WriteAllText("$same\one",'cfg')
    $body = ConvertTo-Json -InputObject @{cs2=@(@{file='autoexec.cfg';backup="$same\one"})}
    [IO.File]::WriteAllText("$same\undo.json",$body)
    [IO.File]::WriteAllText("$repeat\undo.json",$body)
    [Pckit.LegacyState]::Migrate("$tmp\old",$repeat)
    $first = [IO.File]::ReadAllText("$repeat\undo.json") | ConvertFrom-Json
    if (-not $first.cs2[0].backup.StartsWith($repeat)) { throw 'Путь в идентичной истории указывает в старую папку' }
    [IO.File]::WriteAllText("$repeat\undo.json",'{"cs2":[]}')
    [Pckit.LegacyState]::Migrate("$tmp\old",$repeat)
    if (([IO.File]::ReadAllText("$repeat\undo.json") | ConvertFrom-Json).cs2.Count) { throw 'Повторно добавлена возвращённая запись' }
    Write-Host 'PASS storage'
} finally {
    $env:ProgramData = $original
    if ((Split-Path $tmp -Leaf) -match '^NolagiStorage-[0-9a-f]{32}$' -and (Test-Path -LiteralPath $tmp)) { Remove-Item -LiteralPath $tmp -Recurse -Force }
}
