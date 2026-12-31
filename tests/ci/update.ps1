#Requires -Version 5.1
# Сквозная проверка автообновления на одноразовой Windows (GitHub Actions). МЕНЯЕТ СИСТЕМУ, на обычном ПК не запускается.
# Собирает две копии программы: «текущую» и 9.9.9. В копиях подменены только адрес сервера и открытый ключ,
# обе берут обновления с маленького сервера на этой же машине.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Только для одноразовой Windows в GitHub Actions.' }
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$work = Join-Path $env:TEMP 'nolagi-update-test'
$web = Join-Path $work 'web'
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory -Force $web | Out-Null
$utf8 = New-Object Text.UTF8Encoding($false)
$script:Fail = 0
function Check { param([string]$Name, [bool]$Ok, [string]$Info = '') if ($Ok) { Write-Host "PASS  $Name" } else { $script:Fail++; Write-Host "FAIL  $Name  $Info" } }

$rsa = New-Object Security.Cryptography.RSACryptoServiceProvider 3072
$rsa.PersistKeyInCsp = $false
$public = $rsa.ToXmlString($false)
$base = 'http://127.0.0.1:18099'
$current = [regex]::Match([IO.File]::ReadAllText("$repo\app\src\App.cs"), 'const string Version = "([^"]+)"').Groups[1].Value

function Edit-Once { param([string]$File, [string]$Pattern, [string]$New)
    $t = [IO.File]::ReadAllText($File); $m = [regex]::Matches($t, $Pattern)
    if ($m.Count -ne 1) { throw "$File : найдено $($m.Count) мест для $Pattern" }
    [IO.File]::WriteAllText($File, $t.Substring(0, $m[0].Index) + $New + $t.Substring($m[0].Index + $m[0].Length), $utf8) }
function New-Build { param([string]$Version)
    $d = Join-Path $work "src-$Version"; New-Item -ItemType Directory -Force $d | Out-Null
    foreach ($x in 'app', 'engine', 'data') { Copy-Item (Join-Path $repo $x) $d -Recurse }
    Edit-Once "$d\app\src\App.cs" 'const string Version = "[^"]+"' "const string Version = `"$Version`""
    Edit-Once "$d\app\src\Core.cs" 'public const string Base = "[^"]+"' "public const string Base = `"$base`""
    Edit-Once "$d\app\src\Core.cs" 'public const string OldBase = "[^"]+"' "public const string OldBase = `"$base/old`""
    Edit-Once "$d\app\src\Core.cs" 'public static string PublicKey = "[^"]+"' "public static string PublicKey = `"$public`""
    # Точки аварийного завершения встраиваются только в одноразовый экземпляр.
    Edit-Once "$d\app\src\App.cs" 'Updater.BeginStartup\(\);' 'Updater.BeginStartup(); if (App.Version == "9.9.9" && Environment.GetEnvironmentVariable("NOLAGI_CRASH_TEST") == "startup") Environment.Exit(72);'
    Edit-Once "$d\app\src\App.cs" 'BeginUpdateSearch\(\);' 'BeginUpdateSearch(); if (Environment.GetEnvironmentVariable("NOLAGI_CRASH_TEST") == "hang" || (App.Version == "9.9.9" && Environment.GetEnvironmentVariable("NOLAGI_CRASH_TEST") == "hangnew")) await Task.Delay(300000);'
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$d\app\build.ps1" 3>$null | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "сборка $Version не удалась" }
    return "$d\dist\Nolagi.exe" }

