// Nolagi.exe - FPS в любой игре: оверлей поверх игры и запись замера (средний FPS, 1% и 0.1% low).
// Горячие клавиши: Ctrl+F12 — оверлей, Ctrl+F11 — начать/остановить запись.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Pckit
{
    /// Маленькое окно поверх игры: прозрачное для мыши, не забирает фокус, не видно в панели задач.
    public class OverlayWindow : Window
    {
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
        static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        readonly TextBlock fps, sub, hw, rec;
        int corner;

        public OverlayWindow(int corner)
        {
            this.corner = corner;
            WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
            Topmost = true; ShowInTaskbar = false; ShowActivated = false; Focusable = false;
            SizeToContent = SizeToContent.WidthAndHeight; ResizeMode = ResizeMode.NoResize;
            var sp = new StackPanel();
            var top = new StackPanel { Orientation = Orientation.Horizontal };
            fps = new TextBlock { Text = "—", FontSize = 26, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
            top.Children.Add(fps);
            top.Children.Add(new TextBlock { Text = " FPS", FontSize = 13, Foreground = new SolidColorBrush(Color.FromRgb(0xB8, 0xC2, 0xCC)), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4) });
            sp.Children.Add(top);
            var mut = new SolidColorBrush(Color.FromRgb(0xD5, 0xDD, 0xE5));
            sub = new TextBlock { FontSize = 12, Foreground = mut };
            hw = new TextBlock { FontSize = 12, Foreground = mut };
            rec = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)), Visibility = Visibility.Collapsed };
            sp.Children.Add(sub); sp.Children.Add(hw); sp.Children.Add(rec);
            Content = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xB4, 0x10, 0x14, 0x1A)), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 6, 14, 8), Child = sp, IsHitTestVisible = false
            };
            SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                // WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_LAYERED: клики проходят в игру
                SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x20 | 0x80 | 0x08000000 | 0x80000);
            };
            SizeChanged += (s, e) => Place();
        }

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);

        IntPtr gameWindow = IntPtr.Zero, placedOn = IntPtr.Zero;

        public void SetCorner(int c) { corner = c; Place(); }

        /// Угол того монитора, где игра (по всему экрану: игра на весь экран, панель задач не учитываем). Всё в пикселях.
        void Place()
        {
            var me = new WindowInteropHelper(this).Handle;
            if (me == IntPtr.Zero) return;
            var mon = MonitorFromWindow(gameWindow != IntPtr.Zero ? gameWindow : me, 1);   // MONITOR_DEFAULTTOPRIMARY
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
            RECT own;
            if (!GetMonitorInfo(mon, ref mi) || !GetWindowRect(me, out own)) return;
            int w = own.R - own.L, h = own.B - own.T, m = 16;
            int x = (corner == 1 || corner == 3) ? mi.rcMonitor.R - w - m : mi.rcMonitor.L + m;
            int y = corner >= 2 ? mi.rcMonitor.B - h - m : mi.rcMonitor.T + m;
            SetWindowPos(me, HWND_TOPMOST, x, y, 0, 0, 0x0001 | 0x0010);   // NOSIZE|NOACTIVATE
            placedOn = mon;
        }

        public void Update(LiveFps f, MonSample g, double cpu, bool recording, TimeSpan recFor, IntPtr game)
        {
            if (game != gameWindow)
            {
                gameWindow = game;
                if (MonitorFromWindow(game, 1) != placedOn) Place();
            }
            fps.Text = f.Fps > 0 ? f.Fps.ToString("0", CultureInfo.InvariantCulture) : "—";
            double ratio = f.Fps > 0 ? f.Low1 / f.Fps : 1;
            fps.Foreground = f.Fps <= 0 ? Brushes.White : ratio < 0.4 ? new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x80)) : ratio < 0.6 ? new SolidColorBrush(Color.FromRgb(0xFF, 0xD1, 0x66)) : new SolidColorBrush(Color.FromRgb(0x7C, 0xF0, 0x9A));
            sub.Text = f.Fps > 0 ? "1% low " + f.Low1.ToString("0", CultureInfo.InvariantCulture) + " · " + f.FrameMs.ToString("0.0", CultureInfo.InvariantCulture) + " мс"
                                 : (f.Game.Length > 0 ? f.Game + ": нет кадров" : "ожидание игры");
            var parts = new List<string>();
            if (g != null && g.Nvidia)
            {
                string gp = "GPU";
                if (g.GpuTemp >= 0) gp += " " + g.GpuTemp.ToString("0") + "°C";
                if (g.GpuLoad >= 0) gp += " " + g.GpuLoad.ToString("0") + "%";
                parts.Add(gp);
            }
            if (cpu >= 0) parts.Add("CPU " + cpu.ToString("0") + "%");
            hw.Text = string.Join("   ", parts);
            hw.Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            rec.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
            if (recording) rec.Text = "● Запись " + ((int)recFor.TotalMinutes).ToString("00") + ":" + recFor.Seconds.ToString("00") + "   Ctrl+F11 — стоп";
            var hnd = new WindowInteropHelper(this).Handle;
            if (hnd != IntPtr.Zero) SetWindowPos(hnd, HWND_TOPMOST, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);   // NOSIZE|NOMOVE|NOACTIVATE: остаться поверх игры
        }

        public void Flash(string text, bool ok)
        {
            fps.Text = ok ? "✓" : "✕";
            fps.Foreground = ok ? new SolidColorBrush(Color.FromRgb(0x7C, 0xF0, 0x9A)) : new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x80));
            sub.Text = text; hw.Visibility = Visibility.Collapsed; rec.Visibility = Visibility.Collapsed;
        }
    }

    public partial class MainWindow
    {
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        const int HkOverlay = 0x4E01, HkRecord = 0x4E02;
        FrameTracker tracker;
        OverlayWindow fpsOverlay;
        DispatcherTimer anyTimer;
        FpsRun anyLast, anyPrev;
        string[] recordingSettings;
        string sceneLabel = "", recordingScene = "";
        readonly List<LoadSample> loadSamples = new List<LoadSample>();
        bool historyUnavailable;
        string anyError;
        TextBlock anyLiveText;
        Button anyRecBtn;
        DateTime flashUntil = DateTime.MinValue;
        long cpuIdle, cpuTotal;
        int gpuTick;
        MonSample gpuLast;

        static string RunsPath { get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), App.DataName, "fps-runs.json"); } }

        bool hotkeysOn;
        string hotkeyProblem;   // какие сочетания заняты другой программой

        /// Горячие клавиши занимаются только пока работает замер (оверлей или запись), чтобы не отнимать Ctrl+F11/F12 у других программ.
        void RegisterFpsHotkeys()
        {
            if (hotkeysOn) return;
            hotkeysOn = true;
            var h = new WindowInteropHelper(this).Handle;
            var busy = new List<string>();
            if (!RegisterHotKey(h, HkOverlay, 0x0002 | 0x4000, 0x7B)) busy.Add("Ctrl+F12");   // без автоповтора
            if (!RegisterHotKey(h, HkRecord, 0x0002 | 0x4000, 0x7A)) busy.Add("Ctrl+F11");
            hotkeyProblem = busy.Count == 0 ? null
                : string.Join(" и ", busy) + (busy.Count > 1 ? " заняты" : " занята") + " другой программой (OBS, Afterburner, Discord и т.п.) — в игре не сработает. Пользуйтесь кнопками здесь или освободите сочетание в той программе.";
        }

        void UnregisterFpsHotkeys()
        {
            if (!hotkeysOn) return;
            hotkeysOn = false;
            hotkeyProblem = null;
            try
            {
                var h = new WindowInteropHelper(this).Handle;
                UnregisterHotKey(h, HkOverlay); UnregisterHotKey(h, HkRecord);
            }
            catch { }
        }

        /// Вызывается после построения окна: обработчик горячих клавиш и оверлей, если он был включён.
        void InitFpsAny()
        {
            try
            {
                var h = new WindowInteropHelper(this).Handle;
                HwndSource.FromHwnd(h).AddHook((IntPtr hw, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
                {
                    if (msg == 0x0312)   // WM_HOTKEY
                    {
                        if (wp.ToInt32() == HkOverlay) { SetOverlay(!cfg.OverlayOn); handled = true; }
                        else if (wp.ToInt32() == HkRecord) { ToggleRecording(); handled = true; }
                    }
                    return IntPtr.Zero;
                });
            }
            catch { }
            if (cfg.OverlayOn) SetOverlay(true);
        }

        bool EnsureTracker()
        {
            if (tracker != null && tracker.Running) return true;
            tracker = new FrameTracker();
            if (!tracker.Start())
            {
                anyError = "Не удалось начать замер FPS: " + tracker.LastError;
                tracker = null;
                return false;
            }
            if (anyTimer == null)
            {
                anyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                anyTimer.Tick += (s, e) => AnyTick();
            }
            anyTimer.Start();
            RegisterFpsHotkeys();
            return true;
        }

        void ReleaseTrackerIfIdle()
        {
            if (tracker == null || cfg.OverlayOn || tracker.Recording) return;
            if (anyTimer != null) anyTimer.Stop();
            UnregisterFpsHotkeys();
            var t = tracker; tracker = null;
            // у каждой сессии своё имя, поэтому фоновое закрытие не заденет новую
            System.Threading.Tasks.Task.Run(() => t.Dispose());
        }

        void SetOverlay(bool on)
        {
            cfg.OverlayOn = on; cfg.Save();
            if (on)
            {
                if (!EnsureTracker()) { cfg.OverlayOn = false; cfg.Save(); if (FpsPageOpen) RenderFpsIdle(); return; }
                if (fpsOverlay == null) { fpsOverlay = new OverlayWindow(cfg.OverlayCorner); fpsOverlay.Show(); }
            }
            else
            {
                if (fpsOverlay != null) { fpsOverlay.Close(); fpsOverlay = null; }
                ReleaseTrackerIfIdle();
            }
            if (FpsPageOpen) RenderFpsIdle();
        }

        void ToggleRecording()
        {
            if (tracker != null && tracker.Recording)
            {
                var run = tracker.EndRecording();
                ReleaseTrackerIfIdle();
                if (run == null || run.Frames < 30)
                {
                    anyError = "Кадров почти нет. Запись идёт по игре в активном окне: переключитесь в игру после старта записи. Проверьте, видит ли Nolagi игру в оверлее.";
                    if (fpsOverlay != null) { fpsOverlay.Flash("кадров нет — замер не сохранён", false); flashUntil = DateTime.Now.AddSeconds(4); }
                }
                else
                {
                    run.Scene = recordingScene;
                    run.Settings = recordingSettings;
                    run.LoadSummary = LoadSample.Describe(run, loadSamples);
                    anyLast = run;
                    var runs = LoadRuns();
                    anyPrev = RunHistory.Reference(run, runs);
                    runs.Insert(0, run);
                    bool saved = SaveRuns(runs);
                    if (fpsOverlay != null)
                    {
                        fpsOverlay.Flash(saved ? "Замер сохранён: " + Math.Round(run.Avg) + " FPS, 1% low " + Math.Round(run.Low1) : "Не удалось сохранить замер", saved);
                        flashUntil = DateTime.Now.AddSeconds(5);
                    }
                }
            }
            else
            {
                if (!EnsureTracker()) { if (FpsPageOpen) RenderFpsIdle(); return; }
                recordingScene = sceneLabel.Trim();
                recordingSettings = items.Count == 0 ? null : items.Where(i => i.Applied).Select(i => i.Id).ToArray();
                loadSamples.Clear();
                cpuTotal = 0;
                CpuLoad();
                tracker.BeginRecording();
            }
            if (FpsPageOpen) RenderFpsIdle();
        }

        double CpuLoad()
        {
            long idle, kern, user;
            if (!GetSystemTimes(out idle, out kern, out user)) return -1;
            long total = kern + user;   // kernel включает idle
            double res = -1;
            if (cpuTotal > 0 && total > cpuTotal) res = Math.Max(0, Math.Min(100, 100.0 * (1 - (double)(idle - cpuIdle) / (total - cpuTotal))));
            cpuIdle = idle; cpuTotal = total;
            return res;
        }

        double cpuLast = -1;

        void AnyTick()
        {
            if (tracker == null) return;
            tracker.FollowForeground();
            var live = tracker.Live();
            if (++gpuTick % 2 == 0 || gpuTick == 1)
            {
                var g = new MonSample();
                gpuLast = Nvml.Read(g) ? g : null;
                cpuLast = CpuLoad();
                if (tracker.Recording && loadSamples.Count < 14400)
                    loadSamples.Add(new LoadSample { Tick = System.Diagnostics.Stopwatch.GetTimestamp(), Cpu = cpuLast,
                        Gpu = gpuLast == null ? -1 : gpuLast.GpuLoad, Temperature = gpuLast == null ? -1 : gpuLast.GpuTemp,
                        AvailableGb = LiveMonitor.AvailableGb() });
            }
            if (fpsOverlay != null && DateTime.Now > flashUntil) fpsOverlay.Update(live, gpuLast, cpuLast, tracker.Recording, tracker.RecordedFor, tracker.TargetWindow);
            if (anyLiveText != null && FpsPageOpen)
            {
                string t = live.Fps > 0 ? "Сейчас: " + live.Game + " — " + live.Fps + " FPS, 1% low " + live.Low1 : "Сейчас: игра не найдена — переключитесь в окно игры.";
                if (tracker.Recording) t = "● Идёт запись " + ((int)tracker.RecordedFor.TotalMinutes).ToString("00") + ":" + tracker.RecordedFor.Seconds.ToString("00") + ".  " + t;
                anyLiveText.Text = t;
            }
        }

        void StopFpsAny()
        {
            UnregisterFpsHotkeys();
            if (fpsOverlay != null) { fpsOverlay.Close(); fpsOverlay = null; }
            if (anyTimer != null) anyTimer.Stop();
            if (tracker != null) { tracker.Dispose(); tracker = null; }   // синхронно: ETW-сессия не должна остаться после выхода
        }

        // ---------------------------------------------------------------- история замеров

        List<FpsRun> LoadRuns()
        {
            try { var list = RunHistory.Read(RunsPath); historyUnavailable = false; return list; }
            catch { historyUnavailable = true; return new List<FpsRun>(); }
        }

        bool SaveRuns(List<FpsRun> list)
        {
            if (historyUnavailable) return false;
            try { RunHistory.Save(RunsPath, list); return true; }
            catch { anyError = "Не удалось записать историю замеров. Проверьте свободное место и доступ к папке Nolagi."; return false; }
        }

        void PinRun(FpsRun run)
        {
            var list = LoadRuns();
            var match = list.FirstOrDefault(r => r.At == run.At && r.Game == run.Game && r.Source == run.Source);
            if (match == null) anyError = "Замер не найден в истории.";
            else
            {
                bool pin = !match.Baseline;
                foreach (var r in list.Where(r => RunHistory.SameScene(r, match)))
                    r.Baseline = pin && r == match;
                if (SaveRuns(list) && anyLast != null)
                {
                    var saved = list.FirstOrDefault(r => r.At == anyLast.At && r.Game == anyLast.Game);
                    if (saved != null) anyLast.Baseline = saved.Baseline;
                    anyPrev = RunHistory.Reference(anyLast, list);
                }
            }
            RenderFpsIdle();
        }

        // ---------------------------------------------------------------- карточки на вкладке «Замер FPS»

        static readonly string[] CornerNames = { "слева сверху", "справа сверху", "слева снизу", "справа снизу" };

        Border AnyGameCard()
        {
            var c = new StackPanel();
            c.Children.Add(T("Замер в игре", 16, "Txt", FontWeights.SemiBold));
            var intro = T("Nolagi измеряет интервалы между событиями игры в Windows. Они могут отличаться от того, что показывает монитор. Замеры хранятся только на этом ПК.", 13.5, "Mut");
            intro.Margin = new Thickness(0, 4, 0, 12);
            c.Children.Add(intro);
            if (hotkeyProblem != null)
            {
                var hk = Note(hotkeyProblem, "Warn", "WarnSoft");
                c.Children.Add(hk);
            }

            // оверлей
            var ov = new CheckBox { Style = St("Chk"), IsChecked = cfg.OverlayOn };
            ov.Content = new TextBlock { Text = "Показывать FPS поверх игры   (Ctrl+F12)", Margin = new Thickness(8, 0, 0, 0) };
            ov.Click += (s, e) => SetOverlay(ov.IsChecked == true);
            c.Children.Add(ov);
            var cornerRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(30, 4, 0, 0) };
            var cornerBtn = Btn("Угол: " + CornerNames[cfg.OverlayCorner], "Link");
            cornerBtn.Click += (s, e) =>
            {
                cfg.OverlayCorner = (cfg.OverlayCorner + 1) % 4; cfg.Save();
                cornerBtn.Content = "Угол: " + CornerNames[cfg.OverlayCorner];
                if (fpsOverlay != null) fpsOverlay.SetCorner(cfg.OverlayCorner);
            };
            cornerRow.Children.Add(cornerBtn);
            c.Children.Add(cornerRow);

            // запись
            bool recOn = tracker != null && tracker.Recording;
            var recHead = T("Как сравнить плавность", 14, "Txt", FontWeights.SemiBold);
            recHead.Margin = new Thickness(0, 16, 0, 2);
            c.Children.Add(recHead);
            c.Children.Add(T("Нажмите «Начать запись», переключитесь в игру и играйте 1–3 минуты в одном и том же месте. Остановить — Ctrl+F11 прямо в игре. Закрепите замер, измените одну настройку и повторите маршрут. Чем выше 1% low, тем короче задержки среди самых медленных кадров.", 13.5, "Mut"));
            var hkNote = T("Ctrl+F11 и Ctrl+F12 работают, пока включён оверлей или идёт запись — в остальное время Nolagi их не занимает. Если оверлей включён, Ctrl+F11 в игре и начинает, и останавливает запись.", 12, "Mut");
            hkNote.Margin = new Thickness(0, 6, 0, 0);
            c.Children.Add(hkNote);
            c.Children.Add(T("Сцена или маршрут (необязательно). Для сравнения используйте одинаковое название.", 12.5, "Mut"));
            var scene = new TextBox { Style = St("Search"), MaxLength = 48, Text = sceneLabel, IsEnabled = !recOn,
                Width = 300, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 5, 0, 0) };
            scene.TextChanged += (sender, args) => sceneLabel = scene.Text;
            c.Children.Add(scene);
            anyRecBtn = Btn(recOn ? "Остановить запись" : "Начать запись   (Ctrl+F11)", recOn ? "Danger" : "Primary");
            anyRecBtn.HorizontalAlignment = HorizontalAlignment.Left;
            anyRecBtn.Margin = new Thickness(0, 10, 0, 0);
            anyRecBtn.Click += (s, e) => ToggleRecording();
            c.Children.Add(anyRecBtn);
            anyLiveText = T(tracker == null ? "" : "…", 13, "Acc");
            anyLiveText.Margin = new Thickness(0, 8, 0, 0);
            c.Children.Add(anyLiveText);
            var note = T("Оверлей виден в режиме «Окно без рамки» / «Полноэкранный в окне». В эксклюзивном полноэкранном режиме Windows его прячет, запись зависит от поддержки игры.", 12, "Mut");
            note.Margin = new Thickness(0, 10, 0, 0);
            c.Children.Add(note);
            var card = Card(c);
            card.Margin = new Thickness(0, 0, 0, 12);
            return card;
        }

        Border AnyResultCard(FpsRun run, FpsRun prev)
        {
            var c = new StackPanel();
            c.Children.Add(T("Результат · " + run.Game + " · " + run.At.ToString("dd.MM HH:mm") + " · " + FormatSec(run.Seconds), 13, "Mut"));
            var nums = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            nums.Children.Add(Metric("Средний FPS", run.Avg, prev == null ? (double?)null : prev.Avg));
            nums.Children.Add(Metric("1% low", run.Low1, prev == null ? (double?)null : prev.Low1));
            if (run.Frames >= 1000) nums.Children.Add(Metric("0.1% low", run.Low01, prev == null || prev.Low01 <= 0 ? (double?)null : prev.Low01));
            c.Children.Add(nums);
            if (run.PerSecond.Length >= 3) c.Children.Add(FpsChart(run.PerSecond));
            if (run.Source.Length > 0)
            {
                c.Children.Add(T(run.Source + "   ·   " + run.Frames + " кадров   ·   Интервалы от 50 мс: " + run.LongIntervals
                    + "   ·   Максимум " + run.MaxFrameMs.ToString("0.0") + " мс", 12.5, "Mut"));
            }
            if (prev != null)
            {
                c.Children.Add(T((prev.Baseline ? "Закреплённый замер" : "Предыдущий замер") + " · " + prev.At.ToString("dd.MM HH:mm")
                    + " · " + FormatSec(prev.Seconds) + " · " + Math.Round(prev.Avg) + " FPS · 1% low " + Math.Round(prev.Low1), 13, "Mut"));
                if (run.Settings != null && prev.Settings != null)
                {
                    var changes = run.Settings.Except(prev.Settings).Select(id => "+ " + SettingName(id))
                        .Concat(prev.Settings.Except(run.Settings).Select(id => "− " + SettingName(id))).ToList();
                    if (changes.Count > 0)
                    {
                        var diff = new Expander { Header = "Изменения по последней проверке Nolagi · " + changes.Count,
                            Content = T(string.Join("\n", changes), 13, "Mut"), Margin = new Thickness(0, 8, 0, 2) };
                        c.Children.Add(diff);
                    }
                }
            }
            if (!string.IsNullOrEmpty(run.LoadSummary))
            {
                var load = T(run.LoadSummary, 13, "Mut");
                load.Margin = new Thickness(0, 8, 0, 0);
                load.ToolTip = "Нагрузка всего ПК за время замера. Данные GPU доступны через NVIDIA NVML. Показатели сами по себе не устанавливают причину просадок.";
                c.Children.Add(load);
            }
            if (prev != null && (run.Low1 <= prev.Low1 * 0.95 || run.Avg <= prev.Avg * 0.97)
                && prev.Settings != null && run.Settings != null)
            {
                var added = run.Settings.Except(prev.Settings).ToList();
                var candidates = items.Where(i => added.Contains(i.Id) && i.Undoable && i.Applied).ToList();
                if (candidates.Count > 0)
                {
                    var review = Btn("Проверить для отката · " + candidates.Count, "Link");
                    review.HorizontalAlignment = HorizontalAlignment.Left;
                    review.Click += async (sender, args) =>
                    {
                        navSet.IsChecked = true;
                        curSection = UndoFilter;
                        search.Text = "";
                        ApplyFilter();
                        var chosen = ReviewChanges(candidates, true);
                        if (chosen != null) await RunWithOverlay("Откатываю настройки", "undo", chosen.Select(i => i.Id).ToList());
                    };
                    c.Children.Add(review);
                }
            }
            var summary = T(RunHistory.Summary(run, prev), 14, prev != null && run.Low1 <= prev.Low1 * 0.95 ? "Warn" : "Txt", FontWeights.SemiBold);
            summary.Margin = new Thickness(0, 10, 0, 4);
            c.Children.Add(summary);
            if (prev != null) c.Children.Add(T("Пороги сравнения ориентировочные. Сцена, прогрев и фоновые задачи тоже влияют на результат.", 12, "Mut"));
            if (RunHistory.Ready(run))
            {
                var pin = Btn(run.Baseline ? "Снять закрепление" : "Использовать как исходный замер", "Link");
                pin.HorizontalAlignment = HorizontalAlignment.Left;
                pin.Click += (sender, args) => PinRun(run);
                c.Children.Add(pin);
            }
            var card = Card(c);
            card.Margin = new Thickness(0, 0, 0, 12);
            return card;
        }

        string SettingName(string id)
        {
            var item = items.FirstOrDefault(i => i.Id == id);
            return item == null ? id : item.Title;
        }

        static string FormatSec(double s)
        {
            int t = (int)Math.Round(s);
            return t >= 60 ? (t / 60) + " мин " + (t % 60) + " с" : t + " с";
        }

        static FrameworkElement FpsChart(double[] per)
        {
            double max = Math.Max(30, per.Max()) * 1.1, h = 70;
            var canvas = new Canvas { Height = h, Margin = new Thickness(0, 12, 0, 0), ClipToBounds = true };
            var line = new Polyline { Stroke = Res("Acc"), StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
            var avgLine = new Line { Stroke = Res("Line"), StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 3 } };
            canvas.Children.Add(avgLine); canvas.Children.Add(line);
            double avg = per.Average();
            canvas.SizeChanged += (s, e) =>
            {
                double w = canvas.ActualWidth, step = per.Length > 1 ? w / (per.Length - 1) : w;
                var pts = new PointCollection();
                for (int i = 0; i < per.Length; i++) pts.Add(new Point(i * step, h - h * per[i] / max));
                line.Points = pts;
                avgLine.X1 = 0; avgLine.X2 = w; avgLine.Y1 = avgLine.Y2 = h - h * avg / max;
            };
            var g = new StackPanel();
            g.Children.Add(canvas);
            g.Children.Add(new TextBlock { Text = "FPS по секундам, пунктир — средний", FontSize = 11.5, Foreground = Res("Mut") });
            return g;
        }

        Border AnyHistoryCard(List<FpsRun> runs)
        {
            var c = new StackPanel();
            c.Children.Add(T("Прошлые замеры в играх", 15, "Txt", FontWeights.SemiBold));
            var g = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var w in new[] { 1.6, 1.2, 0.8, 0.8, 0.8, 1.1 }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
            Action<int, string[], string> addRow = (r, cells, color) =>
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (int i = 0; i < cells.Length; i++)
                {
                    var tb = new TextBlock { Text = cells[i], ToolTip = cells[i], FontSize = 13, Foreground = Res(color), Margin = new Thickness(0, 4, 8, 4), TextTrimming = TextTrimming.CharacterEllipsis };
                    Grid.SetRow(tb, r); Grid.SetColumn(tb, i);
                    g.Children.Add(tb);
                }
            };
            addRow(0, new[] { "Игра", "Когда", "Средний", "1% low", "Длина", "Сравнение" }, "Mut");
            int row = 1;
            foreach (var r in runs.Take(12).Concat(runs.Skip(12).Where(x => x.Baseline)))
            {
                addRow(row, new[] { r.Game + (r.Scene.Length > 0 ? " · " + r.Scene : ""), When(r.At.ToString("s", CultureInfo.InvariantCulture)), r.Avg.ToString("0"), r.Low1.ToString("0"), FormatSec(r.Seconds) }, "Txt");
                if (RunHistory.Ready(r))
                {
                    var pin = Btn(r.Baseline ? "Снять" : "Закрепить", "Link");
                    pin.ToolTip = r.Baseline ? "Снять закрепление" : "Сравнивать следующие замеры этой игры с выбранным";
                    pin.Click += (sender, args) => PinRun(r);
                    Grid.SetColumn(pin, 5); Grid.SetRow(pin, row); g.Children.Add(pin);
                }
                row++;
            }
            c.Children.Add(g);
            var card = Card(c);
            card.Margin = new Thickness(0, 12, 0, 0);
            return card;
        }

        /// Карточки «любой игры» в начало вкладки «Замер FPS».
        void AddAnyGameCards(StackPanel sp)
        {
            if (anyLast == null)
            {
                var runs = LoadRuns();
                anyLast = runs.FirstOrDefault();
                anyPrev = RunHistory.Reference(anyLast, runs.Skip(1));
            }
            if (historyUnavailable) sp.Children.Add(Note("История не читается. Файл сохранён без изменений, новые замеры пока не записываются.", "Warn", "WarnSoft"));
            if (anyError != null) { sp.Children.Add(Note(anyError, "Bad", "BadSoft")); anyError = null; }
            if (anyLast != null && (tracker == null || !tracker.Recording)) sp.Children.Add(AnyResultCard(anyLast, anyPrev));
            sp.Children.Add(AnyGameCard());
        }

        void AddAnyHistory(StackPanel sp)
        {
            var runs = LoadRuns();
            if (!historyUnavailable && (tracker == null || !tracker.Recording)) sp.Children.Add(OneSettingTrialCard(runs));
            if (runs.Count > 0)
            {
                sp.Children.Add(AnalysisCard(runs));
                sp.Children.Add(AnyHistoryCard(runs));
            }
        }
    }
}
