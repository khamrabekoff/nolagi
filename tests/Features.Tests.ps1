#Requires -Version 5.1
# 3.1: восстановление, доля обновлений, объявления, письмо автору, сравнение матчей. Сеть, реестр и установленную программу не трогает.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('NolagiFeatures-' + [guid]::NewGuid())
$script:Pass = 0; $script:Fail = 0
function Assert-That { param([string]$Name, [bool]$Condition, [string]$Info = '')
    if ($Condition) { $script:Pass++; Write-Host "PASS  $Name" -ForegroundColor Green } else { $script:Fail++; Write-Host "FAIL  $Name  $Info" -ForegroundColor Red } }
New-Item -ItemType Directory -Path "$tmp\app" -Force | Out-Null
try {
    foreach ($f in 'src', 'app.manifest', 'build.ps1', 'bridge.ps1', 'nolagi.ico') { Copy-Item -LiteralPath "$repo\app\$f" -Destination "$tmp\app" -Recurse }
    foreach ($d in 'data', 'engine') { Copy-Item -LiteralPath "$repo\$d" -Destination $tmp -Recurse }
    & "$tmp\app\build.ps1" -Dev | Out-Null
    [void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$tmp\app\obj-dev\nolagi-dev.exe"))

    # ---------- режим восстановления
    $open = $false; $stored = ''
    $seen = foreach ($i in 1..3) { $stored = [Pckit.Recovery]::Next($stored, '3.1.0', [ref]$open); $open }
    Assert-That 'окно восстановления — после двух неудачных запусков подряд' (($seen -join ',') -eq 'False,False,True') ($seen -join ',')
    [void][Pckit.Recovery]::Next('3.1.0|5', '3.1.1', [ref]$open); Assert-That 'новая версия начинает счёт заново' (-not $open)
    foreach ($bad in '', 'мусор', '3.1.0|x', '3.1.0|-7', '3.1.0|1|2') { [void][Pckit.Recovery]::Next($bad, '3.1.0', [ref]$open); Assert-That "испорченный счётчик «$bad» не мешает запуску" (-not $open) }

    # ---------- какое обновление предложить
    $rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider 2048; $rsa.PersistKeyInCsp = $false
    [Pckit.UpdateSignature]::PublicKey = $rsa.ToXmlString($false)
    function New-Release([string]$Version, [int]$Rollout = 0, [switch]$Unsigned) {
        $sha = 'a' * 64
        $sig = if ($Unsigned) { 'AAAA' } else { [Convert]::ToBase64String($rsa.SignData([Pckit.UpdateSignature]::Payload($Version, $sha), 'SHA256')) }
        @{ version = $Version; sha256 = $sha; sig = $sig; url = '/download/x.exe'; rollout = $Rollout }
    }
    function Get-Pick($Answer, [string]$Roll = 'r', [bool]$Tester = $false) {
        $r = [Pckit.Updater]::Pick([Pckit.J]::Parse(($Answer | ConvertTo-Json -Depth 5)), '3.1.0', $Roll, $Tester)
        if ($r) { $r['version'] } else { '' }
    }
    # то же правило, что записано для сервера: первые 4 байта SHA256(число|версия), остаток от 100
    function Get-Bucket([string]$Roll, [string]$Version) {
        $h = [Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes("$Roll|$Version"))
        [int](([uint32]$h[0] * 16777216 + [uint32]$h[1] * 65536 + [uint32]$h[2] * 256 + $h[3]) % 100)
    }
    $rolls = 1..600 | ForEach-Object { "roll-$_" }
    $wrong = @($rolls | Where-Object { [Pckit.Updater]::InRollout($_, '3.2.0', 25) -ne ((Get-Bucket $_ '3.2.0') -lt 25) })
    Assert-That 'доля считается по общему правилу' ($wrong.Count -eq 0) "$($wrong.Count)"
    $in5 = @($rolls | Where-Object { [Pckit.Updater]::InRollout($_, '3.2.0', 5) }); $in25 = @($rolls | Where-Object { [Pckit.Updater]::InRollout($_, '3.2.0', 25) })
    Assert-That 'попавшие в 5% остаются и в 25%' ($in5.Count -gt 5 -and @($in5 | Where-Object { $_ -notin $in25 }).Count -eq 0) "$($in5.Count) $($in25.Count)"
    Assert-That 'доля близка к заданной' ($in25.Count -gt 100 -and $in25.Count -lt 200) "$($in25.Count)"
    Assert-That 'у другой версии первыми будут другие люди' (@($in5 | Where-Object { [Pckit.Updater]::InRollout($_, '3.3.0', 5) }).Count -lt $in5.Count)
    $lucky = $in25[0]; $other = @($rolls | Where-Object { $_ -notin $in25 })[0]
    $answer = @{ latest = (New-Release '3.1.1'); staged = (New-Release '3.2.0' 25); test = (New-Release '3.3.0') }
    Assert-That 'попавший в долю получает новую версию' ((Get-Pick $answer $lucky) -eq '3.2.0')
    Assert-That 'не попавший получает версию для всех' ((Get-Pick $answer $other) -eq '3.1.1')
    Assert-That 'пробная — только тем, кто сам включил' ((Get-Pick $answer $other $true) -eq '3.3.0')
    $answer.Remove('staged'); Assert-That 'отозванная версия больше не предлагается' ((Get-Pick $answer $lucky) -eq '3.1.1')
    Assert-That 'без подписи не предлагаем даже испытателю' ((Get-Pick @{ latest = (New-Release '3.1.1'); test = (New-Release '9.0.0' -Unsigned) } 'r' $true) -eq '3.1.1')
    Assert-That 'версия не новее установленной' ((Get-Pick @{ latest = (New-Release '3.1.0') }) -eq '')
    $core = [IO.File]::ReadAllText("$repo\app\src\Core.cs")
    $sent = $core.Substring($core.IndexOf('public static class Telemetry'))
    Assert-That 'локальное число не уходит на сервер' ($sent -notmatch 'Cfg\.Roll|\{ "roll"' -and $sent -match 'api/v1/update\?v=" \+ Uri\.EscapeDataString\(App\.Version\)\)')

    # ---------- ссылки в объявлениях
    $good = 'https://nolagiapp.com/', 'https://github.com/khamrabekoff/nolagi/releases/tag/nolagi-3.1.0', 'https://github.com/khamrabekoff/nolagi'
    $evil = 'http://nolagiapp.com/', 'https://nolagiapp.com.evil.ru/', 'https://evil.ru/nolagiapp.com', 'https://nolagiapp.com@evil.ru/', 'https://github.com/khamrabekoff/nolagi-fake', 'https://github.com/other/nolagi', 'https://nolagiapp.com:8443/', 'ms-settings:display', 'javascript:alert(1)', 'https://github.com/khamrabekoff/nolagi/../../other/x'
    Assert-That 'свои ссылки открываются' (@($good | Where-Object { -not [Pckit.Links]::Trusted($_) }).Count -eq 0)
    Assert-That 'чужие и похожие — нет' (@($evil | Where-Object { [Pckit.Links]::Trusted($_) }).Count -eq 0) (@($evil | Where-Object { [Pckit.Links]::Trusted($_) }) -join ' ')
    $text = 'Вышла версия: https://nolagiapp.com/. Не ходите на https://evil.ru/x <b>жирный</b>'
    $parts = [Pckit.Links]::Split($text)
    Assert-That 'объявление показано целиком, ссылка одна' ((($parts | ForEach-Object Key) -join '') -eq $text -and @($parts | Where-Object Value).Count -eq 1 -and @($parts | Where-Object Value)[0].Key -eq 'https://nolagiapp.com/')

    # ---------- письмо автору
    $report = [Pckit.J]::Parse('{"hw":{"cpu":"Ryzen"},"hints":["Запущены: MSIAfterburner","Мало места"],"events":[{"key":"crash","count":2,"apps":["secretgame.exe ×2"],"msg":"Сбой SecretGame.exe в модуле"}],"system":{"startupOn":3,"startup":["Моя Программа"],"topMemory":["chrome 900 МБ","tool 12 МБ"],"known":["MSIAfterburner"],"ramFreeGb":5},"health":[{"title":"Запущен chrome","detail":"MSIAfterburner рисует поверх игры"}]}')
    $d = New-Object Pckit.ReportDraft; $d.Text = 'Дёргается'; $d.Nick = 'Игрок'; $d.Report = $report
    $full = $d.Preview()
    Assert-That 'видно всё, что уйдёт' ($full -match 'Дёргается' -and $full -match 'Игрок' -and $full -match 'chrome 900 МБ' -and $full -match 'secretgame' -and $full -match $d.ClientId)
    $d.Programs = $false; $clean = $d.Preview()
    Assert-That 'названия программ убраны отовсюду' ($clean -notmatch 'chrome|secretgame|Afterburner|Моя Программа|tool ') $clean
    Assert-That 'полезное осталось' ($clean -match 'Ryzen' -and $clean -match 'startupOn: 3' -and $clean -match 'Мало места')
    Assert-That 'исходный отчёт не испорчен' ([Pckit.J]::A($report, 'events')[0].ContainsKey('apps'))
    $d.WithNick = $false; $d.WithText = $false
    Assert-That 'ник и сообщение убраны' ($d.Preview() -notmatch 'Игрок|Дёргается' -and $null -eq $d.TextBody())
    $d.WithNick = $true; $d.WithText = $true
    $e = New-Object Pckit.ReportDraft
    Assert-That 'номер разовый' ($d.ClientId -ne $e.ClientId -and $d.ClientId -match '^[0-9a-f]{32}$' -and $d.DiagRequest -match '^[0-9a-f]{32}$')
    $cfgText = [IO.File]::ReadAllText("$repo\app\src\Report.cs"); Assert-That 'постоянный номер в письме не участвует' ($cfgText -notmatch 'cfg\.Id|Cfg\.Id')

    # сервер принял отчёт и пропал: повтор досылает только письмо, номера те же
    $script:calls = @(); $script:down = $true
    $post = [Func[string, Collections.Generic.Dictionary[string, object], Collections.Generic.Dictionary[string, object]]] {
        param($path, $body) $script:calls += , @($path, $body['request_id'], $body['diag_id'])
        if ($path -like '*feedback' -and $script:down) { throw 'нет связи' }
        [Pckit.J]::Parse('{"id":77}') }
    try { $d.Send($post) } catch { }
    $file = "$tmp\outbox.json"
    Assert-That 'несостоявшаяся отправка сохранена' ([Pckit.Outbox]::Save($file, $d) -and -not (Test-Path "$file.tmp"))
    $saved = [IO.File]::ReadAllText($file); Assert-That 'в файле только то, что человек разрешил' ($saved -notmatch 'chrome|topMemory')
    $back = [Pckit.Outbox]::Read($file); $script:down = $false; $back.Send($post)
    $ids = @($script:calls | ForEach-Object { $_[0] + ' ' + $_[1] })
    Assert-That 'повтор не дублирует отчёт и письмо' ($ids.Count -eq 3 -and @($ids | Where-Object { $_ -like '*diag*' }).Count -eq 1 -and $ids[1] -eq $ids[2]) ($ids -join '; ')
    Assert-That 'письмо ссылается на отчёт' ($script:calls[2][2] -eq 77 -and $back.Ticket -eq 77)
    [IO.File]::WriteAllText($file, '{испорчен'); Assert-That 'испорченный файл не мешает программе' ($null -eq [Pckit.Outbox]::Read($file))
    [Pckit.Outbox]::Clear($file); Assert-That 'отправленное удалено с ПК' (-not (Test-Path $file))

    # ---------- проблема → изменение → проверка
    $day = [DateTime]'2026-12-20'
    function New-Match([int]$Day, [int]$Freezes, [double]$Low = 150, [double]$Minutes = 30, [string]$Game = 'Counter-Strike 2') {
        $m = New-Object Pckit.MatchReport; $m.Game = $Game; $m.At = $script:day.AddDays($Day); $m.Freezes = $Freezes; $m.Low1 = $Low; $m.Seconds = $Minutes * 60; $m }
    function Get-Loop($Matches) { [Pckit.MatchLoop]::Evaluate([Pckit.MatchReport[]]@($Matches), 'Counter-Strike 2', $script:day) }
    $was = (New-Match -3 9), (New-Match -2 12), (New-Match -1 10)
    Assert-That 'двух матчей мало' ((Get-Loop ($was + (New-Match 1 0) + (New-Match 2 0))).State -eq 'Waiting')
    Assert-That 'фризов стало меньше' ((Get-Loop ($was + (New-Match 1 2) + (New-Match 2 3) + (New-Match 3 1))).State -eq 'Better')
    Assert-That 'фризов стало больше' ((Get-Loop ($was + (New-Match 1 25) + (New-Match 2 30) + (New-Match 3 22))).State -eq 'Worse')
    Assert-That 'разница в пределах разброса — непонятно' ((Get-Loop ($was + (New-Match 1 9) + (New-Match 2 11) + (New-Match 3 8))).State -eq 'Unclear')
    Assert-That 'фризов меньше, но 1% low упал — непонятно' ((Get-Loop ($was + (New-Match 1 2 110) + (New-Match 2 3 110) + (New-Match 3 1 110))).State -eq 'Unclear')
    Assert-That 'один удачный матч ничего не решает' ((Get-Loop ($was + (New-Match 1 0) + (New-Match 2 10) + (New-Match 3 11))).State -eq 'Unclear')
    Assert-That 'не с чем сравнить' ((Get-Loop ((New-Match -1 10), (New-Match 1 0), (New-Match 2 0), (New-Match 3 0))).State -eq 'NoBefore')
    Assert-That 'короткие запуски и другие игры не считаются' ((Get-Loop ($was + (New-Match 1 0 150 2) + (New-Match 2 0 150 30 'Dota 2') + (New-Match 3 0))).Played -eq 1)
    foreach ($p in @(@('Проверка остановлена', 'timeout'), @('антивирус заблокировал PowerShell', 'powershell'), @('C:\Users\Имя\x', 'other'))) {
        Assert-That "причина сбоя без личных данных: $($p[1])" ([Pckit.Telemetry]::ScanReason($p[0]) -eq $p[1]) }
}
finally { if ((Split-Path $tmp -Leaf) -like 'NolagiFeatures-*') { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue } }
Write-Host ''; Write-Host "Итого: PASS $script:Pass, FAIL $script:Fail"
if ($script:Fail) { exit 1 }