$oldExe = New-Build $current
$newExe = New-Build '9.9.9'
Copy-Item $newExe "$web\Nolagi-9.9.9.exe"
$sha = (Get-FileHash $newExe -Algorithm SHA256).Hash.ToLowerInvariant()
$good = [Convert]::ToBase64String($rsa.SignData([Text.Encoding]::UTF8.GetBytes("nolagi-update|9.9.9|$sha"), 'SHA256'))
$stranger = New-Object Security.Cryptography.RSACryptoServiceProvider 3072; $stranger.PersistKeyInCsp = $false
$forged = [Convert]::ToBase64String($stranger.SignData([Text.Encoding]::UTF8.GetBytes("nolagi-update|9.9.9|$sha"), 'SHA256'))
function Set-Offer { param([string]$Sig) [IO.File]::WriteAllText("$web\update.json", (@{ latest = @{ version = '9.9.9'; notes = 'test'; sha256 = $sha; size = (Get-Item $newExe).Length; url = "$base/download/Nolagi-9.9.9.exe"; sig = $Sig }; announcements = @() } | ConvertTo-Json -Depth 4 -Compress), $utf8) }

$server = Start-Job -ArgumentList $web, $base {
    param($web, $base)
    $l = New-Object Net.HttpListener; $l.Prefixes.Add("$base/"); $l.Start()
    while ($true) {
        $c = $l.GetContext(); $p = $c.Request.Url.AbsolutePath
        [IO.File]::AppendAllText("$web\log.txt", "$p`r`n")
        try {
            $f = if ($p -eq '/api/v1/update') { "$web\update.json" } elseif ($p -like '/download/*') { Join-Path $web ([IO.Path]::GetFileName($p)) } else { '' }
            if ($f -and (Test-Path $f)) { $b = [IO.File]::ReadAllBytes($f); $c.Response.ContentLength64 = $b.Length; $c.Response.OutputStream.Write($b, 0, $b.Length) } else { $c.Response.StatusCode = 404 }
        } catch { } finally { $c.Response.Close() }
    }
}

# уведомление Windows на экране: ищем его окно. Сначала проверяем на своём, видны ли уведомления на этой машине вообще
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
function Find-Toast { param([string]$Text)
    foreach ($w in [Windows.Automation.AutomationElement]::RootElement.FindAll('Children', [Windows.Automation.Condition]::TrueCondition)) {
        if ($w.Current.ClassName -notmatch 'CoreWindow|Toast|Xaml|tooltips') { continue }
        if ($w.Current.Name -like "*$Text*") { return $true }
        foreach ($x in $w.FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition)) { if ($x.Current.Name -like "*$Text*") { return $true } }
    }
    return $false }
$ni = New-Object Windows.Forms.NotifyIcon; $ni.Icon = [Drawing.SystemIcons]::Application; $ni.Visible = $true; $ni.ShowBalloonTip(5000, 'Проверка видимости', 'Проверка', 'Info')
$toasts = $false; for ($i = 0; $i -lt 30 -and -not $toasts; $i++) { [Windows.Forms.Application]::DoEvents(); $toasts = Find-Toast 'Проверка видимости'; Start-Sleep -Milliseconds 300 }
$ni.Dispose(); Write-Host "Уведомления на этой машине видны: $toasts"

$inst = Join-Path $env:ProgramFiles 'Nolagi\Nolagi.exe'
$cfg = Join-Path $env:LOCALAPPDATA 'Nolagi\client.json'
function Stop-Nolagi { Get-Process Nolagi* -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 1 }
function Reset-Install { Stop-Nolagi
    New-Item -ItemType Directory -Force (Split-Path $inst), (Split-Path $cfg) | Out-Null
    Get-ChildItem -LiteralPath (Split-Path $inst) -Filter 'Nolagi.exe.*' -File | Remove-Item -Force
    Copy-Item $oldExe $inst -Force
    [IO.File]::WriteAllText($cfg, '{"id":"ci-update-test-0001","nick":"","consent":false,"asked":true,"autoUpdate":true}', $utf8)
    # прежние копии обрывали нарочно: без этого окно открылось бы в режиме восстановления
    Remove-Item (Join-Path $env:LOCALAPPDATA 'Nolagi\starts.txt') -Force -ErrorAction SilentlyContinue
    if (Test-Path "$web\log.txt") { Remove-Item "$web\log.txt" } }
