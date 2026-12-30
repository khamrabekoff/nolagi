#Requires -Version 5.1
# «Разбор матча» и «Сторож настроек» на подставных данных: игру не запускает, ничего не меняет.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('NolagiMatch-' + [guid]::NewGuid())
$script:Pass = 0; $script:Fail = 0
function Assert-That { param([string]$Name, [bool]$Condition, [string]$Info = '')
    if ($Condition) { $script:Pass++; Write-Host "PASS  $Name" -ForegroundColor Green } else { $script:Fail++; Write-Host "FAIL  $Name  $Info" -ForegroundColor Red } }
New-Item -ItemType Directory -Path "$tmp\app" -Force | Out-Null
try {
    foreach ($f in 'src', 'app.manifest', 'build.ps1', 'bridge.ps1', 'nolagi.ico') { Copy-Item -LiteralPath "$repo\app\$f" -Destination "$tmp\app" -Recurse }
    foreach ($d in 'data', 'engine') { Copy-Item -LiteralPath "$repo\$d" -Destination $tmp -Recurse }
    & "$tmp\app\build.ps1" -Dev | Out-Null
    $asm = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$tmp\app\obj-dev\nolagi-dev.exe"))

    # игра на C#: кадры и секундные отсчёты по сценарию (в PowerShell сто тысяч кадров считались бы минуту)
    $fake = @'
using System; using System.Collections.Generic; using System.Linq; using Pckit;
public class FakeGame {
    public const long F = 10000000;
    public double Seconds = 600, Ms = 5;
    public Dictionary<double, double> Hitch = new Dictionary<double, double>();
    public List<double[]> Away = new List<double[]>();
    public Action<int, MatchSample> Each;
    public void AddHitch(double at, double ms) { Hitch[at] = ms; }
    public void AddAway(double a, double b) { Away.Add(new[] { a, b }); }
    // программа name грузит процессор на cpu % (и диск на disk МБ/с) в секунды из списка
    public class Load { public string Name; public double Cpu, Disk; public HashSet<int> At; }
    public List<Load> Loads = new List<Load>();
    public void AddLoad(string name, double cpu, double disk, int[] at) { Loads.Add(new Load { Name = name, Cpu = cpu, Disk = disk, At = at == null ? null : new HashSet<int>(at) }); }
    public long Reasons = 0; public int[] ReasonsAt; public double Ram = 8; public int[] RamAt;
    public Func<int, double> Router = s => 1, Net = s => 20;
    public int[] RouterLost, NetLost; public bool RouterSilent, NetSilent;
    public MatchReport Run() {
        var t = new List<long>(); double now = 0;
        var left = Hitch.OrderBy(x => x.Key).ToList();
        while (now < Seconds) {
            t.Add((long)(now * F) + F);
            double step = Ms / 1000;
            if (left.Count > 0 && now >= left[0].Key) { step = left[0].Value / 1000; left.RemoveAt(0); }
            now += step;
            foreach (var a in Away) if (now > a[0] && now < a[1]) now = a[1];
        }
        var focus = new List<KeyValuePair<long, bool>> { new KeyValuePair<long, bool>(0, true) };
        foreach (var a in Away) { focus.Add(new KeyValuePair<long, bool>((long)(a[0] * F) + F, false)); focus.Add(new KeyValuePair<long, bool>((long)(a[1] * F) + F, true)); }
        var s = new List<MatchSample>();
        for (int i = 1; i < Seconds; i++) {
            var m = new MatchSample { Tick = (long)(i * F) + F, Cpu = 40, AvailGb = RamAt != null && RamAt.Contains(i) ? 0.3 : Ram, GpuReasons = ReasonsAt == null || ReasonsAt.Contains(i) ? Reasons : 0 };
            foreach (var l in Loads) if (l.At == null || l.At.Contains(i)) { if (l.Cpu > 0) m.CpuBy[l.Name] = l.Cpu; if (l.Disk > 0) m.DiskBy[l.Name] = l.Disk; }
            m.RouterMs = RouterSilent ? -1 : RouterLost != null && RouterLost.Contains(i) ? -1 : 1;
            m.NetMs = NetSilent ? double.NaN : NetLost != null && NetLost.Contains(i) ? -1 : 20 + i % 3;
            s.Add(m);
        }
        return MatchAnalyzer.Analyze("Игра", t.ToArray(), F, focus, s, 12);
    }
}
'@
    [IO.File]::WriteAllText("$tmp\fake.cs", $fake, (New-Object Text.UTF8Encoding($true)))
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:library "/out:$tmp\fake.dll" "/r:$tmp\app\obj-dev\nolagi-dev.exe" "$tmp\fake.cs"
    if ($LASTEXITCODE -ne 0) { throw 'fake.cs не собрался' }
    [AppDomain]::CurrentDomain.add_AssemblyResolve({ param($o, $e) if ($e.Name -like 'nolagi*') { $asm } })
    [void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$tmp\fake.dll"))
    function New-Game { New-Object FakeGame }

    # ---------- подсчёт
    $r = (New-Game).Run()
    Assert-That 'ровная игра: без фризов' ($r.Freezes -eq 0 -and [math]::Abs($r.Avg - 200) -lt 1 -and $r.Causes.Count -eq 0) "$($r.Freezes) $($r.Avg)"
    $g = New-Game; $g.Seconds = 60
    Assert-That 'минута игры: разбирать нечего' ($null -eq $g.Run())
    $g = New-Game; $g.Ms = 33.3; $g.AddHitch(200, 60)
    Assert-That '30 FPS: чуть долгий кадр не фриз' ($g.Run().Freezes -eq 0)
    $g = New-Game; 100, 100.4, 100.8, 300 | ForEach-Object { $g.AddHitch($_, 150) }
    $r = $g.Run()
    Assert-That 'рывки подряд — один фриз' ($r.Freezes -eq 2) "$($r.Freezes)"
    Assert-That 'самый долгий кадр' ([math]::Round($r.LongestMs) -eq 150) "$($r.LongestMs)"
    Assert-That 'отметка на своём месте' ([math]::Abs($r.Marks[1] - 300) -lt 1) "$($r.Marks -join ' ')"
    $g = New-Game; $g.AddHitch(5, 300); $g.AddHitch(200, 5000); $g.AddHitch(207, 200); $g.AddHitch(400, 120)
    Assert-That 'запуск и загрузка карты не считаются' ($g.Run().Freezes -eq 1)
    $g = New-Game; $g.AddAway(200, 260); $g.AddHitch(199.5, 100); $g.AddHitch(260.5, 100)
    $r = $g.Run()
    Assert-That 'свёрнутая игра не фриз и не портит FPS' ($r.Freezes -eq 0 -and [math]::Abs($r.Avg - 200) -lt 2 -and $r.Seconds -lt 545) "$($r.Freezes) $($r.Avg) $($r.Seconds)"

    # ---------- причины
    $g = New-Game; $at = 100, 200, 300, 400; $at | ForEach-Object { $g.AddHitch($_, 120) }
    $g.AddLoad('Chrome', 25, 0, ($at | ForEach-Object { $_ + 1 }))
    $r = $g.Run()
    Assert-That 'Chrome совпал со всеми фризами' ($r.Causes.Count -eq 1 -and $r.Causes[0].Text -like '*Chrome' -and $r.Causes[0].Count -eq 4 -and $r.Unexplained -eq 0 -and $r.Causes[0].Fix -eq 'gamemode') ($r.Causes | Out-String)
    $g = New-Game; $at | ForEach-Object { $g.AddHitch($_, 120) }; $g.AddLoad('Chrome', 25, 0, @(1..599 | Where-Object { $_ % 3 -eq 0 }))
    $r = $g.Run()
    Assert-That 'случайное совпадение причиной не называем' (@($r.Causes).Count -eq 0 -and $r.Unexplained -eq 4) ($r.Causes | Out-String)
    $g = New-Game; $at | ForEach-Object { $g.AddHitch($_, 120) }; $g.AddLoad('OBS', 25, 0, $null)
    $r = $g.Run()
    Assert-That 'нагрузка всю игру: отдельно, фризы остаются без причины' ($r.Causes.Count -eq 1 -and $r.Causes[0].Constant -and $r.Unexplained -eq 4)
    $g = New-Game; $g.AddHitch(100, 120); $g.AddLoad('Chrome', 25, 0, @(101))
    Assert-That 'одно совпадение — ещё не причина' ($g.Run().Causes.Count -eq 0)
    $g = New-Game; $at | ForEach-Object { $g.AddHitch($_, 120) }; $g.AddLoad('Защитник Windows', 0, 120, ($at | ForEach-Object { $_ + 1 }))
    $r = $g.Run()
    Assert-That 'Защитник: советуем не выключать' ($r.Causes[0].Text -like 'Диск*' -and $r.Causes[0].Advice -like '*Не выключайте*' -and $r.Causes[0].Fix -eq '')
    $g = New-Game; $at | ForEach-Object { $g.AddHitch($_, 120) }; $g.Reasons = 0x40; $g.ReasonsAt = @(100..102 + 200..202 + 300..302); $g.RamAt = @(400..402)
    $r = $g.Run()
    Assert-That 'перегрев видеокарты' ($r.Causes.Count -eq 1 -and $r.Causes[0].Key -eq 'heat' -and $r.Causes[0].Count -eq 3 -and $r.Unexplained -eq 1) ($r.Causes | Out-String)
    $g = New-Game; $at | ForEach-Object { $g.AddHitch($_, 120) }; $g.Reasons = 0x4; $g.ReasonsAt = $null
    Assert-That 'лимит питания — обычное дело, не причина' ($g.Run().Causes.Count -eq 0)

    # ---------- интернет
    Assert-That 'связь в порядке' ((New-Game).Run().NetState -eq 'ok')
    $g = New-Game; $g.RouterLost = @(1..599 | Where-Object { $_ % 30 -eq 0 }); $g.NetLost = $g.RouterLost
    Assert-That 'потери до роутера — дома' ($g.Run().NetState -eq 'home')
    $g = New-Game; $g.NetLost = @(1..599 | Where-Object { $_ % 30 -eq 0 })
    $r = $g.Run()
    Assert-That 'потери после роутера — у провайдера' ($r.NetState -eq 'provider' -and $r.NetText -like '*До роутера всё хорошо*') $r.NetText
    $g = New-Game; $g.RouterSilent = $true
    Assert-That 'молчащий роутер — не потери' ($g.Run().NetState -eq 'ok')
    $g = New-Game; $g.RouterSilent = $true; $g.NetSilent = $true
    Assert-That 'сеть не отвечает: так и говорим' ($g.Run().NetState -eq 'unknown')

    # ---------- хранение
    $g = New-Game; $at | ForEach-Object { $g.AddHitch($_, 120) }; $g.AddLoad('Chrome', 25, 0, ($at | ForEach-Object { $_ + 1 }))
    $r = $g.Run(); $file = "$tmp\m\matches.json"
    1..22 | ForEach-Object { [Pckit.MatchStore]::Add($file, $r) }
    $back = [Pckit.MatchStore]::Read($file)
    Assert-That 'храним 20 последних' ($back.Count -eq 20)
    Assert-That 'отчёт читается обратно' ($back[0].Freezes -eq 4 -and $back[0].Causes[0].Text -eq $r.Causes[0].Text -and $back[0].Fps.Length -eq $r.Fps.Length -and $back[0].Marks.Length -eq 4 -and $back[0].At.Date -eq (Get-Date).Date)
    Assert-That 'график не длиннее 240 точек' ($r.Fps.Length -le 240)
    [IO.File]::WriteAllText($file, '{broken')
    Assert-That 'испорченный файл не роняет' ([Pckit.MatchStore]::Read($file).Count -eq 0)

    # ---------- список процессов Windows
    $sw = [Diagnostics.Stopwatch]::StartNew(); $rows = [Pckit.ProcessTable]::Snapshot(); $ms = $sw.ElapsedMilliseconds
    $me = $rows | Where-Object Pid -eq $PID
    $x = 0; $until = (Get-Date).AddMilliseconds(600); while ((Get-Date) -lt $until) { $x++ }
    $me2 = [Pckit.ProcessTable]::Snapshot() | Where-Object Pid -eq $PID
    Assert-That 'свой процесс виден' ($me.Name -eq 'powershell.exe' -and $me.Session -eq (Get-Process -Id $PID).SessionId) $me.Name
    Assert-That 'время процессора растёт' (($me2.Cpu100ns - $me.Cpu100ns) -gt 1e6 -and ($me2.Cpu100ns - $me.Cpu100ns) -lt 5e7) "$($me2.Cpu100ns - $me.Cpu100ns)"
    Assert-That 'как в диспетчере задач' ([math]::Abs($me2.Cpu100ns / 1e7 - (Get-Process -Id $PID).TotalProcessorTime.TotalSeconds) -lt 1)
    Write-Host "      список из $($rows.Count) процессов за $ms мс"

    # ---------- сторож настроек
    $watched = New-Object 'System.Collections.Generic.List[string]'
    function Step-Guard { param($Rows) $l = New-Object 'System.Collections.Generic.List[Tuple[string,string,bool]]'; foreach ($q in $Rows) { $l.Add([Tuple]::Create([string]$q[0], [string]$q[1], [bool]$q[2])) }; return , @([Pckit.SettingsGuard]::Update($watched, $l)) }
    $d = Step-Guard @(@('a', 'applied', $true), @('b', 'partial', $true), @('c', 'applied', $false))
    Assert-That 'первый запуск: следим за включённым через Nolagi, тревоги нет' ($d.Count -eq 0 -and ($watched -join ',') -eq 'a') ($watched -join ',')
    $d = Step-Guard @(@('a', 'notApplied', $true), @('b', 'partial', $true), @('c', 'notApplied', $false))
    Assert-That 'сбилась только «a»' (($d -join ',') -eq 'a') ($d -join ',')
    $d = Step-Guard @(, @('a', 'applied', $true))
    Assert-That 'вернули — тревоги нет' ($d.Count -eq 0 -and $watched.Contains('a'))
    $d = Step-Guard @(, @('a', 'notApplied', $false))
    Assert-That 'откатили — больше не следим' ($d.Count -eq 0 -and $watched.Count -eq 0)
    $watched.Add('a')
    $d = Step-Guard @(, @('a', 'manual', $true))
    Assert-That '«меняет только человек» — не сбой' ($d.Count -eq 0)

    # ---------- проверка одной кнопкой
    $p = [Pckit.QuickTest]::Parse("[VProf] -- Performance report --`n[VProf] FPS: Avg=268.5, P1=148.2`n")
    Assert-That 'результат карты читается' ($p.Avg -eq 268.5 -and $p.Low1 -eq 148.2)
    Assert-That 'посторонние строки не результат' ($null -eq [Pckit.QuickTest]::Parse("fps_max 400`nAvg ping 20"))
    $log = "$tmp\console.log"; $pos = [long]0
    [IO.File]::WriteAllBytes($log, [byte[]](0xD0, 0xFF, 0xFE, 10) + [Text.Encoding]::ASCII.GetBytes("FPS: Avg=100.0, P1=5"))
    $one = [Pckit.QuickTest]::ReadNew($log, [ref]$pos)
    Assert-That 'недописанная строка ждёт' ($pos -eq 4 -and $null -eq [Pckit.QuickTest]::Parse($one)) "$pos"
    [IO.File]::AppendAllText($log, "0.0`n")
    Assert-That 'дописанная строка читается целиком' ([Pckit.QuickTest]::Parse([Pckit.QuickTest]::ReadNew($log, [ref]$pos)).Low1 -eq 50)
    Assert-That 'второй раз тот же результат не берём' ([Pckit.QuickTest]::ReadNew($log, [ref]$pos) -eq '')
    [IO.File]::WriteAllText($log, "a`n"); 
    Assert-That 'игра начала файл заново' ([Pckit.QuickTest]::ReadNew($log, [ref]$pos) -eq "a`n")
    Assert-That 'файла нет — не ошибка' ([Pckit.QuickTest]::ReadNew("$tmp\none.log", [ref]$pos) -eq '')
    function New-Runs { param($Pairs) $l = New-Object 'System.Collections.Generic.List[Pckit.BenchResult]'; foreach ($q in $Pairs) { $b = New-Object Pckit.BenchResult; $b.Avg = $q[0]; $b.Low1 = $q[1]; $l.Add($b) }; return , $l }
    $before = New-Runs @(@(150, 60), @(200, 100), @(204, 102))
    Assert-That 'первый прогон — прогрев, в сравнение не идёт' ([Pckit.QuickTest]::Compare($before, (New-Runs @(@(210, 105), @(201, 101), @(203, 101)))).State -eq 'same')
    Assert-That 'лучше' ([Pckit.QuickTest]::Compare($before, (New-Runs @(@(150, 60), @(220, 115), @(224, 117)))).State -eq 'better')
    Assert-That 'хуже' ([Pckit.QuickTest]::Compare($before, (New-Runs @(@(150, 60), @(180, 90), @(182, 88)))).State -eq 'worse')
    Assert-That 'разнобой требует переснять замер' ([Pckit.QuickTest]::Compare($before, (New-Runs @(@(150, 60), @(190, 90), @(240, 130)))).State -eq 'unstable')
    Assert-That 'рост среднего не скрывает падение 1% low' ([Pckit.QuickTest]::Compare((New-Runs @(@(150, 60), @(200, 100), @(202, 100))), (New-Runs @(@(150, 60), @(210, 70), @(212, 101)))).State -eq 'unstable')
    Assert-That 'падение 1% low на фоне пересечения серий' ([Pckit.QuickTest]::Compare($before, (New-Runs @(@(150, 60), @(220, 89), @(224, 100)))).State -ne 'better')
    Assert-That 'спорный результат' ([Pckit.QuickTest]::Compare($before, (New-Runs @(@(150, 60), @(220, 85), @(224, 86)))).State -eq 'mixed')
    $s = New-Object Pckit.QuickTestState; $s.Stage = 'before'; $s.At = Get-Date; $s.Before = $before; $s.SetBefore.Add('power.plan')
    $s.Save("$tmp\q.json"); $q = [Pckit.QuickTestState]::Load("$tmp\q.json")
    Assert-That 'проверка переживает перезагрузку' ($q.Stage -eq 'before' -and $q.Before.Count -eq 3 -and $q.Before[1].Avg -eq 200 -and $q.SetBefore[0] -eq 'power.plan' -and $q.At.Date -eq (Get-Date).Date)
    [IO.File]::WriteAllText("$tmp\q.json", '{"stage":"done","before":[],"after":[]}')
    Assert-That 'неполный файл — начинаем заново' ([Pckit.QuickTestState]::Load("$tmp\q.json").Stage -eq '')
}
finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
Write-Host "Итог: PASS $script:Pass, FAIL $script:Fail"
if ($script:Fail) { exit 1 }
exit 0
