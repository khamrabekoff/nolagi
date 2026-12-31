// This entry point is compiled only in a disposable copy by capture.py. Data is invented: nothing is read from this PC.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IO = System.IO;

namespace Pckit
{
    public partial class MainWindow
    {
        static string dest;
        static double zoom;
        static Dictionary<string, object> fixture;

        public static void Capture()
        {
            var args = Environment.GetCommandLineArgs();
            dest = args[1]; zoom = Double.Parse(args[5], System.Globalization.CultureInfo.InvariantCulture);
            IO.Directory.CreateDirectory(dest);
            fixture = J.Parse(IO.File.ReadAllText("fixture.json"));
            var a = new App { Resources = App.Theme(args[2] == "dark"), ShutdownMode = ShutdownMode.OnExplicitShutdown };
            a.DispatcherUnhandledException += (s,e) => {
                IO.File.WriteAllText(IO.Path.Combine(dest,"error.txt"),e.Exception.ToString());
                Environment.Exit(2);
            };
            var w = new MainWindow(false) { ShowInTaskbar = false, ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -18000, Top = -18000,
                Width = Int32.Parse(args[3]), Height = Int32.Parse(args[4]), WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize };
            w.cfg.ThemeMode = args[2];
            w.Loaded += async (s,e) => { await w.Screens(); a.Shutdown(); };
            a.Run(w);
        }

        /// Замена моста: ответы из fixture.json, движок не запускается.
        public static Task<Dictionary<string, object>> Fake(string cmd)
        {
            string key = cmd.Split(' ')[0];
            if (key == "pending-forever") return new TaskCompletionSource<Dictionary<string, object>>().Task;
            return Task.FromResult(J.O(fixture, key) ?? J.Parse("{}"));
        }