function Get-Installed { try { [Diagnostics.FileVersionInfo]::GetVersionInfo($inst).FileVersion } catch { '' } }
function Wait-For { param([scriptblock]$Test, [int]$Seconds = 150) for ($i = 0; $i -lt $Seconds; $i++) { if (& $Test) { return $true }; Start-Sleep 1 }; return $false }
function Test-Served { param([string]$Part) (Test-Path "$web\log.txt") -and (@(Get-Content "$web\log.txt" -ErrorAction SilentlyContinue) -like "*$Part*").Count -gt 0 }

try {
    Write-Host '===== обрыв при замене программы'
    $probe = Join-Path $work 'interrupt.ps1'
    [IO.File]::WriteAllText($probe, @"
param([string]`$at,[string]`$target)
[void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes('$oldExe'))
[Pckit.UpdateFiles]::Switch(`$target,'$newExe','$sha',[Action[string]]{param(`$step) if (`$step -eq `$at) { [Environment]::Exit(71) } })
exit 1
"@, $utf8)
    $oldHash = (Get-FileHash $oldExe).Hash
    foreach ($step in 'staged', 'verified', 'backup', 'trial', 'replaced', 'checked') {
        $testDir = Join-Path $work $step
        New-Item -ItemType Directory -Path $testDir -Force | Out-Null
        $file = Join-Path $testDir 'Nolagi.exe'
        Copy-Item $oldExe $file
        & powershell.exe -NoProfile -NonInteractive -File $probe $step $file
        Check "достигнута точка $step" ($LASTEXITCODE -eq 71)
        $h = (Get-FileHash $file).Hash
        Check "после $step целый exe и прежняя версия" ($h -eq $oldHash -or ($h -eq $sha -and (Get-FileHash "$file.previous").Hash -eq $oldHash))
    }

    Write-Host '===== проверка ПК не отвечает'
    Reset-Install; Set-Offer $forged
    [IO.File]::WriteAllText((Join-Path $env:LOCALAPPDATA 'Nolagi\starts.txt'), "$current|5")   # и после многих неудачных запусков
    $env:NOLAGI_CRASH_TEST = 'hang'
    try { Start-Process $inst '/tray' } finally { $env:NOLAGI_CRASH_TEST = $null }
    Check 'даже без сканирования ищем исправления' (Wait-For { Test-Served '/api/v1/update' } 45)

    Write-Host '===== чужая подпись'
    Reset-Install; Set-Offer $forged
    Start-Process $inst '/tray'
    Check 'программа спросила об обновлении' (Wait-For { Test-Served '/api/v1/update' })
    Start-Sleep 8
    Check 'файл с чужой подписью даже не скачивается' (-not (Test-Served '/download/'))
    Check 'версия не изменилась' ((Get-Installed) -eq $current) (Get-Installed)

    Write-Host '===== в трее: обновляется и перезапускается сама'
    Reset-Install; Set-Offer $good
    $p0 = Start-Process $inst '/tray' -PassThru
    Check 'новая версия на месте' (Wait-For { (Get-Installed) -eq '9.9.9' }) (Get-Installed)
    Check 'файл тот самый' ((Get-FileHash $inst).Hash -eq $sha)
    Check 'прежняя копия закрылась' ($p0.WaitForExit(20000))
    Start-Sleep 5
    $run = @(Get-Process Nolagi -ErrorAction SilentlyContinue)
    Check 'новая версия работает' ($run.Count -eq 1 -and $run[0].Id -ne $p0.Id) "процессов: $($run.Count)"
    Check 'старая версия доступна и запуск подтверждён' (Wait-For { (Test-Path "$inst.previous") -and (Get-FileHash "$inst.previous").Hash -eq $oldHash -and -not (Get-ChildItem (Split-Path $inst) -Filter '*.trial-*') } 120)
    Check 'версия в списке программ' (Wait-For { (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Nolagi').DisplayVersion -eq '9.9.9' } 30)

    $c = $null
    if ($toasts) { Check 'уведомление Windows «Nolagi обновилась»' (Wait-For { Find-Toast 'Nolagi обновилась до 9.9.9' } 60) }
    Check 'после обновления есть что показать' (Wait-For { try { $script:c = Get-Content $cfg -Raw -Encoding UTF8 | ConvertFrom-Json } catch { }; $script:c.lastVersion -eq '9.9.9' -and $null -ne $script:c.newsFrom } 60) "$($script:c.lastVersion) / $($script:c.newsFrom)"

    Write-Host '===== открытое окно: ставится при закрытии'
    Reset-Install
    $p1 = Start-Process $inst -PassThru
    Check 'обновление скачано заранее' (Wait-For { Test-Served '/download/' })
    Start-Sleep 5
    Check 'пока окно открыто, программа не меняется' ((Get-Installed) -eq $current -and -not $p1.HasExited)
    $p1.Refresh(); [void]$p1.CloseMainWindow()
    Check 'программа закрылась' ($p1.WaitForExit(30000))
    Check 'после закрытия стоит новая версия' (Wait-For { (Get-Installed) -eq '9.9.9' } 45) (Get-Installed)
    Start-Sleep 3
    Check 'сама не открылась снова' (@(Get-Process Nolagi -ErrorAction SilentlyContinue).Count -eq 0)

    foreach ($reason in 'disabled', 'withdrawn') {
        Write-Host "===== отказ от уже скачанного файла ($reason)"
        Reset-Install; Set-Offer $good
        $p = Start-Process $inst -PassThru
        Check 'файл запрошен' (Wait-For { Test-Served '/download/' })
        Check 'загрузка окна завершена' (Wait-For { try { (Get-Content $cfg -Raw -Encoding UTF8 | ConvertFrom-Json).lastVersion -eq $current } catch { $false } })
        if ($reason -eq 'withdrawn') { [IO.File]::WriteAllText("$web\update.json", '{"latest":null}', $utf8) }
        else { [IO.File]::WriteAllText($cfg, '{"id":"ci-update-test-0001","asked":true,"autoUpdate":false}', $utf8) }
        $p.Refresh(); [void]$p.CloseMainWindow()
        Check 'окно закрыто' ($p.WaitForExit(30000))
        Check 'завершена проверка перед заменой' (Wait-For { -not (Get-Process NolagiUpdate -ErrorAction SilentlyContinue) } 45)
        Check 'скачанная версия не установлена' ((Get-Installed) -eq $current)
        Check 'очередь очищена' (-not (Get-ChildItem (Split-Path $inst) -Filter '*.stage'))
    }

    Write-Host '===== новая версия падает до открытия окна'
    Reset-Install; Set-Offer $good
    $env:NOLAGI_CRASH_TEST = 'startup'
    try { Start-Process $inst '/tray' } finally { $env:NOLAGI_CRASH_TEST = $null }
    Check 'сбой записан, прежняя версия вернулась' (Wait-For { (Test-Path "$inst.failed-9.9.9") -and (Get-Installed) -eq $current } 120)
    Stop-Nolagi
    Remove-Item "$web\log.txt" -ErrorAction SilentlyContinue
    Start-Process $inst '/tray'
    Check 'сервер всё ещё предлагает проблемный релиз' (Wait-For { Test-Served '/api/v1/update' })
    Start-Sleep 8
    Check 'проблемная версия повторно не загружается' (-not (Test-Served '/download/') -and (Get-Installed) -eq $current)

    Write-Host '===== новую версию закрыли до конца первой проверки'
    Reset-Install; Set-Offer $good
    $env:NOLAGI_CRASH_TEST = 'hangnew'
    try { Start-Process $inst '/tray' } finally { $env:NOLAGI_CRASH_TEST = $null }
    Check 'новая версия запустилась и ещё проверяет ПК' (Wait-For { (Get-Installed) -eq '9.9.9' -and (Get-Content (Get-ChildItem (Split-Path $inst) -Filter '*.trial-*').FullName -Raw) -eq 'started' } 120)
    Start-Sleep 3
    $exit = [Threading.EventWaitHandle]::OpenExisting('Local\Nolagi.Exit'); [void]$exit.Set(); $exit.Dispose()
    Check 'программа и помощник закрылись' (Wait-For { -not (Get-Process Nolagi, NolagiUpdate -ErrorAction SilentlyContinue) } 60)
    Check 'новая версия осталась и не считается сбойной' ((Get-Installed) -eq '9.9.9' -and -not (Test-Path "$inst.failed-9.9.9")) (Get-Installed)
    Start-Process $inst '/tray'
    Check 'следующий запуск подтвердил её' (Wait-For { -not (Get-ChildItem (Split-Path $inst) -Filter '*.trial-*') } 120)
    Check 'прежняя версия всё ещё в запасе' ((Get-Installed) -eq '9.9.9' -and (Get-FileHash "$inst.previous").Hash -eq $oldHash)

    Write-Host '===== автообновление выключено'
    Reset-Install
    [IO.File]::WriteAllText($cfg, '{"id":"ci-update-test-0001","nick":"","consent":false,"asked":true,"autoUpdate":false}', $utf8)
    Start-Process $inst '/tray'
    Check 'программа спросила об обновлении' (Wait-For { Test-Served '/api/v1/update' })
    Start-Sleep 8
    Check 'ничего не скачала и не поставила' (-not (Test-Served '/download/') -and (Get-Installed) -eq $current)

    Write-Host '===== ручное обновление с прошлых выпусков'
    $previous = [ordered]@{
        '1.5.1' = '4d6948fdd3d279d693f05e0e6effa5bffd4d84aa44f637c82b9b639b7c0e3a3a'
        '2.0.1' = '8ba1f1e9e06ec1869fb98ecb767c2cae3a76bc5aad36d20d46ba2834006dcffa'
        '2.2.1' = '396db84e96e4fa91e1588ea956451272df1a53a15a5786644786e48d5de1da39'
    }
    [Net.ServicePointManager]::SecurityProtocol = 'Tls12'
    foreach ($v in $previous.Keys) {
        Reset-Install
        $prev = Join-Path $work "$v.exe"
        Invoke-WebRequest "https://github.com/khamrabekoff/nolagi/releases/download/nolagi-$v/Nolagi.exe" -OutFile $prev -UseBasicParsing
        if ((Get-FileHash $prev).Hash -ne $previous[$v]) { throw "Изменился контрольный файл $v" }
        # Не запускаем старый онлайн-клиент. Он служит существующей установленной копией для штатного ручного перехода.
        Copy-Item $prev $inst -Force
        [IO.File]::WriteAllText("$web\update.json", '{"latest":null}', $utf8)
        [IO.File]::WriteAllText($cfg, '{"id":"ci-migration-user","asked":true,"nick":"keep","consent":false}', $utf8)
        Start-Process $oldExe '/tray'
        Check "переход $v -> $current" (Wait-For { (Get-Installed) -eq $current } 40) (Get-Installed)
        Check "сохранена $v" ((Get-FileHash "$inst.previous").Hash -eq $previous[$v])
        Check 'прочитаны настройки прежней версии' (Wait-For { try { $c = Get-Content $cfg -Raw -Encoding UTF8 | ConvertFrom-Json; $c.nick -eq 'keep' -and $c.lastVersion -eq $current } catch { $false } })
    }
}
finally {
    Stop-Nolagi
    foreach ($f in 'nolagi.log') { $x = Join-Path (Split-Path $cfg) $f; if ($script:Fail -and (Test-Path $x)) { Write-Host "--- $f"; Get-Content $x -Encoding UTF8 -Tail 30 | Write-Host } }
    if ($script:Fail -and (Test-Path "$web\log.txt")) { Write-Host '--- запросы'; Get-Content "$web\log.txt" | Write-Host }
    Stop-Job $server; Remove-Job $server -Force
}
if ($script:Fail) { Write-Host "Провалено: $script:Fail"; exit 1 }
Write-Host 'Автообновление работает'
