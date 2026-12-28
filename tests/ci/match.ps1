#Requires -Version 5.1
# Сквозная проверка «Разбора матча» на одноразовой Windows (GitHub Actions): окно с настоящими кадрами DirectX вместо игры,
# рывки в известные моменты и программа, которая в эти моменты грузит процессор. Nolagi должен найти и рывки, и виновника.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Только для одноразовой Windows в GitHub Actions.' }
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$work = Join-Path $env:TEMP 'nolagi-match-test'; New-Item -ItemType Directory -Force $work | Out-Null
$script:Fail = 0
function Check { param([string]$Name, [bool]$Ok, [string]$Info = '') if ($Ok) { Write-Host "PASS  $Name" } else { $script:Fail++; Write-Host "FAIL  $Name  $Info" } }
$hitches = 40, 60, 80, 100, 120, 140

[IO.File]::WriteAllText("$work\game.cs", @'
using System; using System.Diagnostics; using System.Linq; using System.Runtime.InteropServices; using System.Windows.Forms;
static class Game {
    [StructLayout(LayoutKind.Sequential)] struct SC { public uint W, H, RN, RD, Fmt, Scan, Scale, SCount, SQual, Usage, Buffers; public IntPtr Wnd; public int Windowed; public uint Effect, Flags; }
    [DllImport("d3d11.dll")] static extern int D3D11CreateDeviceAndSwapChain(IntPtr ad, int type, IntPtr sw, uint flags, IntPtr lv, uint n, uint sdk, ref SC d, out IntPtr chain, out IntPtr dev, out int level, out IntPtr ctx);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int PresentFn(IntPtr self, uint sync, uint flags);
    [STAThread] static int Main(string[] a) {
        long start = long.Parse(a[0]); double end = double.Parse(a[1]); var hit = a[2].Split(',').Select(double.Parse).ToList();
        var f = new Form { Text = "game", Width = 640, Height = 480, TopMost = true, StartPosition = FormStartPosition.CenterScreen }; f.Show(); f.Activate();
        var d = new SC { W = 640, H = 480, RN = 60, RD = 1, Fmt = 28, SCount = 1, Usage = 0x20, Buffers = 2, Wnd = f.Handle, Windowed = 1 };
        IntPtr chain, dev, ctx; int lv;
        int hr = D3D11CreateDeviceAndSwapChain(IntPtr.Zero, 5, IntPtr.Zero, 0, IntPtr.Zero, 0, 7, ref d, out chain, out dev, out lv, out ctx);   // 5 — WARP, видеокарта не нужна
        if (hr != 0) return hr;
        var present = (PresentFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(chain), 8 * IntPtr.Size), typeof(PresentFn));
        var sw = Stopwatch.StartNew(); double next = 0;
        while (true) {
            double t = (DateTime.UtcNow.Ticks - start) / 1e7;
            if (t > end) return 0;
            if (hit.Count > 0 && t >= hit[0]) { hit.RemoveAt(0); System.Threading.Thread.Sleep(180); }
            present(chain, 0, 0); Application.DoEvents();
            next = Math.Max(next + 8, sw.Elapsed.TotalMilliseconds - 20);
            while (sw.Elapsed.TotalMilliseconds < next) System.Threading.Thread.Sleep(1);
        }
    }
}
'@)
[IO.File]::WriteAllText("$work\burner.cs", @'
using System; using System.Linq; using System.Threading;
static class Burner { static void Main(string[] a) {
    long start = long.Parse(a[0]); double end = double.Parse(a[1]); var hit = a[2].Split(',').Select(double.Parse).ToArray();
    ThreadStart w = () => { while (true) { double t = (DateTime.UtcNow.Ticks - start) / 1e7; if (t > end) return; if (!hit.Any(h => t > h - 0.4 && t < h + 1.6)) Thread.Sleep(20); } };
    var x = new Thread(w); x.Start(); w(); } }
'@)
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /target:winexe "/out:$work\cs2.exe" /r:System.Windows.Forms.dll /r:System.Drawing.dll "$work\game.cs"; if ($LASTEXITCODE) { throw 'game.cs' }
& $csc /nologo /target:winexe "/out:$work\burner.exe" "$work\burner.cs"; if ($LASTEXITCODE) { throw 'burner.cs' }

$data = Join-Path $env:LOCALAPPDATA 'Nolagi'; New-Item -ItemType Directory -Force $data | Out-Null
[IO.File]::WriteAllText("$data\client.json", '{"id":"ci-match-test-0001","nick":"","consent":false,"asked":true,"autoUpdate":false,"matchReport":true}')
$file = "$data\matches.json"
try {
    $app = Start-Process "$repo\dist\Nolagi.exe" '/portable', '/tray' -PassThru
    Start-Sleep 45   # первая проверка ПК
    Check 'Nolagi работает в трее' (-not $app.HasExited)
    $start = [DateTime]::UtcNow.Ticks; $list = $hitches -join ','
    $burn = Start-Process "$work\burner.exe" $start, 165, $list -PassThru
    $game = Start-Process "$work\cs2.exe" $start, 165, $list -PassThru; $null = $game.Handle
    Start-Sleep 90
    $cpu = $app.TotalProcessorTime.TotalSeconds; Start-Sleep 30; $app.Refresh(); $used = [math]::Round(($app.TotalProcessorTime.TotalSeconds - $cpu) / 30 * 100, 1)
    Write-Host "      Nolagi во время записи: $used% одного ядра"
    Check 'запись почти не нагружает процессор' ($used -lt 8) "$used%"
    [void]$game.WaitForExit(90000)
    Check 'проверочная игра рисовала кадры' ($game.ExitCode -eq 0) "код $($game.ExitCode)"
    for ($i = 0; $i -lt 30 -and -not (Test-Path $file); $i++) { Start-Sleep 1 }
    Check 'отчёт появился' (Test-Path $file)
    if (Test-Path $file) {
        $r = @((Get-Content $file -Raw -Encoding UTF8 | ConvertFrom-Json).matches)[0]
        Write-Host "      $($r.game): $($r.sec) с, $($r.avg) FPS, 1% low $($r.low1), фризов $($r.freezes) ($($r.marks -join ' ')), сеть: $($r.netState)"
        $r.causes | ForEach-Object { Write-Host "      $($_.count) · $($_.text)" }
        Check 'игра узнана' ($r.game -eq 'Counter-Strike 2')
        Check 'FPS похож на правду' ($r.avg -gt 40 -and $r.avg -lt 160) $r.avg
        Check 'рывки найдены' ($r.freezes -ge 5 -and $r.freezes -le 12) $r.freezes
        Check 'виновник назван' (@($r.causes | Where-Object { $_.text -like '*burner*' -and $_.count -ge 4 }).Count -eq 1)
    }
}
finally {
    Get-Process Nolagi, cs2, burner -ErrorAction SilentlyContinue | Stop-Process -Force
    if ($script:Fail -and (Test-Path "$data\nolagi.log")) { Get-Content "$data\nolagi.log" -Encoding UTF8 -Tail 30 | Write-Host }
}
if ($script:Fail) { Write-Host "Провалено: $script:Fail"; exit 1 }
Write-Host 'Разбор матча работает'
