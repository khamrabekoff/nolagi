#Requires -Version 5.1
# Только читаем исходники. Обрывы в процессе замены и запуск проверяются на одноразовой Windows.
$ErrorActionPreference = 'Stop'
$root = Join-Path (Split-Path -Parent $PSScriptRoot) 'app\src'
$app = [IO.File]::ReadAllText("$root\App.cs")
$install = [IO.File]::ReadAllText("$root\Install.cs")
$core = [IO.File]::ReadAllText("$root\Core.cs")
$prefs = [IO.File]::ReadAllText("$root\Prefs.cs")
$errorsFound = @()
if ($app.Contains('Updater.RemoveOld()') -or $install.Contains('File.Delete(Exe)') -or $core.Contains('File.Move(exe, old)')) { $errorsFound += 'прежний exe исчезает до подтверждения новой версии' }
$begin = $app.IndexOf('BeginUpdateSearch();')
$scan = $app.IndexOf('Bridge.Run("scan"')
if ($begin -lt 0 -or $begin -ge $scan) { $errorsFound += 'обновление зависит от результата scan' }
if ($app.IndexOf('Updater.ConfirmStartup()') -lt $app.IndexOf('BuildShell();') -or $app -notmatch 'res.ContainsKey\("undoCount"\)') { $errorsFound += 'нет подтверждения окна, чтения журнала и завершения scan' }
if ($core -notmatch 'if \(App.Dev\) return Task.FromResult<Dictionary' -or $core -notmatch 'if \(App.Dev\) throw') { $errorsFound += 'тестовая программа может выйти на сервер' }
if ($prefs -notmatch 'if \(!on\) DiscardStaged\(' -or $app -notmatch 'DiscardStaged\(') { $errorsFound += 'не сбрасывается очередь при отказе или отзыве' }
if ($core -notmatch 'string.IsNullOrEmpty\(Key\) && !new Uri\(Base\).IsLoopback') { $errorsFound += 'CI без ключа выходит на боевой сервер' }
if ($errorsFound.Count) { throw ($errorsFound -join ', ') }
Write-Host 'PASS  Независимый запуск, проверка и отмена обновлений'