        static async Task Shot(FrameworkElement el, string name)
        {
            await Task.Delay(340);
            el.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)(el.ActualWidth*zoom), (int)(el.ActualHeight*zoom), 96*zoom, 96*zoom, PixelFormats.Pbgra32);
            bmp.Render(el);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using (var f = IO.File.Create(IO.Path.Combine(dest, name+".png"))) encoder.Save(f);
        }

        Task Snap(string name) { return Shot(root, name); }

        /// Снимает модальное окно и закрывает его.
        async Task SnapDialog(string name, Action open)
        {
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            t.Tick += async (s,e) => {
                t.Stop();
                var d = Application.Current.Windows.OfType<Window>().FirstOrDefault(x => x != this && x.IsVisible);
                if (d == null) return;
                var c = (FrameworkElement)d.Content; d.Content = null;
                d.Content = new Border { Background = Res("Bg"), Child = c };
                await Shot((FrameworkElement)d.Content, name); d.Close();
            };
            t.Start(); open();
            await Task.Delay(1100);
        }

        static IEnumerable<T0> Find<T0>(DependencyObject o) where T0 : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
            {
                var c = VisualTreeHelper.GetChild(o,i); var hit = c as T0;
                if (hit != null) yield return hit;
                foreach (var x in Find<T0>(c)) yield return x;
            }
        }

        /// Правила экрана, которые видно только в готовом дереве: одна главная кнопка и имя у каждого элемента.
        void Rules(string name)
        {
            var bad = new List<string>();
            int primary = Find<Button>(shell).Count(b => b.IsVisible && b.Style == St("Primary"));
            if (primary > 1) bad.Add("главных кнопок " + primary);
            foreach (var c in Find<Control>(shell).Where(x => x.IsVisible && (x is Button || x is CheckBox || x is RadioButton || x is TextBox)))
            {
                var cc = c as ContentControl;
                if (System.Windows.Automation.AutomationProperties.GetName(c).Length == 0 && !(cc != null && cc.Content is string)) bad.Add("нет имени: " + c.GetType().Name + " " + (cc == null ? "" : Convert.ToString(cc.Content)));
            }
            foreach (var t in Find<TextBlock>(shell).Where(x => x.IsVisible && x.FontSize < 13 && x.Text.Length > 1)) bad.Add("мелкий текст " + t.FontSize + ": " + t.Text);
            if (bad.Count > 0) IO.File.AppendAllText(IO.Path.Combine(dest, "rules.txt"), name + ": " + string.Join("; ", bad) + "\n");
        }

        async Task Open(RadioButton nav, string name) { if (nav.IsChecked == true) nav.IsChecked = false; nav.IsChecked = true; await Snap(name); Rules(name); }

        async Task Screens()
        {
            root.Background = Background;
            cfg.GameModeOn = cfg.MatchOn = false; cfg.Changes = J.A(fixture,"changes");
            hw = J.O(fixture,"hw");
            BuildItems(J.A(fixture,"actions"));
            myths = J.A(fixture,"myths");
            var first = FirstRun(); await Snap("01-welcome");
            Find<Button>(firstScreen).First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Snap("02-concern");
            Find<Button>(firstScreen).First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await first;
            cfg.Concern = "";
            ShowScan(); await Snap("03-scan"); scanTimer.Stop(); root.Children.Remove(scanScreen);
            undoCount = 1;
            BuildShell(); await Snap("10-home-checking");
            await Health(true); await ReadHistory(); healthAt = DateTime.Now;
            var bad = homeHealth; pendingOperation = null;
            ShowMyPc(); await Snap("11-home-problem");
            cfg.Useful = true; ShowMyPc(); await Snap("12-home-consent"); cfg.ConsentAsked = true;
            homeHealth = bad.Where(f => J.S(f,"severity") == "ok").ToList();
            ShowMyPc(); await Snap("13-home-settings");
            MarkReboot(); ShowMyPc(); await Snap("14-home-reboot"); cfg.RebootFor = 0;
            pendingOperation = J.O(fixture,"interrupted"); ShowMyPc(); await Snap("15-home-interrupted"); pendingOperation = null;
            healthError = "timeout"; homeHealth = null; ShowMyPc(); await Snap("16-home-check-failed"); healthError = null;
            homeHealth = bad.Where(f => J.S(f,"severity") == "ok").ToList();
            var noData = J.Parse("{\"severity\":\"error\",\"title\":\"Состояние дисков\"}");
            homeHealth = bad.Concat(new[] { noData }).ToList(); ShowMyPc(); await Snap("19-home-partial-advice");
            homeHealth = bad.Where(f => J.S(f,"severity") == "ok").Concat(new[] { noData }).ToList();
            var rec = items.Where(CanSelectRecommendation).ToList(); foreach (var i in rec) i.Data["recommended"] = false;
            ShowMyPc(); await Snap("19-home-partial"); homeHealth.Remove(noData);
            ShowMyPc(); await Snap("17-home-good"); await Open(navSet,"25-optimize-nothing"); foreach (var i in rec) i.Data["recommended"] = true;
            homeHealth = bad;
            optPicked = false; navPc.IsChecked = true; await Open(navSet,"20-optimize");
            optOpen.Add(rec[0].Id); ShowSettings(); await Snap("21-optimize-details"); optOpen.Clear();
            optAll = true; ShowSettings(); await Snap("22-optimize-all");
            optQuery = "xyz"; ShowSettings(); await Snap("23-optimize-notfound"); optQuery = ""; optAll = false;
            await SnapDialog("24-review", () => ReviewChanges(rec.Take(3).ToList(), false));
            foreach (var i in items) i.Selected = false;
            await Open(navMatch,"30-match");
            cfg.MatchOn = true; MatchStore.Add(MatchStore.FilePath, MatchReport.FromJson(J.O(fixture,"match")));
            ShowMatch(); matchStatus.Text = "Ждёт запуска игры."; await Snap("34-match-report");
            homeHealth = bad.Where(f => J.S(f,"severity") == "ok").ToList(); navPc.IsChecked = true; await Snap("18-home-freezes"); homeHealth = bad;
            // проверка одного изменения: идёт, стало хуже
            cfg.Loop = new Dictionary<string, object> { {"title","Схема питания для производительности"}, {"game","Counter-Strike 2"}, {"operation","a1"}, {"at","2026-12-28T00:00:00"} };
            ShowMatch(); await Snap("35-loop-waiting");
            foreach (int day in new[] { 20, 21, 29, 30 }) { var m = MatchReport.FromJson(J.O(fixture,"match")); m.At = new DateTime(2026,12,day,20,0,0); m.Freezes = day < 28 ? 7 : 22; m.Low1 = day < 28 ? 171 : 150; MatchStore.Add(MatchStore.FilePath, m); }
            var worst = MatchStore.Read(MatchStore.FilePath); worst.ForEach(m => { if (m.At.Day > 28) m.Freezes = 22; }); IO.File.Delete(MatchStore.FilePath); worst.Reverse(); foreach (var m in worst) MatchStore.Add(MatchStore.FilePath, m);
            ShowMatch(); await Snap("36-loop-worse"); cfg.Loop = null;
            cfg.MatchOn = false; IO.File.Delete(MatchStore.FilePath); await Open(navFps,"31-fps"); await Open(navGame,"32-game"); await Open(navMon,"33-monitor");
            await Open(navCheck,"40-check"); await Open(navClean,"41-clean"); await Open(navStart,"42-startup"); await Open(navApps,"43-apps"); await Open(navRepair,"44-repair");
            var sv = Find<ScrollViewer>(page).FirstOrDefault(x => x.ScrollableHeight > 0); if (sv != null) { sv.ScrollToEnd(); await Snap("45-repair-end"); }
            await Open(navUndo,"50-history");
            var h = J.O(fixture,"history"); fixture["history"] = J.Parse("{\"operations\":[]}"); cfg.Changes.Clear(); await Open(navUndo,"51-history-empty"); fixture["history"] = h;
            await Open(navHelp,"60-help"); await Open(navFeedback,"61-feedback"); AskAdvisor("Скачет пинг"); await Snap("62-advisor");
            await Open(navPrefs,"70-prefs");
            SetPage(PageFrame("Очистка", null, Failed("Не удалось посмотреть, что занимает место", "timeout", ShowClean))); await Snap("80-error");
            SetPage(PageFrame("Очистка", null, Waiting("Считаем временные файлы и кэши"))); await Snap("81-loading");
            var ov = ShowOverlay("Применяем настройки"); ov.Progress(1,3,"Электропитание для производительности"); await Snap("82-progress");
            ov.Done("Готово: 2 настройки включены", new List<Tuple<bool,string,string>> { Tuple.Create(true,"Электропитание для производительности",""), Tuple.Create(true,"Отключить ускорение мыши","") },
                "Перезагрузите компьютер, чтобы всё заработало.", new List<KeyValuePair<string,Action>> { new KeyValuePair<string,Action>("Проверить в игре",()=>{}), new KeyValuePair<string,Action>("Вернуть",()=>{}) });
            await Snap("83-done"); CloseOverlay();
            var draft = new ReportDraft { Text = "После матча пропадает звук", Nick = "Игрок", Report = J.O(fixture,"report") };
            await SnapDialog("85-report-preview", () => PreviewReport(draft));
            Outbox.Save(Outbox.FilePath, draft); await Open(navFeedback,"86-feedback-unsent"); Outbox.Clear(Outbox.FilePath);
            foreach (bool failed in new[] { true, false })
            {
                var rw = new RecoveryWindow(failed) { ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -18000, Top = -18000 };
                rw.Show(); var c = (FrameworkElement)rw.Content; rw.Content = null; rw.Content = new Border { Background = rw.Background, Child = c };
                await Shot((FrameworkElement)rw.Content, failed ? "90-recovery" : "91-recovery-menu"); rw.Close();
            }
            await SnapDialog("84-ask", () => Ask("Сбросить настройки сети?", "Winsock, TCP/IP и кэш DNS вернутся к заводским.", "Сбросить"));
        }
    }
}
