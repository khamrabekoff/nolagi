// Nolagi.exe - window and screens. Layout in code, styles in Theme.xaml.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Pckit
{
    public class App : Application
    {
        public const string Version = "3.1.0";

        /// Тестовая сборка (nolagi-dev.exe) живёт в своих папках и не трогает установленную программу.
        public static readonly bool Dev = System.IO.Path.GetFileName(Assembly.GetExecutingAssembly().Location).IndexOf("-dev", StringComparison.OrdinalIgnoreCase) >= 0;
        public static readonly string DataName = Dev ? "Nolagi-dev" : "Nolagi";

        public static ResourceDictionary Theme(bool dark)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Theme.xaml"))
            {
                bool contrast = SystemParameters.HighContrast;
                if (!dark && !contrast) return (ResourceDictionary)XamlReader.Load(stream);
                var doc = new System.Xml.XmlDocument();
                doc.Load(stream);
                var colors = new Dictionary<string, string> {
                    { "Bg", "#10151D" }, { "Card", "#1B2330" }, { "Line", "#3D4B60" },
                    { "Txt", "#F1F5FB" }, { "Mut", "#B5C2D5" }, { "Acc", "#84C8FF" },
                    { "AccSoft", "#183952" }, { "Ok", "#88E5AD" }, { "OkSoft", "#16382E" },
                    { "Bad", "#FFA097" }, { "BadSoft", "#49272C" }, { "Warn", "#FFD189" }, { "WarnSoft", "#433321" }, { "Thumb", "#4A5A72" }
                };
                if (contrast)
                {
                    // контрастная тема Windows: только системные цвета, состояние видно по тексту, значку и рамке
                    string back = SystemColors.WindowColor.ToString(), text = SystemColors.WindowTextColor.ToString();
                    colors = new Dictionary<string, string>();
                    foreach (string k in new[] { "Bg", "Card", "AccSoft", "OkSoft", "BadSoft", "WarnSoft" }) colors[k] = back;
                    foreach (string k in new[] { "Txt", "Mut", "Line", "Ok", "Bad", "Warn", "Thumb" }) colors[k] = text;
                    colors["Acc"] = SystemColors.HotTrackColor.ToString();
                    colors["Fill"] = SystemColors.HighlightColor.ToString(); colors["OnFill"] = SystemColors.HighlightTextColor.ToString();
                }
                foreach (System.Xml.XmlNode node in doc.DocumentElement.ChildNodes)
                {
                    var element = node as System.Xml.XmlElement;
                    if (element == null || element.LocalName != "SolidColorBrush") continue;
                    string color;
                    if (colors.TryGetValue(element.GetAttribute("Key", "http://schemas.microsoft.com/winfx/2006/xaml"), out color))
                        element.SetAttribute("Color", color);
                }
                return (ResourceDictionary)XamlReader.Parse(doc.OuterXml);
            }
        }

        [STAThread]
        public static void Main()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("appkey.txt"))
                if (s != null) using (var r = new StreamReader(s)) Telemetry.Key = r.ReadToEnd().Trim();
            var args = Environment.GetCommandLineArgs().Skip(1).Select(a => a.ToLowerInvariant()).ToArray();
            // удаление программы личных настроек не касается: его может выполнить и другой администратор
            if (args.Contains("/uninstall")) { Install.Uninstall(args.Contains("/quiet")); return; }
            if (!SessionOwner.Allowed)
            {
                if (!args.Contains("/quiet") && !args.Contains("/tray") && !args.Contains("/finish-update"))
                    MessageBox.Show(SessionOwner.Reason, "Проверьте учётную запись Windows", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (args.Contains("/finish-update")) { Updater.Finish(args); return; }
            if (Install.EnsureInstalled(args)) return;   // copied to Program Files and started from there

            // одна копия: вторая (ярлык, пока Nolagi в трее) просто показывает окно первой
            bool tray = args.Contains("/tray"), recovery = args.Contains("/recovery"), first;
            string mutexName = "Local\\Nolagi.App" + (Dev ? ".dev" : "");
            var single = new System.Threading.Mutex(true, mutexName, out first);
            if (!first && !tray && Install.IsNewerDownload)
            {
                // скачали новую версию, а старая открыта (например, в трее): просим её выйти и ставим новую
                try { System.Threading.EventWaitHandle.OpenExisting(Pckit.MainWindow.ExitEventName).Set(); } catch { }
                bool got;
                try { got = single.WaitOne(20000); } catch (System.Threading.AbandonedMutexException) { got = true; }
                if (got)
                {
                    single.ReleaseMutex();
                    if (Install.EnsureInstalled(args)) return;   // установлено и запущено из Program Files
                    single = new System.Threading.Mutex(true, mutexName, out first);
                }
            }
            if (!first && args.Contains("/updated"))
            {
                // нас запустила прежняя версия после обновления: ждём, пока она закроется
                try { first = single.WaitOne(20000); } catch (System.Threading.AbandonedMutexException) { first = true; }
            }
            if (!first && recovery)
            {
                try { System.Threading.EventWaitHandle.OpenExisting(Pckit.MainWindow.ExitEventName).Set(); } catch { }
                try { first = single.WaitOne(20000); } catch (System.Threading.AbandonedMutexException) { first = true; }
                if (!first) { MessageBox.Show("Nolagi ещё работает. Закройте её и откройте восстановление снова.", "Nolagi", MessageBoxButton.OK, MessageBoxImage.Information); return; }
            }
            if (!first)
            {
                if (!tray) try { System.Threading.EventWaitHandle.OpenExisting(Pckit.MainWindow.ShowEventName).Set(); } catch { }
                return;
            }

            var app = new App();
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            string lastCrash = null;
            app.DispatcherUnhandledException += (s, e) =>
            {
                e.Handled = true;
                string text = e.Exception.GetType().Name + ": " + e.Exception.Message;
                if (text == lastCrash) return;   // ошибка в таймере не должна засыпать экран окнами
                lastCrash = text;
                Telemetry.Error("crash", text + "\n" + e.Exception.StackTrace);
                MessageBox.Show("Что-то пошло не так, но Nolagi продолжает работать.\n\n" + e.Exception.Message + "\n\nЕсли это повторяется, откройте «Написать автору» и приложите отчёт.", "Nolagi", MessageBoxButton.OK, MessageBoxImage.Warning);
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("fatal", Convert.ToString(e.ExceptionObject));
            TaskScheduler.UnobservedTaskException += (s, e) => { Log.Write("task", e.Exception.ToString()); e.SetObserved(); };
            // при входе в Windows окном не пугаем и работаем как обычно: иначе сломанная версия никогда не скачала бы исправление
            bool failed = !recovery && Recovery.Begin() && !tray;
            if (failed || recovery)
            {
                try { app.Resources = Theme(Settings.SystemDark); } catch { }   // окно восстановления обойдётся и без темы
                app.Run(new RecoveryWindow(failed));
                GC.KeepAlive(single);
                return;
            }
            Updater.BeginStartup();
            app.Resources = Theme(Settings.Load().Dark);
            app.Run(new MainWindow(tray));
            Recovery.Exited();
            Updater.ClosedEarly();
            GC.KeepAlive(single);
        }
    }

    public partial class MainWindow : Window
    {
        Grid root;
        Grid scanScreen, shell, overlay;
        ContentControl page;
        RadioButton navPrefs, navPc, navSet, navClean, navStart, navUndo, navCheck, navApps;
        Settings cfg;

        Dictionary<string, object> hw;
        List<ActionItem> items = new List<ActionItem>();
        int undoCount;

        public MainWindow(bool hidden)
        {
            Title = "Nolagi";
            // при масштабе 200% на обычном мониторе рабочая область меньше 900×600: окно не должно вылезать за экран
            var area = SystemParameters.WorkArea;
            MinWidth = Math.Min(900, area.Width); MinHeight = Math.Min(600, area.Height);
            Width = Math.Min(1240, area.Width); Height = Math.Min(800, area.Height);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            FontSize = 14;
            Background = Res("Bg"); Foreground = Res("Txt");
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            root = new Grid();
            Content = root;
            cfg = Settings.Load();
            Telemetry.Cfg = cfg;
            Bridge.ConfirmStop = step => Dispatcher.Invoke(() =>
                Ask("Windows отвечает дольше обычного", step + "\n\nБезопаснее подождать. Если остановить PowerShell, часть изменений может сохраниться, а системные службы продолжат работу.",
                    "Остановить", "Подождать", true));
            InitInstance(hidden);
            ThemeTitleBar(this);
            WatchSystemTheme();
            Loaded += async (s, e) => { if (startHidden) Hide(); await Start(); };
        }

        static Brush Res(string k) { return (Brush)Application.Current.Resources[k]; }
        static Style St(string k) { return (Style)Application.Current.Resources[k]; }

        static TextBlock T(string text, double size = 14, string color = "Txt", FontWeight? w = null)
        {
            var t = new TextBlock { Text = text, FontSize = Math.Max(13, size), Foreground = Res(color), TextWrapping = TextWrapping.Wrap };
            if (w.HasValue) t.FontWeight = w.Value;
            return t;
        }

        static TextBlock Glyph(string glyph, double size = 16, string color = "Txt")
        {
            return new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = size, Foreground = Res(color), VerticalAlignment = VerticalAlignment.Center };
        }

        static Border Card(UIElement child, Thickness? pad = null)
        {
            return new Border { Background = Res("Card"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = pad ?? new Thickness(18), Child = child };
        }

        static Button Btn(string text, string style = "Btn")
        {
            return new Button { Content = text, Style = St(style) };
        }

        /// «Показывать анимацию в Windows» выключена — ничего не двигаем.
        static bool Motion { get { return SystemParameters.ClientAreaAnimation; } }

        /// Spinning ring: tells the user the program is busy, not frozen.
        static FrameworkElement Spinner(double size = 28)
        {
            var e = new Ellipse
            {
                Width = size, Height = size, Stroke = Res("Acc"), StrokeThickness = size / 9,
                StrokeDashArray = new DoubleCollection { Math.PI * (size - size / 9) / (size / 9) * 0.7, 100 },
                StrokeDashCap = PenLineCap.Round, RenderTransformOrigin = new Point(0.5, 0.5)
            };
            var rt = new RotateTransform();
            e.RenderTransform = rt;
            if (Motion) rt.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever });
            return e;
        }

        static void FadeIn(UIElement el, double ms = 250)
        {
            if (!Motion) return;
            el.Opacity = 0;
            el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(ms)));
        }

        // =================================================================== start / scan

        async Task Start()
        {
            BeginUpdateSearch();
            // при запуске в трей окна нет: приветствие подождёт первого открытия
            bool newcomer = !cfg.Asked && !startHidden;
            if (newcomer)
            {
                try { await FirstRun(); }
                catch (TaskCanceledException) { return; }   // окно закрыли на приветствии
                if (reallyExit) return;
                scanKeys.Add("health");
            }
            ShowScan();
            try
            {
                await Task.Run(() => Payload.Extract());
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось распаковать файлы программы:\n" + ex.Message, "Nolagi", MessageBoxButton.OK, MessageBoxImage.Error);
                reallyExit = true;   // настоящий выход, не в трей
                Close();
                return;
            }
            Dictionary<string, object> res = null;
            while (res == null)
            {
                string problem;
                try
                {
                    res = await Bridge.Run("scan", null, m => Dispatcher.BeginInvoke(new Action(() => OnScanMsg(m))));
                    break;
                }
                catch (Exception ex) { problem = ex.Message; }
                Telemetry.Error("scan", problem);
                Telemetry.Send("start", null, new Dictionary<string, object> { { "ok", false }, { "reason", Telemetry.ScanReason(problem) } });
                Updater.ScanFailed = true;
                // Even a broken scanner must leave a way to receive its fix.
                if (initialSearch != null) await Task.WhenAny(initialSearch, Task.Delay(10000));
                if (reallyExit) return;
                if (availableUpdate != null && !neverShown && Ask("Доступно обновление Nolagi",
                    "Проверка ПК не завершилась. Новая версия может помочь. Перезапустить Nolagi с обновлением?", "Обновить", "Пропустить"))
                {
                    await DoUpdate(availableUpdate);
                    if (reallyExit) return;
                }
                if (!neverShown && Ask("Не удалось проверить компьютер", problem + "\n\nПроверьте источник файла и повторите. Подробности в журнале " + Log.FilePath, "Повторить", "Закрыть Nolagi")) continue;
                Recovery.Broken = true;
                reallyExit = true;   // настоящий выход, не в трей
                Close();
                return;
            }
            if (newcomer)
            {
                // новичок ждёт один раз и сразу видит вывод, а не «проверяем» на главной
                scanQueue.Enqueue("health");
                try { await Task.WhenAny(Health(false), Task.Delay(45000)); } catch (Exception ex) { Log.Write("health", ex.Message); }
                if (reallyExit) return;
            }
            await FinishScanSteps();
            hw = J.O(res, "hw");
            Telemetry.Hw = hw;
            undoCount = (int)J.N(res, "undoCount");
            BuildItems(J.A(res, "actions"));
            pendingOperation = J.O(res, "pending");
            legacyChanges = J.O(res, "legacy");
            myths = J.A(res, "myths");
            await Task.Delay(400);
            root.Children.Remove(scanScreen);
            BuildShell();
            InitFpsAny();
            InitGameMode();
            InitMatch();
            Recovery.Done();   // окно собрано, проверка прошла
            if (IsLoaded && res.ContainsKey("undoCount")) Updater.ConfirmStartup();
            if (availableUpdate != null && bannerHost.Children.Count == 0) ShowUpdateBanner(availableUpdate);
            StartGuard(AnnounceUpdate());   // два уведомления подряд не показываем: сбившиеся настройки видны на главной
            if (navPc.IsChecked == true && (drifted.Count > 0 || cfg.NewsFrom != null)) ShowMyPc();
            if (!neverShown) StartHomeCheck();
            Telemetry.Send("start", null, new Dictionary<string, object> { { "ok", true }, { "shown", items.Count(CanSelectRecommendation) } });
            if (initialSearch != null) await initialSearch;
            if (!reallyExit && stagedUpdate != null) InstallIfIdle();
        }

        // scan step rows: key -> (spinner holder, check icon, text)
        readonly List<string> scanKeys = new List<string> { "cpu", "gpu", "disk", "cs2", "tweaks" };
        readonly Dictionary<string, Grid> scanMarks = new Dictionary<string, Grid>();
        readonly Dictionary<string, TextBlock> scanTexts = new Dictionary<string, TextBlock>();
        readonly Queue<string> scanQueue = new Queue<string>();
        int scanActive = -1;
        DispatcherTimer scanTimer;
        ProgressBar scanBar;
        TextBlock scanDetail;

        void ShowScan()
        {
            scanScreen = new Grid { Background = Res("Bg") };
            var col = new StackPanel { Width = 440, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var logo = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) };
            logo.Children.Add(LogoMark(40));
            logo.Children.Add(new TextBlock { Text = "  Проверяем компьютер", FontSize = 26, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            col.Children.Add(logo);
            col.Children.Add(new TextBlock { Text = "Только смотрим, ничего не меняем. Обычно меньше минуты.", FontSize = 14, Foreground = Res("Mut"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 24) });

            var list = new StackPanel();
            string[] names = { "Процессор и память", "Видеокарта и драйвер", "Диски и сеть", "Steam, CS2 и Dota 2", "Настройки Windows", "Монитор, драйвер и свободное место" };
            for (int i = 0; i < scanKeys.Count; i++)
            {
                var row = new Grid { Margin = new Thickness(0, 6, 0, 6) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                var mark = new Grid { Width = 22, Height = 22, HorizontalAlignment = HorizontalAlignment.Left };
                mark.Children.Add(new Ellipse { Stroke = Res("Line"), StrokeThickness = 2 });
                var txt = new TextBlock { Text = names[i], FontSize = 15, Foreground = Res("Mut"), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(txt, 1);
                row.Children.Add(mark); row.Children.Add(txt);
                list.Children.Add(row);
                scanMarks[scanKeys[i]] = mark; scanTexts[scanKeys[i]] = txt;
            }
            col.Children.Add(Card(list, new Thickness(22, 14, 22, 14)));
            scanBar = new ProgressBar { Style = St("Bar"), Margin = new Thickness(0, 22, 0, 6), IsIndeterminate = false, Maximum = 100 };
            col.Children.Add(scanBar);
            scanDetail = new TextBlock { FontSize = 13, Foreground = Res("Mut"), HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            col.Children.Add(scanDetail);
            scanScreen.Children.Add(col);
            root.Children.Add(scanScreen);
            FadeIn(col, 400);

            // steps advance with a small minimum delay so each one is visible
            scanTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            scanTimer.Tick += (s, e) => { if (scanQueue.Count > 0) ActivateScanStep(scanQueue.Dequeue()); };
            scanTimer.Start();
            ActivateScanStep("cpu");
        }

        void ActivateScanStep(string key)
        {
            int idx = scanKeys.IndexOf(key);
            if (idx <= scanActive) return;
            for (int i = Math.Max(scanActive, 0); i < idx; i++) MarkScanDone(scanKeys[i]);
            scanActive = idx;
            var m = scanMarks[key];
            m.Children.Clear();
            m.Children.Add(Spinner(22));
            scanTexts[key].Foreground = Res("Txt");
            scanTexts[key].FontWeight = FontWeights.SemiBold;
            AnimateBar(scanBar, Math.Max(scanBar.Value, idx * 90 / scanKeys.Count + 4));
        }

        void MarkScanDone(string key)
        {
            var m = scanMarks[key];
            m.Children.Clear();
            m.Children.Add(new Ellipse { Fill = Res("Ok") });
            var ic = Glyph("", 12, "Card"); ic.Foreground = Brushes.White; ic.HorizontalAlignment = HorizontalAlignment.Center;
            m.Children.Add(ic);
            FadeIn(m, 200);
            scanTexts[key].FontWeight = FontWeights.Normal;
        }

        void OnScanMsg(Dictionary<string, object> m)
        {
            string t = J.S(m, "t");
            if (t == "step") { if (J.S(m, "key") != "cpu") scanQueue.Enqueue(J.S(m, "key")); }
            else if (t == "progress")
            {
                double i = J.N(m, "i"), n = Math.Max(1, J.N(m, "n"));
                scanDetail.Text = J.S(m, "text");
                if (scanActive == 4) AnimateBar(scanBar, 4 + (4 + i / n) * 90 / scanKeys.Count);
            }
        }

        async Task FinishScanSteps()
        {
            while (scanQueue.Count > 0) await Task.Delay(120);
            await Task.Delay(300);
            scanTimer.Stop();
            foreach (var k in scanKeys) MarkScanDone(k);
            AnimateBar(scanBar, 100);
            scanDetail.Text = "Готово";
        }

        static void AnimateBar(ProgressBar b, double to)
        {
            if (!Motion) { b.Value = to; return; }
            b.BeginAnimation(RangeBase.ValueProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(350)) { EasingFunction = new QuadraticEase() });
        }

        /// N with a lightning-bolt diagonal on a dark rounded square.
        public static FrameworkElement LogoMark(double size)
        {
            var c = new Canvas { Width = 120, Height = 120 };
            c.Children.Add(new Rectangle { Width = 120, Height = 120, RadiusX = 28, RadiusY = 28, Fill = new SolidColorBrush(Color.FromRgb(0x11, 0x18, 0x27)) });
            c.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(Logo.Data), Stroke = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)), StrokeThickness = 9,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            });
            return new Viewbox { Width = size, Height = size, Child = c, VerticalAlignment = VerticalAlignment.Center };
        }

        // =================================================================== update + announcements

        StackPanel bannerHost;
        RadioButton navFeedback;
        List<Dictionary<string, object>> news = new List<Dictionary<string, object>>();

        Task<bool> initialSearch;
        void BeginUpdateSearch()
        {
            if (App.Dev || initialSearch != null) return;
            initialSearch = FirstSearch();
            updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(6) + Telemetry.Spread(3600) };
            updateTimer.Tick += async (sender, args) => { updateTimer.Interval = TimeSpan.FromHours(6) + Telemetry.Spread(3600); await CheckUpdates(); };
            updateTimer.Start();
        }

        /// При входе в Windows программа стартует у всех в одно и то же время суток: там первый запрос откладываем до двух минут.
        async Task<bool> FirstSearch()
        {
            if (startHidden) await Task.Delay(Telemetry.Spread(120));
            return !reallyExit && await CheckUpdates();
        }

        DispatcherTimer updateTimer;
        Dictionary<string, object> availableUpdate;
        bool checkingUpdates;
        async Task<bool> CheckUpdates()
        {
            if (checkingUpdates) return true;
            checkingUpdates = true;
            try
            {
                var info = await Telemetry.CheckUpdate();
                if (info == null && neverShown)
                {
                    // Wi-Fi may still be connecting at sign-in.
                    await Task.Delay(TimeSpan.FromMinutes(1));
                    info = await Telemetry.CheckUpdate();
                }
                if (info == null || reallyExit) return false;
                news = J.A(info, "announcements").Where(a => !cfg.SeenNews.Contains((int)J.N(a, "id"))).ToList();
                if (navPc != null && navPc.IsChecked == true && news.Count > 0) ShowMyPc();
                var latest = Updater.Offer(info);
                string version = J.S(latest, "version");
                availableUpdate = latest;
                if (!cfg.AutoUpdate || !Updater.SameOffer(stagedOffer, latest)) DiscardStaged();
                if (bannerHost != null) bannerHost.Children.Clear();
                if (availableUpdate == null) return true;
                if (await PrepareUpdate(latest)) return true;   // работали в трее: обновились и перезапустились
                if (bannerHost != null) ShowUpdateBanner(latest);
                if (tray == null || !UpdateNotice.ShouldNotify(cfg, version, !IsVisible || WindowState == WindowState.Minimized)) return true;
                try
                {
                    balloonAction = null;
                    tray.ShowBalloonTip(10000, "Доступна Nolagi " + version,
                        "Нажмите, чтобы открыть программу и выбрать «Обновить».", System.Windows.Forms.ToolTipIcon.Info);
                    cfg.NotifiedVersion = version;
                    cfg.Save();
                }
                catch (Exception ex) { Telemetry.Error("update-notice", ex.GetType().Name); }
                return true;
            }
            catch (Exception ex) { Log.Write("update", ex.Message); return false; }
            finally { checkingUpdates = false; }
        }

        void ShowUpdateBanner(Dictionary<string, object> rel)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bannerHost.Children.Clear();
            var ic = Glyph("", 20, "Acc"); ic.Margin = new Thickness(0, 0, 14, 0);
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = (stagedUpdate != null ? "Готова новая версия Nolagi " : "Вышла новая версия Nolagi ") + J.S(rel, "version"), FontWeight = FontWeights.SemiBold });
            string notes = J.S(rel, "notes");
            if (notes.Length > 0) sp.Children.Add(new TextBlock { Text = notes, FontSize = 13, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap, MaxHeight = 80, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = notes });
            if (Updater.Blocked(J.S(rel, "version"))) sp.Children.Add(T("Эту версию не удалось запустить. Повторная установка возможна только вручную.", 13, "Mut"));
            if (stagedUpdate != null) sp.Children.Add(T("Установится сама, когда вы закроете программу. Можно не ждать.", 12.5, "Mut"));
            var btn = Btn(stagedUpdate != null ? "Перезапустить" : "Обновить", "Primary"); btn.VerticalAlignment = VerticalAlignment.Center; btn.Margin = new Thickness(12, 0, 0, 0);
            btn.Click += async (s, e) => await DoUpdate(rel);
            Grid.SetColumn(sp, 1); Grid.SetColumn(btn, 2);
            g.Children.Add(ic); g.Children.Add(sp); g.Children.Add(btn);
            var b = new Border { Background = Res("AccSoft"), BorderBrush = Res("Acc"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 12, 12, 12), Margin = new Thickness(0, 0, 8, 14), Child = g };
            bannerHost.Children.Add(b);
            FadeIn(b, 300);
        }

        async Task DoUpdate(Dictionary<string, object> rel)
        {
            if ((tracker != null && tracker.Recording) || gm.Game != null)
            {
                Tell("Сначала закончите игру", "Идёт замер FPS или игровой сеанс. Обновление перезапустит Nolagi, поэтому завершите их и нажмите ещё раз.");
                return;
            }
            var ov = ShowOverlay("Обновляем Nolagi до " + J.S(rel, "version"));
            ov.Wait.Text = "Скачиваем новую версию. Программа перезапустится сама.";
            ov.Progress(0, 1, "Скачивание…");
            string tmp;
            try
            {
                tmp = Updater.SameOffer(stagedOffer, rel) && stagedUpdate != null ? stagedUpdate : await Updater.Download(rel,
                    p => Dispatcher.BeginInvoke(new Action(() => { ov.Step.Text = "Скачивание… " + p + "%"; ov.Counter.Text = ""; AnimateBar(ov.Bar, p); })));
            }
            catch (Exception ex)
            {
                Telemetry.Error("update", ex.Message);
                ov.Done("Не удалось обновить", new List<Tuple<bool, string, string>> { Tuple.Create(false, "Скачивание", ex.Message) }, "Попробуйте позже или скачайте новую версию на nolagiapp.com.");
                return;
            }
            ov.Step.Text = "Перезапускаем…";
            AnimateBar(ov.Bar, 100);
            await Task.Delay(600);
            if (tmp == stagedUpdate) stagedUpdate = null;
            DiscardStaged();
            try
            {
                if (!Updater.SameOffer(rel, Updater.Offer(await Telemetry.CheckUpdate())))
                    throw new IOException("Выпуск недоступен. На компьютере осталась прежняя версия. Проверьте обновления позже.");
                Updater.Queue(tmp, rel, true, false, false);
            }
            catch (Exception ex)
            {
                UpdateFiles.Discard(tmp);
                availableUpdate = null;
                if (bannerHost != null) bannerHost.Children.Clear();
                ov.Done("Не удалось обновить", new List<Tuple<bool, string, string>> { Tuple.Create(false, "Установка", ex.Message) }, null);
                return;
            }
            currentOv.Finished = true;
            reallyExit = true;   // иначе OnClosing спрячет окно в трей и ничего не вернёт
            Application.Current.Shutdown();
        }

        /// Объявление — обычный текст. Нажимаются только ссылки на nolagiapp.com и репозиторий проекта, остальное остаётся буквами.
        static TextBlock PlainNews(string text)
        {
            var t = new TextBlock { TextWrapping = TextWrapping.Wrap };
            foreach (var part in Links.Split(text))
            {
                string url = part.Key;
                if (!part.Value) { t.Inlines.Add(new System.Windows.Documents.Run(url)); continue; }
                var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(url)) { Foreground = Res("Acc") };
                link.Click += (s, e) => Links.Open(url);
                t.Inlines.Add(link);
            }
            return t;
        }

        UIElement NewsCards()
        {
            var sp = new StackPanel();
            foreach (var a in news.ToList())
            {
                bool warn = J.S(a, "level") == "warn";
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var ic = Glyph(warn ? "" : "", 18, warn ? "Warn" : "Acc"); ic.Margin = new Thickness(0, 0, 12, 0); ic.VerticalAlignment = VerticalAlignment.Top;
                var tx = new StackPanel();
                tx.Children.Add(new TextBlock { Text = "Сообщение от автора", FontSize = 13, Foreground = Res(warn ? "Warn" : "Acc"), FontWeight = FontWeights.SemiBold });
                tx.Children.Add(PlainNews(J.S(a, "text")));
                var close = new Button { Content = "Понятно", Style = St("Link"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 0, 0, 0) };
                var item = a;
                Grid.SetColumn(tx, 1); Grid.SetColumn(close, 2);
                g.Children.Add(ic); g.Children.Add(tx); g.Children.Add(close);
                var card = new Border { Background = Res(warn ? "WarnSoft" : "AccSoft"), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 12, 12), MaxWidth = PageWidth, HorizontalAlignment = HorizontalAlignment.Left, Child = g };
                close.Click += (s, e) =>
                {
                    cfg.SeenNews.Add((int)J.N(item, "id")); cfg.Save();
                    news.Remove(item);
                    sp.Children.Remove(card);
                };
                sp.Children.Add(card);
            }
            return sp;
        }

        // =================================================================== Отчёт о проблеме

        const string DiagWhat = "В отчёт попадут: какие настройки сейчас включены и что осталось в «Истории»; ошибки видеодрайвера, железа и дисков из журнала Windows за 7 дней; 10-секундный замер задержек драйверов (DPC); память, подкачка, план питания, автозагрузка и запущенные программы-оптимизаторы. Имя пользователя и компьютера вырезаются, файлы и пароли не читаются. Сервер видит ваш IP-адрес.";

        static List<string> StrList(object v)
        {
            var l = new List<string>();
            var en = v as System.Collections.IEnumerable;
            if (en != null && !(v is string)) foreach (var x in en) if (x != null) l.Add(x.ToString());
            return l;
        }

        /// Собирает отчёт под плашкой ожидания. Ничего не отправляет.
        async Task<Tuple<Dictionary<string, object>, string>> CollectDiag(Overlay ov)
        {
            try
            {
                var rep = J.O(await RunTool("", "diag", null, null, ov), "report");
                return Tuple.Create(rep, rep == null ? "Не удалось собрать отчёт." : "");
            }
            catch (Exception ex) { return Tuple.Create((Dictionary<string, object>)null, "Не удалось собрать отчёт. " + ex.Message); }
        }

        /// What the user can do right away, from their own report (the author sees the full one).
        static string DiagAdvice(Dictionary<string, object> rep)
        {
            if (rep == null) return "";
            var tw = J.O(rep, "tweaks");
            int risky = 0;
            if (tw != null) risky = J.A(tw, "active").Count(t => J.S(t, "group") == "На свой риск" && J.B(t, "nolagi"));
            var hints = StrList(J.Get(rep, "hints")).Where(h => !h.StartsWith("Включено «на свой риск»") && !h.StartsWith("В журнале отката")).Take(5).ToList();
            var sb = new System.Text.StringBuilder();
            if (risky > 0) sb.Append("Включено настроек, которые мы больше не предлагаем: " + risky + ". Если фризы появились после Nolagi, начните с них: «Оптимизация», раздел «Лучше вернуть». Затем перезагрузите компьютер.");
            if (hints.Count > 0)
            {
                if (sb.Length > 0) sb.Append("\n\n");
                sb.Append("Что ещё заметно:\n• " + string.Join("\n• ", hints.Select(h => h.Length > 180 ? h.Substring(0, 180) + "…" : h)));
            }
            return sb.ToString();
        }

        // =================================================================== Написать автору

        void ShowFeedback()
        {
            var sp = new StackPanel { MaxWidth = PageWidth };
            var waiting = OutboxCard(); if (waiting != null) sp.Children.Add(waiting);
            var box = new TextBox { Style = St("Search"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 160, MaxLength = 4000, VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var hint = new TextBlock { Text = "Что понравилось, что сломалось, чего не хватает", Foreground = Res("Mut"), IsHitTestVisible = false, Margin = new Thickness(12, 8, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            box.TextChanged += (s, e) => hint.Visibility = box.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
            Named(box, "Сообщение автору");
            var area = new Grid();
            area.Children.Add(box); area.Children.Add(hint);
            var c = new StackPanel();
            c.Children.Add(area);
            var status = new TextBlock { Foreground = Res("Mut"), Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap };
            var attach = new CheckBox { Style = St("Chk"), Margin = new Thickness(0, 12, 0, 0) };
            Named(attach, "Приложить отчёт о компьютере");
            attach.Content = new TextBlock { Text = "Приложить отчёт о компьютере: пригодится, если есть фризы, вылеты или что-то не вернулось. Около минуты.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 0, 0, 0), FontSize = 13, MaxWidth = 540 };
            attach.ToolTip = DiagWhat;
            var send = Btn("Посмотреть и отправить", "Primary"); send.HorizontalAlignment = HorizontalAlignment.Left; send.Margin = new Thickness(0, 12, 0, 0);
            send.Click += async (s, e) =>
            {
                var draft = new ReportDraft { Text = (box.Text ?? "").Trim(), Nick = cfg.Nick ?? "" };
                if (draft.Text.Length < 3) { status.Text = "Напишите хотя бы пару слов."; status.Foreground = Res("Bad"); return; }
                send.IsEnabled = false; status.Foreground = Res("Mut"); status.Text = "";
                string advice = "";
                if (attach.IsChecked == true)
                {
                    var ov = ShowOverlay("Собираем отчёт о компьютере");
                    ov.Step.Text = "Собираем данные…"; ov.Counter.Text = "";
                    var r = await CollectDiag(ov);
                    ov.Finished = true; CloseOverlay();
                    if (r.Item1 == null && !Ask("Отчёт не собрался", r.Item2 + "\n\nНа компьютере ничего не изменилось. Отправить письмо без отчёта?", "Отправить без отчёта")) { send.IsEnabled = true; return; }
                    draft.Report = r.Item1; advice = DiagAdvice(r.Item1);
                }
                if (!PreviewReport(draft)) { status.Text = "Ничего не отправлено."; send.IsEnabled = true; return; }
                status.Text = "Отправляем…";
                var sent = await SendDraft(draft);
                send.IsEnabled = true;
                if (sent.Item1) { box.Text = ""; attach.IsChecked = false; }
                status.Foreground = Res(sent.Item1 ? "Ok" : "Bad"); status.Text = sent.Item2;
                if (advice.Length > 0) Tell("Что можно сделать уже сейчас", advice);
            };
            c.Children.Add(attach);
            c.Children.Add(send);
            c.Children.Add(status);
            sp.Children.Add(Card(c));
            sp.Children.Add(new TextBlock { Text = "Перед отправкой покажем весь текст. Постоянный номер установки не передаётся.", FontSize = 13, Foreground = Res("Mut"), Margin = new Thickness(4, 10, 0, 0), TextWrapping = TextWrapping.Wrap });

            var stats = Btn("Ник и статистика в «Параметрах»", "Link");
            stats.HorizontalAlignment = HorizontalAlignment.Left; stats.Margin = new Thickness(4, 12, 0, 0);
            stats.Click += (s, e) => navPrefs.IsChecked = true;
            sp.Children.Add(stats);
            SetPage(PageFrame("Написать автору", null, Scroll(sp)));
        }

        static string Clean(string s)
        {
            return (s ?? "").Replace("(R)", "").Replace("(TM)", "").Replace(" 6-Core Processor", "").Replace(" 8-Core Processor", "").Replace("NVIDIA GeForce ", "GeForce ").Trim();
        }

        // generic exe names: IFEO applies to every program with this file name
        static readonly string[] GenericExe = { "game.exe", "launcher.exe", "start.exe", "play.exe", "client.exe", "app.exe", "main.exe", "run.exe", "setup.exe", "win64.exe" };

        async void LoadPriorityPanel()
        {
            var body = prioBody;
            if (body == null) return;
            body.Children.Clear();
            var w = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
            w.Children.Add(Spinner(18));
            w.Children.Add(new TextBlock { Text = "  Ищем игры в Steam…", Foreground = Res("Mut"), VerticalAlignment = VerticalAlignment.Center });
            body.Children.Add(w);
            Dictionary<string, object> r;
            try { r = await Bridge.Run("prio-list", null, null); }
            catch (Exception ex)
            {
                body.Children.Clear();
                body.Children.Add(new TextBlock { Text = "Не удалось получить список: " + ex.Message, Foreground = Res("Bad"), TextWrapping = TextWrapping.Wrap });
                return;
            }
            if (body != prioBody) return;
            body.Children.Clear();
            var own = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "cs2.exe", "dota2.exe" };   // have their own settings
            var high = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var arr = J.Get(r, "high") as object[];
            if (arr != null) foreach (var o in arr) high.Add(Convert.ToString(o));
            var rows = new List<Tuple<string, string, bool>>();   // name, exe, high
            foreach (var g in J.A(r, "games"))
                if (!own.Contains(J.S(g, "exe"))) rows.Add(Tuple.Create(J.S(g, "name"), J.S(g, "exe"), high.Contains(J.S(g, "exe"))));
            foreach (var exe in high)
                if (!own.Contains(exe) && !rows.Any(x => string.Equals(x.Item2, exe, StringComparison.OrdinalIgnoreCase))) rows.Add(Tuple.Create(exe, exe, true));

            if (rows.Count == 0)
                body.Children.Add(new TextBlock { Text = "Других игр в Steam не найдено. Можно выбрать exe игры вручную.", Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6) });
            bool first = true;
            foreach (var row in rows.OrderBy(x => x.Item3 ? 0 : 1).ThenBy(x => x.Item1))
            {
                var g = new Grid { Margin = new Thickness(0, first ? 0 : 6, 0, 0) };
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var tl = new WrapPanel();
                tl.Children.Add(new TextBlock { Text = row.Item1, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 8, 0) });
                if (row.Item3) tl.Children.Add(Pill("высокий приоритет", "OkSoft", "Ok", null));
                t.Children.Add(tl);
                if (row.Item1 != row.Item2) t.Children.Add(new TextBlock { Text = row.Item2, FontSize = 13, Foreground = Res("Mut") });
                var b = Btn(row.Item3 ? "Убрать" : "Включить", row.Item3 ? "Btn" : "Primary");
                b.VerticalAlignment = VerticalAlignment.Center;
                string exe = row.Item2; bool on = row.Item3;
                b.Click += async (s, e) => await SetGamePriority(exe, !on);
                Grid.SetColumn(b, 1);
                g.Children.Add(t); g.Children.Add(b);
                body.Children.Add(g);
                first = false;
            }
            var pick = new Button { Content = "Выбрать exe игры вручную…", Style = St("Link"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
            pick.Click += async (s, e) =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Программа (*.exe)|*.exe", Title = "Выберите exe игры" };
                if (dlg.ShowDialog(this) != true) return;
                string name = System.IO.Path.GetFileName(dlg.FileName);
                if (GenericExe.Contains(name.ToLowerInvariant()) &&
                    !Ask("Слишком общее имя файла", "Высокий приоритет получат все программы с именем «" + name + "», а не только эта игра.", "Всё равно включить", "Отмена", true)) return;
                await SetGamePriority(name, true);
            };
            body.Children.Add(pick);
        }

        async Task SetGamePriority(string exe, bool high)
        {
            var ov = ShowOverlay(high ? "Включаем высокий приоритет" : "Убираем высокий приоритет");
            ov.Step.Text = exe; ov.Counter.Text = "";
            var lines = new List<Tuple<bool, string, string>>();
            string head;
            try
            {
                var r = await RunTool("", high ? "prio-set" : "prio-unset", new List<string> { exe }, lines, ov);
                undoCount = (int)J.N(r, "undoCount");
                head = J.N(r, "failed") > 0 ? "Не получилось" : (high ? "Готово: " + exe + " — высокий приоритет" : "Готово: приоритет " + exe + " обычный");
            }
            catch (Exception ex) { head = "Ошибка: " + ex.Message; }
            ov.Done(head, lines, high ? "Заработает со следующего запуска игры. Вернуть можно здесь же или в «Истории»." : "Заработает со следующего запуска игры.");
            if (cfg.Expert) LoadPriorityPanel();
        }

        /// Runs apply/undo; asks to close Steam first when some of the settings live in Steam's own files.
        async Task RunWithOverlay(string title, string cmd, List<string> ids)
        {
            var steam = items.Where(i => ids.Contains(i.Id) && J.B(i.Data, "needsSteamClosed")).Select(i => i.Id).ToList();
            string steamArg = steam.Count > 0 && cmd == "apply" ? await ChooseSteamAccount() : "";
            if (steamArg == null) return;
            await WithSteamClosed(steam.Count > 0, () => RunChange(title, cmd, ids, false, steamArg), async () =>
            {
                var rest = ids.Except(steam).ToList();
                if (rest.Count > 0) await RunChange(title, cmd, rest, false);
            });
        }

        /// One run with a modal progress panel and a per-item result list.
        async Task RunChange(string title, string cmd, List<string> ids, bool noRestorePoint, string steamArg = "")
        {
            var titles = items.ToDictionary(i => i.Id, i => i.Title);
            var ov = ShowOverlay(title);
            var results = new List<KeyValuePair<string, bool>>();
            var msgs = new Dictionary<string, string>();
            Dictionary<string, object> res = null;
            string fatal = null, noPoint = null;
            try
            {
                res = await Bridge.Run(cmd + steamArg + (noRestorePoint ? " -NoRestorePoint" : ""), ids, m =>
                {
                    string t = J.S(m, "t");
                    if (t == "progress") Dispatcher.BeginInvoke(new Action(() => ov.Progress(J.N(m, "i"), J.N(m, "n"), J.S(m, "text"))));
                    else if (t == "item") { results.Add(new KeyValuePair<string, bool>(J.S(m, "id"), J.B(m, "ok"))); msgs[J.S(m, "id")] = J.S(m, "msg"); }
                });
            }
            catch (Exception ex)
            {
                var known = ex as BridgeException;
                if (known != null && known.Code == "restorepoint")
                {
                    noPoint = ex.Message;
                }
                else fatal = ex.Message;
            }
            if (noPoint != null)
            {
                // ничего ещё не изменено: решает пользователь, а не программа
                ov.Finished = true;
                CloseOverlay();
                Telemetry.Error("restorepoint", noPoint);
                if (Ask("Windows не создала точку восстановления", noPoint + "\n\nПока ничего не изменено. Можно продолжить без неё: прежние значения Nolagi всё равно сохранит, и настройки можно будет вернуть в «Истории».", "Продолжить без точки", "Отмена", true))
                    await RunChange(title, cmd, ids, true, steamArg);
                return;
            }

            if (res != null)
            {
                undoCount = (int)J.N(res, "undoCount");
                foreach (var row in J.A(res, "actions"))
                {
                    var it = items.FirstOrDefault(i => i.Id == J.S(row, "id"));
                    if (it == null) continue;
                    it.Data = row; it.Selected = false;
                }
                if (cmd == "undo") cfg.Watched.RemoveAll(ids.Contains);   // вернули сами: это не сбой
                UpdateGuard();
                if (navSet.IsChecked == true) FillOptimize(false);
            }
            // what was asked vs what is now really on (state re-read from Windows)
            var lines = new List<Tuple<bool, string, string>>();
            var outcomes = new List<KeyValuePair<string, bool>>();
            var fresh = new Dictionary<string, Dictionary<string, object>>();
            if (res != null) foreach (var row in J.A(res, "actions")) fresh[J.S(row, "id")] = row;
            foreach (var id in ids)
            {
                if (fatal != null && !msgs.ContainsKey(id)) continue;
                string name = titles.ContainsKey(id) ? titles[id] : id;
                string msg = msgs.ContainsKey(id) ? msgs[id] : "Нет результата операции";
                Dictionary<string, object> row;
                fresh.TryGetValue(id, out row);
                bool ok = SettingResult.Confirmed(cmd, results.Any(r => r.Key == id && r.Value), row, ref msg);
                outcomes.Add(new KeyValuePair<string, bool>(id, ok));
                lines.Add(Tuple.Create(ok, name, msg));
            }
            if (outcomes.Count > 0)
            {
                cfg.RecordChanges(cmd, outcomes);
                historyWriteFailed = !cfg.Save();
                Telemetry.Send(cmd == "apply" ? "apply" : "rollback", outcomes);
            }
            var errs = lines.Where(x => !x.Item1 && x.Item3.Length > 0).Select(x => x.Item2 + ": " + x.Item3).ToList();
            if (fatal != null) errs.Insert(0, fatal);
            if (errs.Count > 0) Telemetry.Error(cmd, string.Join("\n", errs));

            int done = lines.Count(l => l.Item1);
            string head = fatal != null ? "Ошибка: " + fatal
                : done == lines.Count ? "Готово: " + Plural(done, "настройка включена", "настройки включены", "настроек включено") : "Включили " + done + " из " + lines.Count;
            string note = null, operation = J.S(res, "operationId");
            var next = new List<KeyValuePair<string, Action>>();
            if (res != null && done > 0)
            {
                note = RestartNote(outcomes.Where(o => o.Value).Select(o => o.Key).ToList());
                MarkUseful();
                string what = done == 1 ? lines.First(l => l.Item1).Item2 : Plural(done, "настройка", "настройки", "настроек") + " Nolagi";
                next.Add(new KeyValuePair<string, Action>("Проверить в игре", () => { StartLoop(what, "", operation); navMatch.IsChecked = true; }));
                if (operation.Length > 0) next.Add(new KeyValuePair<string, Action>("Вернуть", () => { var _ = ReturnOperation(operation); }));
            }
            var changed = new HashSet<string>(outcomes.Where(o => o.Value).Select(o => o.Key));
            if (homeHealth != null && homeHealth.Any(f => changed.Contains(J.S(f, "fix")))) homeHealth = null;   // исправленное не должно висеть находкой
            homeCheckStarted = false;   // «последнее изменение» на главной перечитается
            ov.Done(head, lines, note, next);
            StartHomeCheck();
        }

        // =================================================================== overlay

        class Overlay
        {
            public bool Finished;
            public TextBlock Title, Step, Counter, Wait;
            public ProgressBar Bar;
            public StackPanel Body;
            public FrameworkElement Spin;
            public MainWindow Win;

            public void Progress(double i, double n, string text)
            {
                n = Math.Max(n, 1);
                Step.Text = text;
                Counter.Text = Math.Min(i + 1, n) + " из " + n;
                AnimateBar(Bar, 100.0 * i / n);
            }

            public void Done(string head, List<Tuple<bool, string, string>> lines, string note, List<KeyValuePair<string, Action>> next = null)
            {
                Finished = true;
                Spin.Visibility = Visibility.Collapsed;
                Wait.Visibility = Visibility.Collapsed;
                Title.Margin = new Thickness(0);
                bool failed = head.StartsWith("Ошибка: ", StringComparison.Ordinal);
                Title.Text = failed ? "Не получилось" : head;
                Counter.Text = "";
                var list = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
                Step.Visibility = Counter.Visibility = Bar.Visibility = Visibility.Collapsed;
                if (failed)
                {
                    list.Children.Add(new TextBlock { Text = head.Substring("Ошибка: ".Length), TextWrapping = TextWrapping.Wrap, Foreground = Res("Bad") });
                }
                foreach (var l in lines)
                {
                    var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                    g.ColumnDefinitions.Add(new ColumnDefinition());
                    var ic = Glyph(l.Item1 ? "" : "", 14, l.Item1 ? "Ok" : "Bad");
                    ic.VerticalAlignment = VerticalAlignment.Top; ic.Margin = new Thickness(0, 2, 0, 0);
                    var sp = new StackPanel();
                    sp.Children.Add(new TextBlock { Text = l.Item2, TextWrapping = TextWrapping.Wrap });
                    if (!string.IsNullOrEmpty(l.Item3)) sp.Children.Add(new TextBlock { Text = l.Item3, FontSize = 13, Foreground = Res(l.Item1 ? "Mut" : "Bad"), TextWrapping = TextWrapping.Wrap });
                    Grid.SetColumn(sp, 1);
                    g.Children.Add(ic); g.Children.Add(sp);
                    list.Children.Add(g);
                }
                var sv = new ScrollViewer { Content = list, MaxHeight = 300, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                Body.Children.Add(sv);
                if (!string.IsNullOrEmpty(note))
                {
                    var n = new Border { Background = Res("AccSoft"), CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 12, 0, 0) };
                    n.Child = new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, FontSize = 13 };
                    Body.Children.Add(n);
                }
                var ok = Btn("Готово", "Primary"); ok.MinWidth = 110; ok.IsDefault = true;
                ok.Click += (s, e) => Win.CloseOverlay();
                var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
                if (next != null) foreach (var n in next)
                {
                    var act = n.Value;
                    var b = Btn(n.Key); b.Margin = new Thickness(0, 0, 8, 0);
                    b.Click += (s, e) => { Win.CloseOverlay(); act(); };
                    row.Children.Add(b);
                }
                row.Children.Add(ok);
                Body.Children.Add(row);
                ok.Focus();
            }
        }

        Overlay ShowOverlay(string title)
        {
            overlay = new Grid { Background = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)) };
            var ov = new Overlay { Win = this };
            var body = new StackPanel();
            var head = new DockPanel();
            ov.Spin = Spinner(26);
            head.Children.Add(ov.Spin);
            ov.Title = new TextBlock { Text = title + "…", FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            head.Children.Add(ov.Title);
            body.Children.Add(head);
            ov.Wait = new TextBlock { Text = "Обычно до минуты. Не закрывайте программу.", Foreground = Res("Mut"), FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 14) };
            body.Children.Add(ov.Wait);
            var stepLine = new Grid();
            stepLine.ColumnDefinitions.Add(new ColumnDefinition());
            stepLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ov.Step = new TextBlock { Text = "Запускаю…", TextTrimming = TextTrimming.CharacterEllipsis };
            ov.Counter = new TextBlock { Foreground = Res("Mut"), Margin = new Thickness(12, 0, 0, 0) };
            Grid.SetColumn(ov.Counter, 1);
            stepLine.Children.Add(ov.Step); stepLine.Children.Add(ov.Counter);
            body.Children.Add(stepLine);
            ov.Bar = new ProgressBar { Style = St("Bar"), Maximum = 100, Margin = new Thickness(0, 8, 0, 0) };
            body.Children.Add(ov.Bar);
            ov.Body = body;
            var card = Card(body, new Thickness(26, 22, 26, 22));
            card.Width = 520; card.HorizontalAlignment = HorizontalAlignment.Center; card.VerticalAlignment = VerticalAlignment.Center;
            card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 30, ShadowDepth = 4, Opacity = 0.25 };
            overlay.Children.Add(card);
            root.Children.Add(overlay);
            currentOv = ov;
            FadeIn(overlay, 200);
            return ov;
        }

        void CloseOverlay()
        {
            if (overlay != null) root.Children.Remove(overlay);
            overlay = null;
            if (navPc != null && navPc.IsChecked == true) ShowMyPc();
        }

        Overlay currentOv;
        bool Busy { get { return currentOv != null && !currentOv.Finished; } }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (!Busy && HideToTrayInstead()) { e.Cancel = true; return; }
            if (Busy)
            {
                if (!sessionEnding && !Ask("Nolagi ещё работает", "Если закрыть программу сейчас, часть настроек может остаться неприменённой.", "Закрыть", "Подождать", true)) e.Cancel = true;
            }
            base.OnClosing(e);
            if (!e.Cancel) { StopFpsAny(); StopMatch(); ShutdownGameMode(); }
            else reallyExit = false;
            if (!e.Cancel) InstallStagedOnExit();
            if (!e.Cancel && mon != null) { if (monTimer != null) monTimer.Stop(); mon.Dispose(); mon = null; }   // nvidia-smi не должен остаться жить
        }

    }
}
