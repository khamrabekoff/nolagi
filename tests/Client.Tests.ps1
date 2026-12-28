#Requires -Version 5.1
# Обновление, подпись, настройки и вспомогательный код клиента. Сеть, реестр и установленную программу не трогает.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('NolagiClient-' + [guid]::NewGuid())
$script:Pass = 0; $script:Fail = 0
function Assert-That { param([string]$Name, [bool]$Condition, [string]$Info = '')
    if ($Condition) { $script:Pass++; Write-Host "PASS  $Name" -ForegroundColor Green } else { $script:Fail++; Write-Host "FAIL  $Name  $Info" -ForegroundColor Red } }
function Test-Throws { param([scriptblock]$Do) try { & $Do | Out-Null; return $false } catch { return $true } }
$proc = $null
New-Item -ItemType Directory -Path "$tmp\app" -Force | Out-Null
try {
    foreach ($f in 'src', 'app.manifest', 'build.ps1', 'bridge.ps1', 'nolagi.ico') { Copy-Item -LiteralPath "$repo\app\$f" -Destination "$tmp\app" -Recurse }
    foreach ($d in 'data', 'engine', 'tools') { Copy-Item -LiteralPath "$repo\$d" -Destination $tmp -Recurse }
    & "$tmp\app\build.ps1" -Dev | Out-Null
    $exe = "$tmp\app\obj-dev\nolagi-dev.exe"
    [void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes($exe))

    # ---------- подпись обновления ----------
    $rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider 2048
    $rsa.PersistKeyInCsp = $false
    $keyFile = "$tmp\key.xml"
    [IO.File]::WriteAllText($keyFile, $rsa.ToXmlString($true))
    $real = [Pckit.UpdateSignature]::PublicKey
    Assert-That 'в программе только открытый ключ' ($real -match '<Modulus>' -and $real -notmatch '<D>|<P>|<Q>')
    $s = & "$tmp\tools\sign-release.ps1" -Exe $exe -KeyFile $keyFile
    Assert-That 'версия берётся из файла' ($s.Version -eq [Pckit.App]::Version) $s.Version
    Assert-That 'чужой ключ не подходит' (-not [Pckit.UpdateSignature]::Valid($s.Version, $s.Sha256, $s.Signature))
    [Pckit.UpdateSignature]::PublicKey = $rsa.ToXmlString($false)
    Assert-That 'верная подпись принята' ([Pckit.UpdateSignature]::Valid($s.Version, $s.Sha256.ToUpper(), $s.Signature))
    Assert-That 'другой файл отклонён' (-not [Pckit.UpdateSignature]::Valid($s.Version, ('0' * 64), $s.Signature))
    Assert-That 'старый файл нельзя выдать за новую версию' (-not [Pckit.UpdateSignature]::Valid('99.0.0', $s.Sha256, $s.Signature))
    foreach ($bad in '', $null, 'не base64', 'AAAA') { Assert-That "плохая подпись «$bad»" (-not [Pckit.UpdateSignature]::Valid($s.Version, $s.Sha256, $bad)) }
    $rel = { param($url, $sig) $d = New-Object 'System.Collections.Generic.Dictionary[string,object]'; $d['url'] = $url; $d['version'] = $s.Version; $d['sha256'] = $s.Sha256; $d['sig'] = $sig; , $d }
    Assert-That 'без подписи не скачиваем' (Test-Throws { [Pckit.Updater]::Download((& $rel '/download/x.exe' ''), $null) })
    Assert-That 'чужой адрес не скачиваем' (Test-Throws { [Pckit.Updater]::Download((& $rel 'https://example.com/download/x.exe' $s.Signature), $null) })

    # ---------- замена работающего exe ----------
    $run = "$tmp\run"; New-Item -ItemType Directory -Path $run | Out-Null
    $target = "$run\Программа Nolagi.exe"; $new = "$run\update.exe"
    Copy-Item "$env:SystemRoot\System32\PING.EXE" $target
    Copy-Item $exe $new
    $proc = Start-Process $target -ArgumentList '-n 60 127.0.0.1' -WindowStyle Hidden -PassThru
    Start-Sleep -Milliseconds 400
    Assert-That 'проверочный процесс работает' (-not $proc.HasExited)
    $before = (Get-FileHash -LiteralPath $target).Hash
    Assert-That 'подменённый файл не ставится' (Test-Throws { [Pckit.Updater]::SwapFiles($target, $new, ('0' * 64)) })
    Assert-That 'после отказа прежний файл на месте' ((Get-FileHash -LiteralPath $target).Hash -eq $before -and -not (Test-Path -LiteralPath "$target.new"))
    [Pckit.Updater]::SwapFiles($target, $new, $s.Sha256)
    Assert-That 'работающий exe заменён' ((Get-FileHash -LiteralPath $target).Hash -eq $s.Sha256)
    Assert-That 'прежняя версия рядом, скачанный файл убран' ((Test-Path -LiteralPath "$target.old") -and -not (Test-Path -LiteralPath $new))
    Assert-That 'старый процесс не оборвался' (-not $proc.HasExited)
    Copy-Item $exe $new
    [Pckit.Updater]::SwapFiles($target, $new, $s.Sha256)
    Assert-That 'второе обновление подряд, пока старая версия ещё открыта' ((Get-FileHash -LiteralPath $target).Hash -eq $s.Sha256)

    # ---------- мелочи, которые видит человек ----------
    $forms = 1, 2, 5, 11, 14, 21, 22, 111 | ForEach-Object { [Pckit.MainWindow]::Plural($_, 'рекомендация', 'рекомендации', 'рекомендаций') }
    Assert-That 'склонение' (($forms -join '|') -eq '1 рекомендация|2 рекомендации|5 рекомендаций|11 рекомендаций|14 рекомендаций|21 рекомендация|22 рекомендации|111 рекомендаций') ($forms -join '|')
    Assert-That 'ссылки: только https и Параметры' ([Pckit.Links]::Allowed('https://nolagiapp.com/') -and [Pckit.Links]::Allowed('ms-settings:taskbar') -and -not [Pckit.Links]::Allowed('file:///c:/x.exe') -and -not [Pckit.Links]::Allowed('https://x" /e,calc') -and -not [Pckit.Links]::Allowed($null))
    $cfg = New-Object Pckit.Settings
    Assert-That 'новая установка: тема как в Windows, автообновление включено' ($cfg.ThemeMode -eq 'system' -and $cfg.AutoUpdate)
    $cfg.ThemeMode = 'dark'; Assert-That 'тёмная тема' $cfg.Dark
    $cfg.ThemeMode = 'light'; Assert-That 'светлая тема' (-not $cfg.Dark)

    # ---------- «Что нового»
    $log = "# Что нового`r`n`r`n## 3.0.0 · завтра`r`n- рано`r`n## 2.2.1`r`n- **Жирное.** Текст ``x```r`n## 2.2.0 · 28 декабря`r`n**Глава**`r`n- два`r`n## 2.1.0`r`n- три"
    $ver = { param($f, $t) (@([Pckit.WhatsNew]::Between($log, $f, $t)) | ForEach-Object Version) -join ',' }
    Assert-That 'перескочили через версии: показываем все пропущенные' ((& $ver '2.1.0' '2.2.1') -eq '2.2.1,2.2.0') (& $ver '2.1.0' '2.2.1')
    Assert-That 'прошлая версия неизвестна: только текущая' ((& $ver '' '2.2.1') -eq '2.2.1') (& $ver '' '2.2.1')
    $before = { param($json) [Pckit.Settings]::VersionBefore([Pckit.J]::Parse($json)) }
    Assert-That 'прежняя версия узнаётся по файлу настроек' ((& $before '{"matchReport":false,"autoUpdate":true}') -eq '2.2.0' -and (& $before '{"autoUpdate":false}') -eq '2.1.0' -and (& $before '{"asked":true}') -eq '2.0.1')
    Assert-That 'разметка убрана' ([Pckit.WhatsNew]::Plain('- **Жирное.** Текст `x`') -eq '•  Жирное. Текст x')
    Assert-That 'обновились — сообщаем' ([Pckit.WhatsNew]::Updated('2.2.0', '2.2.1', $true) -and [Pckit.WhatsNew]::Updated('', '2.2.1', $true))
    Assert-That 'новичку и без обновления — молчим' (-not [Pckit.WhatsNew]::Updated('', '2.2.1', $false) -and -not [Pckit.WhatsNew]::Updated('2.2.1', '2.2.1', $true) -and -not [Pckit.WhatsNew]::Updated('2.3.0', '2.2.1', $true))
    $src = [IO.File]::ReadAllText("$repo\app\src\Core.cs") + [IO.File]::ReadAllText("$repo\app\src\Install.cs")
    Assert-That 'обновление и удаление без скрытого PowerShell' ($src -notmatch 'EncodedCommand')
} finally {
    if ($proc -and -not $proc.HasExited) { $proc.Kill(); [void]$proc.WaitForExit(5000) }
    if ((Split-Path $tmp -Leaf) -match '^NolagiClient-[a-f0-9-]{36}$') { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
}
Write-Host ("Итого: PASS {0}, FAIL {1}" -f $script:Pass, $script:Fail)
if ($script:Fail) { exit 1 }
