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
        public const string Version = "2.2.2";

        /// Тестовая сборка (nolagi-dev.exe) живёт в своих папках и не трогает установленную программу.
        public static readonly bool Dev = System.IO.Path.GetFileName(Assembly.GetExecutingAssembly().Location).IndexOf("-dev", StringComparison.OrdinalIgnoreCase) >= 0;
        public static readonly string DataName = Dev ? "Nolagi-dev" : "Nolagi";

        public static ResourceDictionary Theme(bool dark)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Theme.xaml"))
            {
                if (!dark) return (ResourceDictionary)XamlReader.Load(stream);
                var doc = new System.Xml.XmlDocument();
                doc.Load(stream);
                var colors = new Dictionary<string, string> {
                    { "Bg", "#10151D" }, { "Card", "#1B2330" }, { "Line", "#3D4B60" },
                    { "Txt", "#F1F5FB" }, { "Mut", "#B5C2D5" }, { "Acc", "#84C8FF" },
                    { "AccSoft", "#183952" }, { "Ok", "#88E5AD" }, { "OkSoft", "#16382E" },
                    { "Bad", "#FFA097" }, { "BadSoft", "#49272C" }, { "Warn", "#FFD189" }, { "WarnSoft", "#433321" }, { "Thumb", "#4A5A72" }
                };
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
            if (args.Contains("/finish-update")) { Updater.Finish(args); return; }
            if (args.Contains("/uninstall")) { Install.Uninstall(args.Contains("/quiet")); return; }
            if (Install.EnsureInstalled(args)) return;   // copied to Program Files and started from there

            // одна копия: вторая (ярлык, пока Nolagi в трее) просто показывает окно первой
            bool tray = args.Contains("/tray"), first;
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
            Updater.BeginStartup();
            app.Resources = Theme(Settings.Load().Dark);
            app.Run(new MainWindow(tray));
            Updater.ClosedEarly();
            GC.KeepAlive(single);
        }
    }

    /// One tweak row in «Настройки».
    class ActionItem
    {
        public Dictionary<string, object> Data;
        public CheckBox Check;
        public Border Row;
        public TextBlock Badge;
        public Border BadgeBox;
        public List<UIElement> Advice = new List<UIElement>();   // «рекомендуем» и почему: у включённых настроек уже не нужны
        public string Id { get { return J.S(Data, "id"); } }
        public string Title { get { return J.S(Data, "title"); } }
        public string Group { get { return J.S(Data, "group"); } }
        public string Status { get { return J.S(Data, "status"); } }
        public bool Applied { get { return Status == "applied"; } }
        public bool Manual { get { return Status == "manual"; } }        // меняет только сам пользователь в Параметрах Windows
        public bool Fits { get { return Status != "notfit" && !Manual; } }
        // only changes Nolagi itself recorded can be rolled back one by one
        public bool Undoable { get { return J.B(Data, "undoable"); } }
    }

    class GroupBox2
    {
        public string Name;
        public CheckBox Check;
        public TextBlock Count;
        public StackPanel Panel;
        public List<ActionItem> Items = new List<ActionItem>();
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
        List<GroupBox2> groups = new List<GroupBox2>();
        int undoCount;

        public MainWindow(bool hidden)
        {
            Title = "Nolagi";
            Width = 1240; Height = Math.Max(600, Math.Min(800, SystemParameters.WorkArea.Height)); MinWidth = 900; MinHeight = 600;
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
            var t = new TextBlock { Text = text, FontSize = size, Foreground = Res(color), TextWrapping = TextWrapping.Wrap };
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
            rt.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever });
            return e;
        }

        static void FadeIn(UIElement el, double ms = 250)
        {
            el.Opacity = 0;
            el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(ms)));
        }

        // =================================================================== start / scan

        async Task Start()
        {
            BeginUpdateSearch();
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
                reallyExit = true;   // настоящий выход, не в трей
                Close();
                return;
            }
            await FinishScanSteps();
            hw = J.O(res, "hw");
            Telemetry.Hw = hw;
            undoCount = (int)J.N(res, "undoCount");
            BuildItems(J.A(res, "actions"));
            legacyChanges = J.O(res, "legacy");
            myths = J.A(res, "myths");
            await Task.Delay(400);
            root.Children.Remove(scanScreen);
            BuildShell();
            InitFpsAny();
            InitGameMode();
            InitMatch();
            if (IsLoaded && res.ContainsKey("undoCount")) Updater.ConfirmStartup();
            if (availableUpdate != null && bannerHost.Children.Count == 0) ShowUpdateBanner(availableUpdate);
            StartGuard(AnnounceUpdate());   // два уведомления подряд не показываем: сбившиеся настройки видны на главной
            if (navPc.IsChecked == true && (drifted.Count > 0 || cfg.NewsFrom != null)) ShowMyPc();
            if (!neverShown) { AskConsentOnce(); StartHomeCheck(); }   // при запуске в трей окно не показывается — спросим в следующий раз
            Telemetry.Send("start", null);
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
            var col = new StackPanel { Width = 420, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var logo = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) };
            logo.Children.Add(LogoMark(40));
            logo.Children.Add(new TextBlock { Text = "  Nolagi", FontSize = 30, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            col.Children.Add(logo);
            col.Children.Add(new TextBlock { Text = "Проверяю ваш компьютер…", FontSize = 16, Foreground = Res("Mut"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 24) });

            var list = new StackPanel();
            string[] names = { "Процессор и память", "Видеокарта и драйвер", "Диски и сеть", "Steam, CS2 и Dota 2", "Текущие настройки Windows" };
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
            scanDetail = new TextBlock { FontSize = 12, Foreground = Res("Mut"), HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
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
            AnimateBar(scanBar, Math.Max(scanBar.Value, idx * 18 + 4));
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
                if (scanActive == scanKeys.Count - 1) AnimateBar(scanBar, 76 + 22 * i / n);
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
            b.BeginAnimation(RangeBase.ValueProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(350)) { EasingFunction = new QuadraticEase() });
        }

        // =================================================================== shell

        void BuildShell()
        {
            shell = new Grid();
            shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(232) });
            shell.ColumnDefinitions.Add(new ColumnDefinition());

            var nav = new StackPanel { Margin = new Thickness(12, 16, 8, 16) };
            var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 18) };
            brand.Children.Add(LogoMark(26));
            brand.Children.Add(new TextBlock { Text = "  Nolagi", FontSize = 18, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            brand.Children.Add(new TextBlock { Text = "  " + App.Version, FontSize = 12, Foreground = Res("Mut"), VerticalAlignment = VerticalAlignment.Center });
            nav.Children.Add(brand);
            navPc = NavItem("", "Главная", ShowMyPc);
            navAdvisor = NavItem("\uE897", "Помощник", ShowAdvisor);
            navSet = NavItem("\uE9E9", "Настройки", ShowSettings);
            navClean = NavItem("", "Чистка", ShowClean);
            navStart = NavItem("", "Автозагрузка", ShowStartup);
            navUndo = NavItem("", "Откат", ShowUndo);
            navCheck = NavItem("", "Проверка", ShowCheck);
            navApps = NavItem("", "Приложения", ShowApps);
            navFps = NavItem("\uE916", "Замер FPS", ShowFps);
            navFeedback = NavItem("", "Написать автору", ShowFeedback);
            navMon = NavItem("", "Мониторинг", ShowMonitor);
            navMon.Unchecked += (s, e) => StopMonitor();
            navGame = NavItem("", "Игровой режим", ShowGameMode);
            navGame.Unchecked += (s, e) => gmStatus = null;
            navMatch = NavItem("\uE9D2", "Разбор матча", ShowMatch);
            navMatch.Unchecked += (s, e) => matchStatus = null;
            navPrefs = NavItem("\uE713", "Параметры Nolagi", ShowPrefs);
            Action<string, RadioButton[]> group = (caption, list) =>
            {
                if (caption != null) nav.Children.Add(new TextBlock { Text = caption, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Res("Mut"), Margin = new Thickness(14, 14, 0, 4) });
                foreach (var n in list) nav.Children.Add(n);
            };
            group(null, new[] { navPc, navAdvisor });
            group("Игры", new[] { navSet, navGame, navMatch, navFps, navMon });
            group("Компьютер", new[] { navCheck, navClean, navApps, navStart });
            nav.Children.Add(new Border { Height = 1, Background = Res("Line"), Margin = new Thickness(12, 12, 12, 8) });
            group(null, new[] { navUndo, navPrefs, navFeedback });
            shell.Children.Add(new ScrollViewer { Content = nav, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });

            var right = new Grid { Margin = new Thickness(8, 16, 16, 16) };
            right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            right.RowDefinitions.Add(new RowDefinition());
            bannerHost = new StackPanel();
            right.Children.Add(bannerHost);
            page = new ContentControl();
            Grid.SetRow(page, 1);
            right.Children.Add(page);
            Grid.SetColumn(right, 1);
            shell.Children.Add(right);
            root.Children.Add(shell);
            FadeIn(shell, 300);
            navPc.IsChecked = true;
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
            initialSearch = CheckUpdates();
            updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
            updateTimer.Tick += async (sender, args) => await CheckUpdates();
            updateTimer.Start();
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
            var ov = ShowOverlay("Обновляю Nolagi до " + J.S(rel, "version"));
            ov.Wait.Text = "Скачиваю новую версию с сервера. Программа перезапустится сама.";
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
            ov.Step.Text = "Перезапускаю…";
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
                tx.Children.Add(new TextBlock { Text = "Сообщение от автора", FontSize = 12, Foreground = Res(warn ? "Warn" : "Acc"), FontWeight = FontWeights.SemiBold });
                tx.Children.Add(new TextBlock { Text = J.S(a, "text"), TextWrapping = TextWrapping.Wrap });
                var close = new Button { Content = "Понятно", Style = St("Link"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 0, 0, 0) };
                var item = a;
                Grid.SetColumn(tx, 1); Grid.SetColumn(close, 2);
                g.Children.Add(ic); g.Children.Add(tx); g.Children.Add(close);
                var card = new Border { Background = Res(warn ? "WarnSoft" : "AccSoft"), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 12, 12), MaxWidth = 868, HorizontalAlignment = HorizontalAlignment.Left, Child = g };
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

        const string DiagWhat = "В отчёт попадут: какие настройки сейчас включены и что осталось в журнале отката; ошибки видеодрайвера, железа и дисков из журнала Windows за 7 дней; 10-секундный замер задержек драйверов (DPC); память, подкачка, план питания, автозагрузка и запущенные программы-оптимизаторы. Имя пользователя и компьютера вырезаются, файлы и пароли не читаются. Сервер видит ваш IP-адрес.";

        static List<string> StrList(object v)
        {
            var l = new List<string>();
            var en = v as System.Collections.IEnumerable;
            if (en != null && !(v is string)) foreach (var x in en) if (x != null) l.Add(x.ToString());
            return l;
        }

        /// Collects the report under the overlay and sends it. Item1 = report number (0 = failed), Item3 = error text.
        async Task<Tuple<int, Dictionary<string, object>, string>> CollectAndSendDiag(Overlay ov, string note)
        {
            Dictionary<string, object> rep = null;
            try { rep = J.O(await RunTool("", "diag", null, null, ov), "report"); }
            catch (Exception ex) { return Tuple.Create(0, rep, "Не удалось собрать отчёт: " + ex.Message); }
            if (rep == null) return Tuple.Create(0, rep, "Не удалось собрать отчёт.");
            ov.Step.Text = "Отправляю отчёт автору…"; ov.Counter.Text = "";
            try { return Tuple.Create(await Telemetry.Diag(note, rep), rep, (string)null); }
            catch { return Tuple.Create(0, rep, "Не получилось отправить — проверьте интернет и попробуйте ещё раз."); }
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
            if (risky > 0) sb.Append("Сейчас включено настроек «на свой риск»: " + risky + ". Если фризы появились после Nolagi, начните с них: «Настройки» → вкладка «На свой риск» → отметьте включённые → «Откатить», затем перезагрузите ПК.");
            if (hints.Count > 0)
            {
                if (sb.Length > 0) sb.Append("\n\n");
                sb.Append("Что ещё заметно:\n• " + string.Join("\n• ", hints.Select(h => h.Length > 180 ? h.Substring(0, 180) + "…" : h)));
            }
            return sb.ToString();
        }

        async Task SendDiagFromCheck()
        {
            if (!Ask("Отправить отчёт о проблеме?", "Займёт около минуты. Лучше запускать, когда проблема есть прямо сейчас, игру можно свернуть.\n\n" + DiagWhat, "Отправить отчёт")) return;
            var ov = ShowOverlay("Отчёт о проблеме");
            ov.Step.Text = "Собираю…"; ov.Counter.Text = "";
            var r = await CollectAndSendDiag(ov, "");
            string advice = DiagAdvice(r.Item2);
            if (r.Item1 > 0) ov.Done("Отчёт №" + r.Item1 + " отправлен", new List<Tuple<bool, string, string>>(), "Автор увидит его в своей панели. Если хотите что-то добавить — напишите на вкладке «Написать автору» и укажите номер " + r.Item1 + "." + (advice.Length > 0 ? "\n\n" + advice : ""));
            else ov.Done("Отчёт не отправлен", new List<Tuple<bool, string, string>> { Tuple.Create(false, r.Item3, "") }, advice);
        }

        // =================================================================== Написать автору

        void ShowFeedback()
        {
            var sp = new StackPanel { MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
            var box = new TextBox { Style = St("Search"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 160, MaxLength = 4000, VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var hint = new TextBlock { Text = "Что понравилось, что сломалось, какую настройку добавить…", Foreground = Res("Mut"), IsHitTestVisible = false, Margin = new Thickness(12, 8, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            box.TextChanged += (s, e) => hint.Visibility = box.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
            var area = new Grid();
            area.Children.Add(box); area.Children.Add(hint);
            var c = new StackPanel();
            c.Children.Add(area);
            var status = new TextBlock { Foreground = Res("Mut"), Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap };
            var attach = new CheckBox { Style = St("Chk"), Margin = new Thickness(0, 12, 0, 0) };
            attach.Content = new TextBlock { Text = "Приложить отчёт о проблеме — если есть фризы, вылеты или что-то не откатилось. Около минуты.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 0, 0, 0), FontSize = 13, MaxWidth = 540 };
            attach.ToolTip = DiagWhat;
            var send = Btn("Отправить", "Primary"); send.HorizontalAlignment = HorizontalAlignment.Left; send.Margin = new Thickness(0, 12, 0, 0);
            send.Click += async (s, e) =>
            {
                string text = (box.Text ?? "").Trim();
                if (text.Length < 3) { status.Text = "Напишите хотя бы пару слов."; status.Foreground = Res("Bad"); return; }
                send.IsEnabled = false; status.Foreground = Res("Mut"); status.Text = "Отправляю…";
                if (attach.IsChecked == true)
                {
                    // отчёт идёт первым, сообщение ссылается на его номер
                    var ov = ShowOverlay("Отправляю сообщение с отчётом");
                    ov.Step.Text = "Собираю…"; ov.Counter.Text = "";
                    var r = await CollectAndSendDiag(ov, text);
                    if (r.Item1 > 0)
                    {
                        try { await Telemetry.Feedback(text, r.Item1); } catch { }
                        box.Text = ""; attach.IsChecked = false;
                        status.Foreground = Res("Ok"); status.Text = "✓ Отправлено вместе с отчётом №" + r.Item1 + ". Спасибо!";
                        ov.Done("Отправлено, отчёт №" + r.Item1, new List<Tuple<bool, string, string>>(), DiagAdvice(r.Item2));
                    }
                    else
                    {
                        status.Foreground = Res("Bad"); status.Text = r.Item3;
                        ov.Done("Не отправлено", new List<Tuple<bool, string, string>> { Tuple.Create(false, r.Item3, "") }, "Можно снять галочку «Приложить отчёт» и отправить только сообщение.");
                    }
                    send.IsEnabled = true;
                    return;
                }
                try
                {
                    await Telemetry.Feedback(text);
                    box.Text = ""; status.Foreground = Res("Ok"); status.Text = "✓ Отправлено. Спасибо! Автор прочитает сообщение в своей панели.";
                }
                catch { status.Foreground = Res("Bad"); status.Text = "Не получилось отправить — проверьте интернет и попробуйте ещё раз."; }
                send.IsEnabled = true;
            };
            c.Children.Add(attach);
            c.Children.Add(send);
            c.Children.Add(status);
            sp.Children.Add(Card(c));
            sp.Children.Add(new TextBlock { Text = "Вместе с сообщением отправляются ваш ник (" + (string.IsNullOrEmpty(cfg.Nick) ? "без ника" : cfg.Nick) + ") и версия программы.", FontSize = 12.5, Foreground = Res("Mut"), Margin = new Thickness(4, 10, 0, 0), TextWrapping = TextWrapping.Wrap });

            var stats = Btn("Ник и статистика — в «Параметрах Nolagi»", "Link");
            stats.HorizontalAlignment = HorizontalAlignment.Left; stats.Margin = new Thickness(4, 12, 0, 0);
            stats.Click += (s, e) => navPrefs.IsChecked = true;
            sp.Children.Add(stats);
            SetPage(PageFrame("Написать автору", "Сообщение придёт автору Nolagi.", sp));
        }

        RadioButton NavItem(string glyph, string text, Action show)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(Glyph(glyph, 16));
            sp.Children.Add(new TextBlock { Text = "   " + text, VerticalAlignment = VerticalAlignment.Center });
            var rb = Named(new RadioButton { Content = sp, Style = St("Nav"), GroupName = "nav" }, text);
            rb.Checked += (s, e) => show();
            return rb;
        }

        void SetPage(UIElement content)
        {
            page.Content = content;
            FadeIn(content, 180);
        }

        static Grid PageFrame(string title, string subtitle, UIElement body, UIElement bottom = null)
        {
            var g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition());
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var head = new StackPanel { Margin = new Thickness(4, 0, 0, 14) };
            head.Children.Add(new TextBlock { Text = title, FontSize = 26, FontWeight = FontWeights.SemiBold });
            if (!string.IsNullOrEmpty(subtitle)) head.Children.Add(new TextBlock { Text = subtitle, FontSize = 14, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            g.Children.Add(head);
            Grid.SetRow((UIElement)body, 1); g.Children.Add(body);
            if (bottom != null) { Grid.SetRow(bottom, 2); g.Children.Add(bottom); }
            return g;
        }

        static string Clean(string s)
        {
            return (s ?? "").Replace("(R)", "").Replace("(TM)", "").Replace(" 6-Core Processor", "").Replace(" 8-Core Processor", "").Replace("NVIDIA GeForce ", "GeForce ").Trim();
        }

        // =================================================================== Настройки

        TextBox search;
        TextBlock selInfo;
        string selAllNote = "";
        Button applyBtn, undoSelBtn, clearBtn;
        Grid settingsPage;
        StackPanel settingsList;
        ScrollViewer settingsScroll;

        // big sections on top of «Настройки»; small groups from actions.json are mapped into them
        static readonly string[] Sections = { "Игры", "Видеокарта", "Производительность", "Система", "Приватность и ИИ", "На свой риск" };
        const string RiskSection = "На свой риск";
        const string SuggestedFilter = "Рекомендации", PartialFilter = "Частично", UndoFilter = "Можно откатить";
        static bool IsStateFilter(string key) { return key == SuggestedFilter || key == PartialFilter || key == UndoFilter; }
        string curSection = "";                       // "" = all
        Dictionary<string, Button> sectionTabs = new Dictionary<string, Button>();
        List<Dictionary<string, object>> myths = new List<Dictionary<string, object>>();
        UIElement mythPanel;
        UIElement prioPanel;
        StackPanel prioBody;

        // generic exe names: IFEO applies to every program with this file name
        static readonly string[] GenericExe = { "game.exe", "launcher.exe", "start.exe", "play.exe", "client.exe", "app.exe", "main.exe", "run.exe", "setup.exe", "win64.exe" };

        async void LoadPriorityPanel()
        {
            var body = prioBody;
            if (body == null) return;
            body.Children.Clear();
            var w = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
            w.Children.Add(Spinner(18));
            w.Children.Add(new TextBlock { Text = "  Ищу игры в Steam…", Foreground = Res("Mut"), VerticalAlignment = VerticalAlignment.Center });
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
                if (row.Item1 != row.Item2) t.Children.Add(new TextBlock { Text = row.Item2, FontSize = 12.5, Foreground = Res("Mut") });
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
            var ov = ShowOverlay(high ? "Включаю высокий приоритет" : "Убираю высокий приоритет");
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
            ov.Done(head, lines, high ? "Действует со следующего запуска игры. Отменить — здесь же или во вкладке «Откат»." : "Действует со следующего запуска игры.");
            if (cfg.Expert) LoadPriorityPanel();
        }

        static string SectionOf(string group)
        {
            switch (group)
            {
                case "CS2": case "Dota 2": case "Игровой режим": case "Ввод": return "Игры";
                case "Видеокарта": case "Графика": case "Работа": return "Видеокарта";
                case "Питание": case "Планировщик": case "Сеть": case "Исправления": return "Производительность";
                case "Конфиденциальность": case "ИИ": return "Приватность и ИИ";
                case "На свой риск": return RiskSection;
                default: return "Система";            // Фон, Службы и задачи, Обновления, Удобство and anything new
            }
        }

        void BuildItems(List<Dictionary<string, object>> rows)
        {
            items.Clear(); groups.Clear();
            foreach (var r in rows)
            {
                var it = new ActionItem { Data = r };
                items.Add(it);
                var g = groups.FirstOrDefault(x => x.Name == it.Group);
                if (g == null) { g = new GroupBox2 { Name = it.Group }; groups.Add(g); }
                g.Items.Add(it);
            }
            // keep file order inside a section, sections in the fixed order
            var ordered = groups.Select((g, i) => new { g, i }).OrderBy(x => Array.IndexOf(Sections, SectionOf(x.g.Name))).ThenBy(x => x.i).Select(x => x.g).ToList();
            groups.Clear(); groups.AddRange(ordered);
            settingsPage = null;
        }

        void ShowSettings()
        {
            if (settingsPage == null) settingsPage = BuildSettingsPage();
            RefreshSelection();
            SetPage(settingsPage);
        }

        Grid BuildSettingsPage()
        {
            settingsList = new StackPanel();
            foreach (var g in groups)
            {
                var gp = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
                var head = new Grid { Margin = new Thickness(4, 0, 0, 8) };
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                head.ColumnDefinitions.Add(new ColumnDefinition());
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var gc = new CheckBox { Style = St("Chk"), IsThreeState = false, ToolTip = "Отметить рекомендации категории" };
                var gname = new TextBlock { Text = g.Name, FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                var cnt = new TextBlock { FontSize = 13, Foreground = Res("Mut"), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(gname, 1); Grid.SetColumn(cnt, 2);
                head.Children.Add(gc); head.Children.Add(gname); head.Children.Add(cnt);
                var grp = g;
                gc.Click += (s, e) =>
                {
                    var safe = VisibleEnabled(grp).Where(CanSelectRecommendation).ToList();
                    bool on = safe.Any(it => it.Check.IsChecked != true);
                    if (on) foreach (var it in safe) it.Check.IsChecked = true;
                    else foreach (var it in safe) it.Check.IsChecked = false;
                    RefreshSelection();
                };
                g.Check = gc; g.Count = cnt;
                gp.Children.Add(head);

                var cardList = new StackPanel();
                for (int i = 0; i < g.Items.Count; i++)
                {
                    var row = BuildRow(g.Items[i]);
                    if (i > 0) row.BorderThickness = new Thickness(0, 1, 0, 0);
                    cardList.Children.Add(row);
                }
                var card = new Border { Background = Res("Card"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = cardList, ClipToBounds = true };
                gp.Children.Add(card);
                g.Panel = gp;
                settingsList.Children.Add(gp);
            }

            // myths: read-only cards at the end of «На свой риск»
            if (myths.Count > 0)
            {
                var mp = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
                var mh = new StackPanel { Margin = new Thickness(4, 0, 0, 8) };
                mh.Children.Add(new TextBlock { Text = "Мифы", FontSize = 18, FontWeight = FontWeights.SemiBold });
                mh.Children.Add(new TextBlock { Text = "Популярные «ускорения», которые не работают или вредят. Nolagi их не включает — здесь только объяснение почему.", FontSize = 12.5, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap });
                mp.Children.Add(mh);
                var ml = new StackPanel();
                for (int i = 0; i < myths.Count; i++)
                {
                    var m = myths[i];
                    var t = new StackPanel();
                    var tl = new WrapPanel();
                    tl.Children.Add(Pill("миф", "Bg", "Mut", null));
                    tl.Children.Add(new TextBlock { Text = J.S(m, "title"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
                    t.Children.Add(tl);
                    if (J.S(m, "what").Length > 0) t.Children.Add(new TextBlock { Text = J.S(m, "what"), FontSize = 13, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
                    if (J.S(m, "effect").Length > 0) t.Children.Add(new TextBlock { Text = "На деле: " + J.S(m, "effect"), FontSize = 12.5, Foreground = Res("Txt"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
                    ml.Children.Add(new Border { Padding = new Thickness(16, 11, 16, 11), BorderBrush = Res("Line"), BorderThickness = new Thickness(0, i == 0 ? 0 : 1, 0, 0), Child = t });
                }
                mp.Children.Add(new Border { Background = Res("Card"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = ml });
                mythPanel = mp;
                settingsList.Children.Add(mp);
            }
            else mythPanel = null;

            // «Высокий приоритет для других игр» — right after the last group of «Игры»
            var pp = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
            var ph = new StackPanel { Margin = new Thickness(4, 0, 0, 8) };
            ph.Children.Add(new TextBlock { Text = "Высокий приоритет для других игр", FontSize = 18, FontWeight = FontWeights.SemiBold });
            ph.Children.Add(new TextBlock { Text = "Windows будет повышать приоритет игры при запуске. На загруженном процессоре это может помешать звуку, голосовой связи или записи. Проверьте одну игру и сравните 1% low. Для CS2 и Dota 2 используйте настройки выше.", FontSize = 12.5, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap });
            pp.Children.Add(ph);
            prioBody = new StackPanel();
            pp.Children.Add(new Border { Background = Res("Card"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 10, 16, 12), Child = prioBody });
            prioPanel = pp;
            int lastGames = -1;
            for (int i = 0; i < groups.Count; i++) if (SectionOf(groups[i].Name) == "Игры") lastGames = settingsList.Children.IndexOf(groups[i].Panel);
            if (lastGames >= 0) settingsList.Children.Insert(lastGames + 1, pp);
            else settingsList.Children.Insert(0, pp);
            if (cfg.Expert) LoadPriorityPanel();

            // section tabs: «Все» + one per section that has settings
            sectionTabs.Clear();
            var tabs = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
            var states = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            foreach (var sec in new[] { "" }.Concat(Sections).Concat(new[] { SuggestedFilter, PartialFilter, UndoFilter }))
            {
                string s0 = sec;
                if (s0.Length > 0 && !IsStateFilter(s0) && !groups.Any(g => SectionOf(g.Name) == s0)) continue;
                var b = Btn(s0.Length == 0 ? "Все" : s0);
                b.Margin = new Thickness(0, 0, 4, 6); b.Padding = new Thickness(9, 4, 9, 4); b.FontSize = 12.5;
                b.Click += (s, e) => { curSection = s0; search.Text = ""; ApplyFilter(); };
                sectionTabs[s0] = b;
                (IsStateFilter(s0) ? states : tabs).Children.Add(b);
            }
            var expert = new CheckBox { Style = St("Chk"), IsChecked = cfg.Expert, Margin = new Thickness(0) };
            expert.Content = T("  Экспертный режим", 13);
            expert.ToolTip = "Показывает настройки, которые требуют ручного тестирования. Откат доступен в обоих режимах.";
            expert.Click += (sender, args) =>
            {
                cfg.Expert = expert.IsChecked == true;
                if (!cfg.Save()) { cfg.Expert = !cfg.Expert; expert.IsChecked = cfg.Expert; Tell("Не удалось сохранить режим"); return; }
                if (cfg.Expert) LoadPriorityPanel();
                if (!cfg.Expert) foreach (var it in items.Where(IsRisky)) it.Check.IsChecked = false;
                curSection = "";
                UpdateGroupCounts();
                ApplyFilter();
            };
            UpdateGroupCounts();

            var sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = settingsList, Padding = new Thickness(0, 0, 8, 0) };
            settingsScroll = sv;

            // top bar: search + select all
            var top = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
            top.ColumnDefinitions.Add(new ColumnDefinition());
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            search = Named(new TextBox { Style = St("Search"), ToolTip = "Поиск по названию" }, "Поиск настройки");
            var hint = new TextBlock { Text = "Поиск настройки…", Foreground = Res("Mut"), IsHitTestVisible = false, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            search.TextChanged += (s, e) => { hint.Visibility = search.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible; ApplyFilter(); };
            top.Children.Add(search); top.Children.Add(hint);
            Grid.SetColumn(expert, 2);
            top.Children.Add(expert);
            var stateRow = new DockPanel { Margin = new Thickness(0, 0, 8, 8) };
            var selAll = new Button { Content = "Отметить рекомендации", Style = St("Link"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 6) };
            selAll.ToolTip = "Отмечает рекомендации среди настроек, которые сейчас на экране";
            selAll.Click += (s, e) =>
            {
                var matches = items.Where(it => it.Row.Visibility == Visibility.Visible && CanSelectRecommendation(it)).ToList();
                foreach (var it in matches) it.Check.IsChecked = true;
                selAllNote = matches.Count == 0 ? "Здесь нет новых рекомендаций." : "";
                RefreshSelection();
            };
            DockPanel.SetDock(selAll, Dock.Right);
            stateRow.Children.Add(selAll); stateRow.Children.Add(states);

            // bottom bar: selection summary + actions
            var bottom = new Border { Background = Res("Card"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 10, 10, 10), Margin = new Thickness(0, 12, 8, 0) };
            var bg = new Grid();
            bg.ColumnDefinitions.Add(new ColumnDefinition());
            bg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            selInfo = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 12, 0) };
            var btns = new StackPanel { Orientation = Orientation.Horizontal };
            clearBtn = Btn("Снять выбор");
            clearBtn.Click += (s, e) => { foreach (var it in items) it.Check.IsChecked = false; RefreshSelection(); };
            undoSelBtn = Btn("Откатить", "Danger");
            undoSelBtn.Margin = new Thickness(8, 0, 0, 0);
            undoSelBtn.Click += async (s, e) => await UndoSelected();
            applyBtn = Btn("Применить", "Primary");
            applyBtn.Margin = new Thickness(8, 0, 0, 0);
            applyBtn.Click += async (s, e) => await ApplySelected();
            btns.Children.Add(clearBtn); btns.Children.Add(undoSelBtn); btns.Children.Add(applyBtn);
            Grid.SetColumn(btns, 1);
            bg.Children.Add(selInfo); bg.Children.Add(btns);
            bottom.Child = bg;

            var body = new Grid();
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.RowDefinitions.Add(new RowDefinition());
            body.Children.Add(top);
            Grid.SetRow(tabs, 1); body.Children.Add(tabs);
            Grid.SetRow(stateRow, 2); body.Children.Add(stateRow);
            Grid.SetRow(sv, 3); body.Children.Add(sv);
            ApplyFilter();
            return PageFrame("Настройки", "Отметьте нужное и нажмите «Применить». Пометка «рекомендуем» — то, что подходит именно этому ПК.", body, bottom);
        }

        static bool IsRisky(ActionItem it)
        {
            return J.B(it.Data, "danger") || J.B(it.Data, "expert") || J.S(it.Data, "risk") != "low";
        }

        static bool CanSelectRecommendation(ActionItem it)
        {
            return it.Fits && !it.Applied && J.B(it.Data, "recommended") && !IsRisky(it);
        }

        bool ConfirmRiskySelection(ActionItem it)
        {
            if (!CanApply(it) || !IsRisky(it)) return true;
            string details = string.Join("\n\n", new[] { J.S(it.Data, "effect"), J.S(it.Data, "note") }.Where(s => s.Length > 0));
            return Ask(it.Title, details + "\n\nПрименяйте такие настройки по одной и проверяйте игру после каждой.", "Отметить", "Отмена", true);
        }

        Border BuildRow(ActionItem it)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var chk = Named(new CheckBox { Style = St("Chk"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) }, it.Title);
            chk.Checked += (s, e) => RefreshSelection();
            chk.Unchecked += (s, e) => RefreshSelection();
            chk.Click += (s, e) => { if (chk.IsChecked == true && !ConfirmRiskySelection(it)) chk.IsChecked = false; };
            it.Check = chk;

            var text = new StackPanel();
            var titleLine = new WrapPanel();
            titleLine.Children.Add(new TextBlock { Text = it.Title, FontSize = 14.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 8, 0), TextWrapping = TextWrapping.Wrap });
            it.Advice.Clear();
            if (J.B(it.Data, "recommended") && it.Fits) { var pill = Pill("рекомендуем", "AccSoft", "Acc", null); it.Advice.Add(pill); titleLine.Children.Add(pill); }
            if (IsRisky(it)) titleLine.Children.Add(Pill(J.B(it.Data, "danger") ? "на свой риск" : "ручная проверка", "WarnSoft", "Warn", J.S(it.Data, "note")));
            text.Children.Add(titleLine);
            string reason = J.S(it.Data, "reason");
            if (it.Fits && reason.Length > 0 && reason != "по желанию" && reason != "требует ручного выбора")
            {
                var why = T(char.ToUpper(reason[0]) + reason.Substring(1) + (reason.EndsWith(".") ? "" : "."), 13, J.B(it.Data, "recommended") ? "Acc" : "Warn");
                it.Advice.Add(why); text.Children.Add(why);
            }
            string what = J.S(it.Data, "what");
            if (what.Length > 0) text.Children.Add(new TextBlock { Text = what, Foreground = Res("Mut"), FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
            string eff = J.S(it.Data, "effect");
            if (eff.Length > 0) text.Children.Add(new TextBlock { Text = "Что даст: " + eff, Foreground = Res("Mut"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0), Opacity = 0.9 });
            string setupNote = J.S(it.Data, "note");
            if (setupNote.Length > 0) text.Children.Add(new TextBlock { Text = setupNote, Foreground = Res("Mut"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
            if (it.Manual)
            {
                text.Children.Add(T(J.S(it.Data, "notFit"), 13, "Warn"));
                var open = Btn("Открыть Параметры Windows", "Link");
                open.HorizontalAlignment = HorizontalAlignment.Left; open.Margin = new Thickness(0, 6, 0, 0);
                open.Click += (s, e) => { e.Handled = true; Links.Open(J.S(it.Data, "manualUri")); };
                text.Children.Add(open);
            }
            else if (!it.Fits)
            {
                text.Children.Add(new TextBlock { Text = "Не подходит этому ПК: " + J.S(it.Data, "notFit"), Foreground = Res("Warn"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
                text.Opacity = 0.6;
            }
            Grid.SetColumn(text, 1);

            var badge = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold };
            var bb = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 3, 10, 3), Child = badge, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 0, 0, 0) };
            it.Badge = badge; it.BadgeBox = bb;
            Grid.SetColumn(bb, 2);
            g.Children.Add(chk); g.Children.Add(text); g.Children.Add(bb);

            var row = new Border { Padding = new Thickness(16, 12, 16, 12), BorderBrush = Res("Line"), Child = g, Background = Brushes.Transparent, Cursor = Cursors.Hand };
            row.MouseEnter += (s, e) => row.Background = Res("Bg");
            row.MouseLeave += (s, e) => row.Background = Brushes.Transparent;
            row.MouseLeftButtonUp += (s, e) =>
            {
                if (!chk.IsEnabled || e.OriginalSource is CheckBox) return;
                var src = e.OriginalSource as DependencyObject;
                while (src != null && src != row) { if (src == chk) return; src = VisualTreeHelper.GetParent(src); }
                chk.IsChecked = chk.IsChecked != true && ConfirmRiskySelection(it);
                RefreshSelection();
            };
            it.Row = row;
            UpdateBadge(it);
            return row;
        }

        static Border Pill(string text, string bg, string fg, string tip)
        {
            var b = new Border { Background = Res(bg), CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 1, 8, 2), Margin = new Thickness(0, 1, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            b.Child = new TextBlock { Text = text, FontSize = 11.5, Foreground = Res(fg) };
            if (!string.IsNullOrEmpty(tip)) b.ToolTip = tip;
            return b;
        }

        void UpdateBadge(ActionItem it)
        {
            string st = it.Status;
            foreach (var el in it.Advice) el.Visibility = it.Applied ? Visibility.Collapsed : Visibility.Visible;
            it.Check.IsEnabled = (it.Fits && !it.Applied) || it.Undoable;
            it.BadgeBox.ToolTip = (st == "applied" || st == "partial") && !it.Undoable
                ? "Нет записи в журнале Nolagi для отката" : (object)J.S(it.Data, "checkDetail");
            if (it.Undoable) it.BadgeBox.ToolTip = "Есть запись для отката в журнале Nolagi. " + J.S(it.Data, "checkDetail");
            if (st == "applied") { it.Badge.Text = "✓ Задано"; it.Badge.Foreground = Res("Ok"); it.BadgeBox.Background = Res("OkSoft"); }
            else if (st == "partial") { it.Badge.Text = "Частично"; it.Badge.Foreground = Res("Warn"); it.BadgeBox.Background = Res("WarnSoft"); }
            else if (it.Manual) { it.Badge.Text = "Вручную"; it.Badge.Foreground = Res("Warn"); it.BadgeBox.Background = Res("WarnSoft"); }
            else if (st == "notfit") { it.Badge.Text = "Не подходит"; it.Badge.Foreground = Res("Mut"); it.BadgeBox.Background = Res("Bg"); }
            else { it.Badge.Text = "Выключено"; it.Badge.Foreground = Res("Mut"); it.BadgeBox.Background = Res("Bg"); }
        }

        void UpdateGroupCounts()
        {
            foreach (var g in groups)
            {
                int fit = g.Items.Count(i => VisibleInMode(i) && i.Fits);
                g.Count.Text = "включено " + g.Items.Count(i => VisibleInMode(i) && i.Fits && i.Applied) + " из " + fit;
            }
            foreach (var kv in sectionTabs)
            {
                if (kv.Key.Length == 0) continue;
                if (IsStateFilter(kv.Key))
                {
                    int count = items.Count(i => VisibleInMode(i) && MatchesState(i, kv.Key));
                    kv.Value.Content = kv.Key + " " + count;
                    kv.Value.IsEnabled = count > 0 || curSection == kv.Key;
                    continue;
                }
                var section = groups.Where(g => SectionOf(g.Name) == kv.Key).SelectMany(g => g.Items).Where(VisibleInMode).ToList();
                kv.Value.Visibility = section.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
                var all = section.Where(i => i.Fits).ToList();
                kv.Value.Content = kv.Key + " " + all.Count(i => i.Applied) + "/" + all.Count;
                kv.Value.ToolTip = "Включено " + all.Count(i => i.Applied) + " из " + all.Count + " подходящих этому ПК";
            }
        }

        bool VisibleInMode(ActionItem it) { return cfg.Expert || !IsRisky(it) || it.Undoable; }
        bool CanApply(ActionItem it) { return it.Fits && !it.Applied && (cfg.Expert || !IsRisky(it)); }

        static bool MatchesState(ActionItem item, string key)
        {
            if (key == SuggestedFilter) return CanSelectRecommendation(item);
            if (key == PartialFilter) return item.Status == "partial";
            if (key == UndoFilter) return item.Undoable;
            return true;
        }

        void ApplyFilter()
        {
            string q = (search.Text ?? "").Trim().ToLowerInvariant();
            selAllNote = "";
            if (IsStateFilter(curSection) && !items.Any(i => VisibleInMode(i) && MatchesState(i, curSection))) curSection = "";
            // search looks through all sections; otherwise only the chosen section is shown
            foreach (var kv in sectionTabs) kv.Value.Style = St(q.Length == 0 && kv.Key == curSection ? "Primary" : "Btn");
            if (mythPanel != null) mythPanel.Visibility = q.Length == 0 && (curSection == "" || curSection == RiskSection) ? Visibility.Visible : Visibility.Collapsed;
            if (prioPanel != null) prioPanel.Visibility = cfg.Expert && ((q.Length == 0 && (curSection == "" || curSection == "Игры")) || (q.Length > 0 && ("приоритет игр process lasso".Contains(q)))) ? Visibility.Visible : Visibility.Collapsed;
            if (settingsScroll != null) settingsScroll.ScrollToTop();
            foreach (var g in groups)
            {
                bool inSection = q.Length > 0 || curSection == "" || IsStateFilter(curSection) || SectionOf(g.Name) == curSection;
                int vis = 0;
                foreach (var it in g.Items)
                {
                    bool show = VisibleInMode(it) && inSection && (q.Length == 0 ? MatchesState(it, curSection) : it.Title.ToLowerInvariant().Contains(q) || J.S(it.Data, "what").ToLowerInvariant().Contains(q) || g.Name.ToLowerInvariant().Contains(q));
                    it.Row.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                    if (show) vis++;
                }
                g.Panel.Visibility = vis > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            RefreshSelection();
        }

        void RefreshSelection()
        {
            if (applyBtn == null) return;
            var sel = items.Where(i => i.Check.IsChecked == true).ToList();
            int hidden = sel.Count(i => i.Row.Visibility != Visibility.Visible);
            int toApply = sel.Count(CanApply);
            int toUndo = sel.Count(i => i.Undoable);
            applyBtn.Content = toApply > 0 ? "Применить (" + toApply + ")" : "Применить";
            applyBtn.IsEnabled = toApply > 0;
            undoSelBtn.Content = toUndo > 0 ? "Откатить (" + toUndo + ")" : "Откатить";
            undoSelBtn.IsEnabled = toUndo > 0;
            undoSelBtn.ToolTip = "Вернуть как было то, что включил Nolagi. Настройки, включённые вручную или другой программой, здесь не откатываются.";
            clearBtn.IsEnabled = sel.Count > 0;
            selInfo.Text = (sel.Count == 0 ? "Ничего не выбрано" : "Выбрано: " + sel.Count + (toApply > 0 ? " · включить " + toApply : "") + (toUndo > 0 ? " · откатить " + toUndo : ""))
                + (hidden > 0 ? " · скрыто " + hidden : "")
                + (selAllNote.Length > 0 ? "\n" + selAllNote : "");
            foreach (var g in groups)
            {
                var safe = VisibleEnabled(g).Where(CanSelectRecommendation).ToList();
                int cs = safe.Count(i => i.Check.IsChecked == true);
                g.Check.IsChecked = cs == 0 ? (bool?)false : (cs == safe.Count ? (bool?)true : null);
                g.Check.IsEnabled = safe.Count > 0;
                g.Check.ToolTip = safe.Count == 0 ? "В категории нет новых рекомендаций" : "Отметить рекомендации категории";
            }
        }

        static List<ActionItem> VisibleEnabled(GroupBox2 g)
        {
            return g.Items.Where(i => i.Check.IsEnabled && i.Row.Visibility == Visibility.Visible).ToList();
        }

        /// Показывает, что изменится; лишнее можно снять прямо здесь. null — пользователь передумал.
        List<ActionItem> ReviewChanges(List<ActionItem> selected, bool undo)
        {
            if (tracker != null && tracker.Recording)
            {
                Tell("Идёт замер FPS", "Остановите запись (Ctrl+F11): настройки не должны меняться посреди замера.");
                return null;
            }
            int manual = selected.Count(IsRisky);
            var dialog = NewDialog(620);
            dialog.SizeToContent = SizeToContent.Manual;
            dialog.Height = Math.Min(620, SystemParameters.WorkArea.Height);
            var panel = new DockPanel { Margin = new Thickness(24, 20, 24, 20) };
            var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            header.Children.Add(T(undo ? "Вернуть прежние значения?" : "Что изменит Nolagi", 20, "Txt", FontWeights.SemiBold));
            string intro = undo ? "Nolagi восстановит значения из журнала. Если вы меняли их вручную позже, эти изменения заменятся."
                : manual > 0 ? "Среди выбранного есть настройки для ручной проверки: " + manual + ". Меняйте их по одной и сравнивайте одну и ту же сцену."
                : "Снимите галочку с того, что вам не нужно. Перед изменениями создаётся точка восстановления, любую настройку потом можно откатить.";
            var introText = T(intro, 13.5, !undo && manual > 0 ? "Warn" : "Mut");
            introText.Margin = new Thickness(0, 4, 0, 0);
            header.Children.Add(introText);
            DockPanel.SetDock(header, Dock.Top);
            panel.Children.Add(header);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            var cancel = Btn("Отмена");
            cancel.IsCancel = true; cancel.MinWidth = 100;
            cancel.Margin = new Thickness(0, 0, 8, 0);
            var confirm = Btn("", undo || manual > 0 ? "Danger" : "Primary");
            confirm.MinWidth = 140;
            confirm.Click += (sender, args) => dialog.DialogResult = true;
            buttons.Children.Add(cancel); buttons.Children.Add(confirm);
            DockPanel.SetDock(buttons, Dock.Bottom); panel.Children.Add(buttons);
            var list = new StackPanel();
            var picks = new List<KeyValuePair<ActionItem, CheckBox>>();
            Action count = () =>
            {
                int n = picks.Count(p => p.Value.IsChecked == true);
                confirm.Content = (undo ? "Откатить" : "Применить") + (n > 0 ? " (" + n + ")" : "");
                confirm.IsEnabled = n > 0;
            };
            foreach (var it in selected.OrderByDescending(i => !undo && IsRisky(i)))
            {
                var entry = new StackPanel { Width = 500 };
                entry.Children.Add(T(it.Title, 14, "Txt", FontWeights.SemiBold));
                string why = undo ? it.Group : J.B(it.Data, "recommended") && J.S(it.Data, "reason").Length > 0 ? J.S(it.Data, "reason") : J.S(it.Data, "effect");
                if (!undo && IsRisky(it)) entry.Children.Add(T("Ручная проверка", 12.5, "Warn"));
                if (why.Length > 0) entry.Children.Add(T(char.ToUpper(why[0]) + why.Substring(1), 13, "Mut"));
                if (!undo && J.S(it.Data, "note").Length > 0) entry.Children.Add(T(J.S(it.Data, "note"), 13, "Warn"));
                var pick = Named(new CheckBox { Style = St("Chk"), IsChecked = true, Content = entry, Margin = new Thickness(0, 0, 8, 14) }, it.Title);
                pick.Click += (sender, args) => count();
                picks.Add(new KeyValuePair<ActionItem, CheckBox>(it, pick));
                list.Children.Add(pick);
            }
            count();
            panel.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            dialog.Content = panel;
            if (dialog.ShowDialog() != true) return null;
            return picks.Where(p => p.Value.IsChecked == true).Select(p => p.Key).ToList();
        }

        async Task ApplySelected()
        {
            var sel = items.Where(i => i.Check.IsChecked == true && CanApply(i)).ToList();
            if (sel.Count == 0) return;
            sel = ReviewChanges(sel, false);
            if (sel == null) return;
            await RunWithOverlay("Применяю настройки", "apply", sel.Select(i => i.Id).ToList());
        }

        async Task UndoSelected()
        {
            var sel = items.Where(i => i.Check.IsChecked == true && i.Undoable).ToList();
            if (sel.Count == 0) return;
            sel = ReviewChanges(sel, true);
            if (sel == null) return;
            await RunWithOverlay("Откатываю настройки", "undo", sel.Select(i => i.Id).ToList());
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
                if (Ask("Windows не создала точку восстановления", noPoint + "\n\nПока ничего не изменено. Можно продолжить без неё: прежние значения Nolagi всё равно запишет в свой журнал, и настройки можно будет вернуть во вкладке «Откат».", "Продолжить без точки", "Отмена", true))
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
                    it.Data = row;
                    UpdateBadge(it);
                    it.Check.IsChecked = false;
                }
                if (cmd == "undo") cfg.Watched.RemoveAll(ids.Contains);   // вернули сами: это не сбой
                UpdateGuard();
                UpdateGroupCounts();
                ApplyFilter();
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

            string head = fatal != null ? "Ошибка: " + fatal
                : (cmd == "apply" ? "Применено " + lines.Count(l => l.Item1) + " из " + lines.Count : "Откачено " + lines.Count(l => l.Item1) + " из " + lines.Count);
            string note = null;
            if (cmd == "apply" && res != null)
            {
                string point = J.S(res, "restorePointMessage");
                note = (point.Length > 0 ? point + ". " : "") + "Часть настроек (сеть, видеокарта, службы) полностью заработает после перезагрузки компьютера.";
            }
            ov.Done(head, lines, note);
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

            public void Done(string head, List<Tuple<bool, string, string>> lines, string note)
            {
                Finished = true;
                Spin.Visibility = Visibility.Collapsed;
                Wait.Visibility = Visibility.Collapsed;
                Title.Margin = new Thickness(0);
                bool failed = head.StartsWith("Ошибка: ", StringComparison.Ordinal);
                Title.Text = failed ? "Ошибка" : head;
                Counter.Text = "";
                var list = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
                if (failed)
                {
                    Step.Visibility = Bar.Visibility = Visibility.Collapsed;
                    list.Children.Add(new TextBlock { Text = head.Substring("Ошибка: ".Length), TextWrapping = TextWrapping.Wrap, Foreground = Res("Bad") });
                }
                else
                {
                    AnimateBar(Bar, 100);
                    Step.Text = "Готово";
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
                    if (!string.IsNullOrEmpty(l.Item3)) sp.Children.Add(new TextBlock { Text = l.Item3, FontSize = 12.5, Foreground = Res(l.Item1 ? "Mut" : "Bad"), TextWrapping = TextWrapping.Wrap });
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
                var ok = Btn("Готово", "Primary");
                ok.HorizontalAlignment = HorizontalAlignment.Right; ok.Margin = new Thickness(0, 16, 0, 0); ok.MinWidth = 120;
                ok.Click += (s, e) => Win.CloseOverlay();
                Body.Children.Add(ok);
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
            ov.Wait = new TextBlock { Text = "Подождите, некоторые настройки применяются до минуты. Не закрывайте программу.", Foreground = Res("Mut"), FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 14) };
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

        // =================================================================== Чистка

        List<Dictionary<string, object>> cleanItems;
        readonly Dictionary<string, CheckBox> cleanChecks = new Dictionary<string, CheckBox>();
        Task<Dictionary<string, object>> cleanScan, cleanShown;   // one scan at a time, reused when the tab is reopened
        TextBlock cleanScanText;

        async void ShowClean()
        {
            if (cleanItems == null)
            {
                var wait = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                wait.Children.Add(Spinner(36));
                var wt = new TextBlock { Text = "Проверяю размер временных файлов и кэшей…", Foreground = Res("Mut"), Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
                cleanScanText = new TextBlock { FontSize = 13, Foreground = Res("Mut"), HorizontalAlignment = HorizontalAlignment.Center };
                wait.Children.Add(wt); wait.Children.Add(cleanScanText);
                SetPage(PageFrame("Чистка", null, wait));
                if (cleanScan == null)
                    cleanScan = Bridge.Run("clean-list", null, m => Dispatcher.BeginInvoke(new Action(() => { if (J.S(m, "t") == "progress" && cleanScanText != null) cleanScanText.Text = J.S(m, "text"); })));
                var task = cleanScan;
                try
                {
                    var res = await task;
                    if (cleanItems == null) cleanItems = J.A(res, "items").Where(x => J.B(x, "readOnly") || J.S(x, "token").Length > 0).ToList();
                }
                catch (Exception ex)
                {
                    if (cleanScan == task) cleanScan = null;
                    if (navClean.IsChecked == true)
                    {
                        var retry = Btn("Проверить снова");
                        retry.HorizontalAlignment = HorizontalAlignment.Left;
                        retry.VerticalAlignment = VerticalAlignment.Top;
                        retry.Click += (sender, args) => ShowClean();
                        SetPage(PageFrame("Чистка", "Не удалось получить список. Ничего не удалено. " + ex.Message, retry));
                    }
                    return;
                }
                if (cleanScan == task) cleanScan = null;
                if (navClean.IsChecked != true) return;
                if (cleanShown == task) return;   // another call already rendered this result
                cleanShown = task;
            }
            cleanChecks.Clear();
            var list = new StackPanel();
            foreach (var grp in cleanItems.GroupBy(x => J.S(x, "group")))
            {
                list.Children.Add(new TextBlock { Text = grp.Key, FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 6, 0, 8) });
                var cl = new StackPanel();
                bool first = true;
                foreach (var x in grp.OrderByDescending(x => J.N(x, "sizeMb")))
                {
                    var g = new Grid();
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
                    g.ColumnDefinitions.Add(new ColumnDefinition());
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    bool canDelete = !J.B(x, "readOnly") && J.S(x, "token").Length > 0;
                    if (canDelete)
                    {
                        var c = new CheckBox { Style = St("Chk"), IsChecked = J.B(x, "suggested") && J.N(x, "sizeMb") >= 1, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
                        cleanChecks[J.S(x, "id")] = Named(c, J.S(x, "title"));
                        g.Children.Add(c);
                    }
                    var sp = new StackPanel();
                    sp.Children.Add(T(J.S(x, "title"), 14, "Txt", FontWeights.SemiBold));
                    if (J.S(x, "what").Length > 0) sp.Children.Add(new TextBlock { Text = J.S(x, "what"), FontSize = 13, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap });
                    if (J.S(x, "note").Length > 0) sp.Children.Add(new TextBlock { Text = J.S(x, "note"), FontSize = 13, Foreground = Res("Warn"), TextWrapping = TextWrapping.Wrap });
                    var detail = T(J.S(x, "where"), 13, "Mut");
                    if (canDelete)
                    {
                        bool drivers = J.S(x, "id") == "drivers.old";
                        string header = drivers ? "Список драйверов" : "Расположение";
                        var expand = Btn(header, "Link");
                        expand.HorizontalAlignment = HorizontalAlignment.Left;
                        detail.Visibility = Visibility.Collapsed;
                        expand.Click += (sender, args) =>
                        {
                            bool show = detail.Visibility != Visibility.Visible;
                            detail.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                            expand.Content = show ? "Скрыть подробности" : header;
                        };
                        sp.Children.Add(expand);
                    }
                    else if (J.N(x, "sizeMb") < 0) sp.Children.Add(T("Размер недоступен. Удаление выключено.", 13, "Warn"));
                    sp.Children.Add(detail);
                    Grid.SetColumn(sp, 1);
                    var size = new TextBlock { Text = CleanSize(x), FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, 0, 0, 0) };
                    Grid.SetColumn(size, 2);
                    g.Children.Add(sp); g.Children.Add(size);
                    var row = new Border { Padding = new Thickness(16, 12, 16, 12), BorderBrush = Res("Line"), BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0), Child = g };
                    first = false;
                    cl.Children.Add(row);
                }
                list.Children.Add(new Border { Background = Res("Card"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = cl, Margin = new Thickness(0, 0, 0, 16) });
            }
            if (cleanChecks.Count == 0) list.Children.Add(T("Нет доступных файлов для очистки.", 15, "Mut"));
            var refresh = Btn("Проверить снова", "Link");
            refresh.HorizontalAlignment = HorizontalAlignment.Left;
            refresh.Click += (sender, args) => { cleanItems = null; ShowClean(); };
            list.Children.Add(refresh);
            var sv = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };

            var bottom = new Border { Background = Res("Card"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 10, 10, 10), Margin = new Thickness(0, 12, 8, 0) };
            var bg = new Grid();
            bg.ColumnDefinitions.Add(new ColumnDefinition());
            bg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var info = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = Res("Mut") };
            var go = Btn("Очистить", "Primary");
            Action upd = () =>
            {
                var sel = cleanItems.Where(x => cleanChecks.ContainsKey(J.S(x, "id")) && cleanChecks[J.S(x, "id")].IsChecked == true).ToList();
                double mb = sel.Sum(x => Math.Max(0, J.N(x, "sizeMb")));
                info.Text = "Выбрано " + sel.Count + " · примерно " + (sel.Count > 0 && mb < 1 ? "меньше 1 МБ" : Mb(mb));
                go.Content = "Проверить список";
                go.IsEnabled = sel.Count > 0;
            };
            foreach (var c in cleanChecks.Values) c.Click += (s, e) => upd();
            upd();
            go.Click += async (s, e) =>
            {
                var ids = cleanChecks.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
                var titles = cleanItems.ToDictionary(x => J.S(x, "id"), x => J.S(x, "title"));
                var selected = cleanItems.Where(x => ids.Contains(J.S(x, "id"))).ToList();
                if (selected.Count == 0) return;
                var summary = selected.Select(x => "• " + J.S(x, "title") + " · " + CleanSize(x) +
                    (J.S(x, "id") == "drivers.old" ? " · пакетов " : " · объектов ") + (int)J.N(x, "count") + "\n" + J.S(x, "where"));
                if (!Ask("Удалить выбранное?", "Вернуть нельзя. Проверьте все пункты перед удалением.\n\n" +
                    string.Join("\n\n", summary), "Удалить", "Отмена", true)) return;
                var confirmed = selected.Select(x => J.S(x, "id") + ":" + J.S(x, "token")).ToList();
                var ov = ShowOverlay("Чищу");
                var lines = new List<Tuple<bool, string, string>>();
                string head;
                try
                {
                    var res = await Bridge.Run("clean", confirmed, m => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        string t = J.S(m, "t");
                        if (t == "progress") ov.Progress(J.N(m, "i") - 1, J.N(m, "n"), J.S(m, "text"));
                        else if (t == "item") lines.Add(Tuple.Create(J.B(m, "ok"), titles.ContainsKey(J.S(m, "id")) ? titles[J.S(m, "id")] : J.S(m, "id"), J.S(m, "msg")));
                    })));
                    head = "Освобождено " + Mb(J.N(res, "freedMb"));
                }
                catch (Exception ex) { head = "Очистка не завершилась. Проверьте список снова. " + ex.Message; }
                ov.Done(head, lines, "Занятые файлы пропускаются. Если список изменился, проверьте эту категорию снова.");
                cleanItems = null;
                ShowClean();
            };
            bg.Children.Add(info);
            Grid.SetColumn(go, 1); if (cleanChecks.Count > 0) bg.Children.Add(go);
            bottom.Child = bg;
            SetPage(PageFrame("Чистка", "Отмечены только обычные кэши браузеров и лаунчеров. Перед удалением вы увидите список.", sv, bottom));
        }

        static string CleanSize(Dictionary<string, object> x)
        {
            double mb = J.N(x, "sizeMb");
            if (mb < 0) return "Нет данных";
            return mb < 1 && J.N(x, "count") > 0 ? "< 1 МБ" : Mb(mb);
        }

        static string Mb(double mb)
        {
            if (mb < 0) return "?";
            return mb >= 1024 ? (mb / 1024).ToString("0.0") + " ГБ" : mb.ToString("0") + " МБ";
        }

        // =================================================================== Автозагрузка

        Task<Dictionary<string, object>> startupScan, startupShown;

        async void ShowStartup()
        {
            var wait = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            wait.Children.Add(Spinner(36));
            wait.Children.Add(new TextBlock { Text = "Смотрю, что запускается вместе с Windows…", Foreground = Res("Mut"), Margin = new Thickness(0, 14, 0, 0) });
            SetPage(PageFrame("Автозагрузка", null, wait));
            if (startupScan == null) startupScan = Bridge.Run("startup-list", null, null);
            var task = startupScan;
            List<Dictionary<string, object>> list;
            try { list = J.A(await task, "items"); }
            catch (Exception ex)
            {
                if (startupScan == task) startupScan = null;
                if (navStart.IsChecked == true) SetPage(PageFrame("Автозагрузка", "Ошибка: " + ex.Message, new Grid()));
                return;
            }
            if (startupScan == task) startupScan = null;
            if (navStart.IsChecked != true) return;
            if (startupShown == task) return;   // another call already rendered this result
            startupShown = task;

            var checks = new Dictionary<string, CheckBox>();
            var outer = new StackPanel();
            Func<string, string, List<Dictionary<string, object>>, StackPanel> section = (title, hint, rows) =>
            {
                var cl0 = new StackPanel();
                if (rows.Count == 0) return cl0;
                var head = new StackPanel { Margin = new Thickness(2, outer.Children.Count == 0 ? 0 : 18, 0, 8) };
                head.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold });
                head.Children.Add(new TextBlock { Text = hint, FontSize = 12.5, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap });
                outer.Children.Add(head);
                outer.Children.Add(new Border { Background = Res("Card"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = cl0 });
                return cl0;
            };
            var apps = list.Where(x => J.S(x, "kind") != "task").ToList();
            var tasks = list.Where(x => J.S(x, "kind") == "task").ToList();
            var clApps = section("Программы", "Запускаются при входе в Windows.", apps);
            var clTasks = section("Задачи при входе и по расписанию", "Сторонние задачи планировщика: обновлялки и помощники программ. Системные задачи Windows здесь не показываются. Можно только включить или отключить, ничего не удаляется.", tasks);
            StackPanel cl = null;
            bool first = true;
            foreach (var x in apps.OrderBy(x => J.B(x, "enabled") ? 0 : 1).ThenBy(x => J.S(x, "name"))
                .Concat(tasks.OrderBy(x => J.B(x, "enabled") ? 0 : 1).ThenBy(x => J.S(x, "name"))))
            {
                var target = J.S(x, "kind") == "task" ? clTasks : clApps;
                if (target != cl) { cl = target; first = true; }
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var c = new CheckBox { Style = St("Chk"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
                checks[J.S(x, "id")] = Named(c, J.S(x, "name"));
                var sp = new StackPanel();
                var tl = new WrapPanel();
                string shown = System.Text.RegularExpressions.Regex.IsMatch(J.S(x, "name"), "AutoLaunch_[0-9A-F]{16,}$") && J.S(x, "description").Length > 0 ? J.S(x, "description") : J.S(x, "name");
                tl.Children.Add(new TextBlock { Text = shown, ToolTip = J.S(x, "name"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 8, 0) });
                string adv = J.S(x, "advice");
                if (adv == "off") tl.Children.Add(Pill("можно отключить", "AccSoft", "Acc", J.S(x, "adviceNote")));
                else if (adv == "keep") tl.Children.Add(Pill("лучше оставить", "WarnSoft", "Warn", J.S(x, "adviceNote")));
                sp.Children.Add(tl);
                string d = (J.S(x, "description") + (J.S(x, "publisher").Length > 0 ? " · " + J.S(x, "publisher") : "")).Trim(' ', '·');
                if (d.Length > 0) sp.Children.Add(new TextBlock { Text = d, FontSize = 13, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap });
                if (J.S(x, "kind") == "task" && J.S(x, "where").Length > 0)
                    sp.Children.Add(new TextBlock { Text = "Когда: " + J.S(x, "where").Replace("планировщик: ", ""), FontSize = 12.5, Foreground = Res("Txt"), TextWrapping = TextWrapping.Wrap });
                if (J.S(x, "adviceNote").Length > 0) sp.Children.Add(new TextBlock { Text = J.S(x, "adviceNote"), FontSize = 12.5, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap });
                Grid.SetColumn(sp, 1);
                bool en = J.B(x, "enabled");
                var b = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 3, 10, 3), Background = en ? Res("OkSoft") : Res("Bg"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 0, 0, 0) };
                b.Child = new TextBlock { Text = en ? "Запускается" : "Отключено", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = en ? Res("Ok") : Res("Mut") };
                Grid.SetColumn(b, 2);
                g.Children.Add(c); g.Children.Add(sp); g.Children.Add(b);
                cl.Children.Add(new Border { Padding = new Thickness(16, 12, 16, 12), BorderBrush = Res("Line"), BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0), Child = g });
                first = false;
            }
            var sv = new ScrollViewer { Content = outer, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };

            var bottom = new Border { Background = Res("Card"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 10, 10, 10), Margin = new Thickness(0, 12, 8, 0) };
            var bg = new Grid();
            bg.ColumnDefinitions.Add(new ColumnDefinition());
            bg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var info = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = Res("Mut") };
            var onB = Btn("Включить");
            var offB = Btn("Отключить", "Primary"); offB.Margin = new Thickness(8, 0, 0, 0);
            Action upd = () =>
            {
                int n = checks.Values.Count(c => c.IsChecked == true);
                info.Text = n == 0 ? "Отметьте программы или задачи" : "Выбрано: " + n;
                onB.IsEnabled = offB.IsEnabled = n > 0;
            };
            foreach (var c in checks.Values) c.Click += (s, e) => upd();
            upd();
            Func<string, Task> run = async (cmd) =>
            {
                var ids = checks.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
                var ov = ShowOverlay(cmd == "startup-off" ? "Отключаю из автозагрузки" : "Включаю в автозагрузку");
                var lines = new List<Tuple<bool, string, string>>();
                string head;
                try
                {
                    var r = await Bridge.Run(cmd, ids, m => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        string t = J.S(m, "t");
                        if (t == "progress") ov.Progress(J.N(m, "i"), J.N(m, "n"), J.S(m, "text"));
                        else if (t == "item") lines.Add(Tuple.Create(J.B(m, "ok"), J.S(m, "name"), J.S(m, "msg")));
                    })));
                    head = "Готово: " + J.N(r, "ok") + (J.N(r, "failed") > 0 ? ", не получилось: " + J.N(r, "failed") : "");
                }
                catch (Exception ex) { head = "Ошибка: " + ex.Message; }
                ov.Done(head, lines, "Изменения вступят в силу при следующем входе в Windows.");
                ShowStartup();
            };
            onB.Click += async (s, e) => await run("startup-on");
            offB.Click += async (s, e) => await run("startup-off");
            var bs = new StackPanel { Orientation = Orientation.Horizontal };
            bs.Children.Add(onB); bs.Children.Add(offB);
            Grid.SetColumn(bs, 1);
            bg.Children.Add(info); bg.Children.Add(bs);
            bottom.Child = bg;
            SetPage(PageFrame("Автозагрузка", "Программы и задачи, которые стартуют вместе с Windows или по расписанию. Меньше лишнего — быстрее загрузка и меньше фона в игре.", sv, bottom));
        }

        // =================================================================== Проверка и ремонт

        static Border Section(UIElement child, double top = 0)
        {
            return new Border { Background = Res("Card"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, top, 0, 0), Child = child };
        }

        static StackPanel SectionHead(string title, string hint, bool first)
        {
            var h = new StackPanel { Margin = new Thickness(2, first ? 0 : 20, 0, 8) };
            h.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold });
            if (!string.IsNullOrEmpty(hint)) h.Children.Add(new TextBlock { Text = hint, FontSize = 12.5, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap });
            return h;
        }

        /// One overlay run of a bridge command whose progress has no counter (n = 0 means «just show the text»).
        async Task<Dictionary<string, object>> RunTool(string title, string cmd, List<string> ids, List<Tuple<bool, string, string>> lines, Overlay ov)
        {
            return await Bridge.Run(cmd, ids, m => Dispatcher.BeginInvoke(new Action(() =>
            {
                string t = J.S(m, "t");
                if (t == "progress")
                {
                    if (J.N(m, "n") > 0) ov.Progress(J.N(m, "i"), J.N(m, "n"), J.S(m, "text"));
                    else { ov.Step.Text = J.S(m, "text"); ov.Counter.Text = ""; }
                }
                else if (t == "item" && lines != null) lines.Add(Tuple.Create(J.B(m, "ok"), J.S(m, "name"), J.S(m, "msg")));
            })));
        }

        async void ShowCheck()
        {
            var wait = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            wait.Children.Add(Spinner(36));
            wait.Children.Add(new TextBlock { Text = "Проверяю память, диск, видеокарту и настройки…", Foreground = Res("Mut"), Margin = new Thickness(0, 14, 0, 0) });
            SetPage(PageFrame("Проверка", null, wait));
            List<Dictionary<string, object>> found;
            try { found = await Health(false); }
            catch (Exception ex)
            {
                if (navCheck.IsChecked == true) SetPage(PageFrame("Проверка", "Ошибка: " + ex.Message, new Grid()));
                return;
            }
            if (navCheck.IsChecked != true) return;

            var outer = new StackPanel();
            // ---- отчёт о проблеме
            outer.Children.Add(SectionHead("Фризы, вылеты или что-то не так?", "Отправьте автору отчёт — по нему видно, какие настройки включены, что не откатилось и что пишет Windows.", true));
            var diagRow = new Grid();
            diagRow.ColumnDefinitions.Add(new ColumnDefinition());
            diagRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var dt = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
            dt.Children.Add(new TextBlock { Text = "Отчёт о проблеме", FontWeight = FontWeights.SemiBold });
            dt.Children.Add(new TextBlock { Text = "Около минуты. Лучше запускать, когда проблема есть прямо сейчас. Имя пользователя, файлы и пароли не отправляются.", FontSize = 13, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap });
            dt.ToolTip = DiagWhat;
            var diagBtn = Btn("Отправить отчёт о проблеме", "Primary"); diagBtn.VerticalAlignment = VerticalAlignment.Center;
            diagBtn.Click += async (s, e) => await SendDiagFromCheck();
            Grid.SetColumn(diagBtn, 1);
            diagRow.Children.Add(dt); diagRow.Children.Add(diagBtn);
            outer.Children.Add(Section(diagRow));

            // ---- что нашёл Nolagi
            outer.Children.Add(SectionHead("Что нашёл Nolagi", "Сначала то, что стоит исправить. Nolagi ничего не меняет сам — только подсказывает.", false));
            var order = new Dictionary<string, int> { { "bad", 0 }, { "warn", 1 }, { "error", 2 }, { "unknown", 3 }, { "info", 4 }, { "ok", 5 } };
            var list = new StackPanel();
            bool first = true;
            foreach (var f in found.OrderBy(x => order.ContainsKey(J.S(x, "severity")) ? order[J.S(x, "severity")] : 9))
            {
                string sev = J.S(f, "severity");
                string label = sev == "error" ? "не удалось проверить" : sev == "unknown" ? "нет данных" : sev == "ok" ? "в порядке" : sev == "info" ? "к сведению" : "есть проблема";
                string bg = sev == "bad" ? "BadSoft" : sev == "warn" ? "WarnSoft" : sev == "ok" ? "OkSoft" : "Bg";
                string fg = sev == "bad" ? "Bad" : sev == "warn" ? "Warn" : sev == "ok" ? "Ok" : "Mut";
                var sp = new StackPanel();
                var tl = new WrapPanel();
                tl.Children.Add(Pill(label, bg, fg, null));
                tl.Children.Add(new TextBlock { Text = J.S(f, "title"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
                sp.Children.Add(tl);
                if (J.S(f, "detail").Length > 0) sp.Children.Add(new TextBlock { Text = J.S(f, "detail"), FontSize = 13, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
                if (J.S(f, "hint").Length > 0) sp.Children.Add(new TextBlock { Text = "Что сделать: " + J.S(f, "hint"), FontSize = 12.5, Foreground = Res("Txt"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
                var fixIt = FindingAction(f, true);
                if (fixIt != null)
                {
                    var go = Btn(fixIt.Item1); go.HorizontalAlignment = HorizontalAlignment.Left; go.Margin = new Thickness(0, 6, 0, 0);
                    go.Click += (s, e) => fixIt.Item2();
                    sp.Children.Add(go);
                }
                list.Children.Add(new Border { Padding = new Thickness(0, first ? 0 : 10, 0, 10), BorderBrush = Res("Line"), BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0), Child = sp });
                first = false;
            }
            var again = Btn("Проверить заново", "Link"); again.HorizontalAlignment = HorizontalAlignment.Left; again.Margin = new Thickness(0, 4, 0, 2);
            again.Click += (s, e) => { homeHealth = null; ShowCheck(); };
            list.Children.Add(again);
            outer.Children.Add(Section(list));

            // ---- ремонт Windows
            outer.Children.Add(SectionHead("Ремонт Windows", "Встроенные средства Windows: ничего не удаляют и не ломают. Помогают при вылетах, синих экранах и пропавшем интернете.", false));
            var rep = new StackPanel();
            Func<string, string, Button, Grid> toolRow = (title, text, btn) =>
            {
                var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var t = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
                t.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
                t.Children.Add(new TextBlock { Text = text, FontSize = 13, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap });
                btn.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(btn, 1);
                g.Children.Add(t); g.Children.Add(btn);
                return g;
            };
            var sfcBtn = Btn("Проверить и починить");
            sfcBtn.Click += async (s, e) =>
            {
                if (!Ask("Проверить системные файлы Windows?", "Windows проверит и восстановит свои файлы (DISM и SFC). Это 10–30 минут, нужен интернет. Пользоваться ПК можно, но лучше не играть.", "Проверить")) return;
                var ov = ShowOverlay("Ремонт системных файлов");
                ov.Step.Text = "Запускаю…"; ov.Counter.Text = "";
                string head, note;
                try
                {
                    var r = await RunTool("", "repair-system", null, null, ov);
                    string sfc = J.S(r, "sfc");
                    bool dismOk = J.N(r, "dism") == 0;
                    head = sfc == "clean" ? "Повреждений не найдено" : sfc == "repaired" ? "Найдены и исправлены повреждения" : sfc == "broken" ? "Часть файлов исправить не удалось" : "Проверка завершена";
                    note = (dismOk ? "Хранилище компонентов в порядке. " : "DISM не смог проверить хранилище (код " + J.N(r, "dism") + ") — нужен интернет. ")
                        + (sfc == "repaired" ? "Перезагрузите ПК." : sfc == "broken" ? "Перезагрузите ПК и запустите проверку ещё раз. Если не поможет — нужна переустановка Windows поверх (с сохранением файлов)." : "");
                }
                catch (Exception ex) { head = "Ошибка: " + ex.Message; note = ""; }
                ov.Done(head, new List<Tuple<bool, string, string>>(), note);
            };
            var netBtn = Btn("Сбросить сеть");
            netBtn.Click += async (s, e) =>
            {
                if (!Ask("Сбросить настройки сети?", "Winsock, TCP/IP и кэш DNS вернутся к заводским. Помогает, когда пропал интернет или не грузятся сайты.\n\nРучные настройки IP, DNS и некоторых VPN придётся задать заново. После сброса нужна перезагрузка.", "Сбросить сеть", "Отмена", true)) return;
                var ov = ShowOverlay("Сброс сети");
                var lines = new List<Tuple<bool, string, string>>();
                string head;
                try { var r = await RunTool("", "repair-network", null, lines, ov); head = J.N(r, "failed") > 0 ? "Сделано не всё" : "Сеть сброшена"; }
                catch (Exception ex) { head = "Ошибка: " + ex.Message; }
                ov.Done(head, lines, "Перезагрузите ПК, чтобы сброс вступил в силу.");
            };
            rep.Children.Add(toolRow("Системные файлы Windows", "Проверка и восстановление (DISM + SFC). Если игры или Windows вылетают без причины. 10–30 минут.", sfcBtn));
            rep.Children.Add(new Border { Height = 1, Background = Res("Line"), Margin = new Thickness(0, 6, 0, 6) });
            rep.Children.Add(toolRow("Сеть", "Сброс Winsock, TCP/IP и кэша DNS. Если пропал интернет или не грузятся сайты и лаунчеры.", netBtn));
            outer.Children.Add(Section(rep));

            // ---- BIOS: только перезагрузка в настройки и подсказки, сам Nolagi в BIOS ничего не пишет
            bool needXmp = found.Any(f => J.S(f, "severity") != "ok" && J.S(f, "title").IndexOf("XMP", StringComparison.OrdinalIgnoreCase) >= 0);
            bool needRebar = found.Any(f => J.S(f, "severity") != "ok" && J.S(f, "title").IndexOf("Resizable BAR", StringComparison.OrdinalIgnoreCase) >= 0);
            outer.Children.Add(SectionHead("BIOS", "XMP (частота памяти) и Resizable BAR включаются только в BIOS. Nolagi сам там ничего не меняет — перезагрузит ПК прямо в настройки и подскажет, где что искать.", false));
            var biosBox = new StackPanel();
            biosBox.Children.Add(new TextBlock { Text = "Определяю материнскую плату…", Foreground = Res("Mut") });
            outer.Children.Add(Section(biosBox));
            LoadBiosBox(biosBox, needXmp, needRebar);

            // ---- DNS
            outer.Children.Add(SectionHead("Быстрый DNS", "DNS превращает адрес сайта в IP. Быстрый DNS ускоряет открытие сайтов, Steam и лаунчеров. Пинг в самой игре он не меняет.", false));
            var dnsBox = new StackPanel();
            var benchBtn = Btn("Замерить скорость DNS", "Primary"); benchBtn.HorizontalAlignment = HorizontalAlignment.Left;
            dnsBox.Children.Add(benchBtn);
            benchBtn.Click += async (s, e) => await RunDnsBench(dnsBox);
            outer.Children.Add(Section(dnsBox));

            var sv = new ScrollViewer { Content = outer, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };
            SetPage(PageFrame("Проверка", "Что мешает играм на этом ПК, ремонт Windows и выбор быстрого DNS.", sv));
        }

        async void LoadBiosBox(StackPanel box, bool needXmp, bool needRebar)
        {
            Dictionary<string, object> b;
            try { b = J.O(await Bridge.Run("bios-info", null, null), "bios"); }
            catch (Exception ex) { box.Children.Clear(); box.Children.Add(new TextBlock { Text = "Не удалось определить плату: " + ex.Message, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap }); return; }
            box.Children.Clear();
            if (b == null) return;
            string board = (J.S(b, "maker") + " " + J.S(b, "model")).Trim();
            box.Children.Add(new TextBlock { Text = "Плата: " + (board.Length > 0 ? board : "не определена") + (J.S(b, "bios").Length > 0 ? " · BIOS " + J.S(b, "bios") : ""), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            Func<string, string, bool, UIElement> tip = (name, path, need) =>
            {
                var t = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new Thickness(0, 6, 0, 0) };
                t.Inlines.Add(new System.Windows.Documents.Run(name + (need ? " (Nolagi советует включить)" : "") + ": ") { FontWeight = FontWeights.SemiBold, Foreground = need ? Res("Warn") : Res("Txt") });
                t.Inlines.Add(new System.Windows.Documents.Run(path) { Foreground = Res("Mut") });
                return t;
            };
            box.Children.Add(tip("XMP / EXPO", J.S(b, "xmp"), needXmp));
            box.Children.Add(tip("Resizable BAR", J.S(b, "rebar"), needRebar));
            box.Children.Add(new TextBlock { Text = "Сохранить и выйти — F10. Если после XMP ПК не запускается, подождите минуту (плата сама сбросит память) или выключите XMP обратно. " + (J.B(b, "known") ? "" : "Названия пунктов зависят от платы — ориентируйтесь на похожие."), FontSize = 12.5, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
            var go = Btn("Перезагрузить в BIOS", "Primary"); go.HorizontalAlignment = HorizontalAlignment.Left; go.Margin = new Thickness(0, 10, 0, 0);
            if (!J.B(b, "uefi"))
            {
                go.IsEnabled = false;
                go.ToolTip = "Этот ПК загружается в режиме Legacy BIOS: перезагрузите его сами и нажимайте " + J.S(b, "key") + " при старте.";
            }
            go.Click += async (s, e) =>
            {
                if (!Ask("Перезагрузить ПК в BIOS?", "Компьютер перезагрузится через 5 секунд и откроет настройки BIOS. Сохраните открытые файлы и закройте игры.", "Перезагрузить", "Отмена", true)) return;
                try { await Bridge.Run("bios-restart", null, null); }
                catch (Exception ex) { Tell("Не получилось перезагрузить", ex.Message); }
            };
            box.Children.Add(go);
        }

        async Task RunDnsBench(StackPanel box)
        {
            box.Children.Clear();
            var w = new StackPanel { Orientation = Orientation.Horizontal };
            w.Children.Add(Spinner(20));
            var wt = new TextBlock { Text = "  Замеряю…", Foreground = Res("Mut"), VerticalAlignment = VerticalAlignment.Center };
            w.Children.Add(wt);
            box.Children.Add(w);
            Dictionary<string, object> r;
            try
            {
                r = await Bridge.Run("dns-bench", null, m => Dispatcher.BeginInvoke(new Action(() => { if (J.S(m, "t") == "progress") wt.Text = "  Замеряю: " + J.S(m, "text"); })));
            }
            catch (Exception ex)
            {
                box.Children.Clear();
                box.Children.Add(new TextBlock { Text = "Ошибка: " + ex.Message, Foreground = Res("Bad"), TextWrapping = TextWrapping.Wrap });
                return;
            }
            box.Children.Clear();
            var rows = J.A(r, "items");
            var ok = rows.Where(x => J.N(x, "ms") >= 0).OrderBy(x => J.N(x, "ms")).ToList();
            var best = ok.FirstOrDefault();
            bool win11 = J.B(r, "win11");
            if (rows.Count == 0 || best == null)
            {
                box.Children.Add(new TextBlock { Text = "Ни один DNS не ответил. Проверьте интернет.", Foreground = Res("Warn") });
                return;
            }
            var cur = rows.FirstOrDefault(x => J.B(x, "current"));
            string summary;
            if (J.B(best, "current")) summary = "Ваш текущий DNS отвечает быстрее всех — менять не нужно.";
            else if (cur != null && J.N(cur, "ms") >= 0 && J.N(cur, "ms") - J.N(best, "ms") < 10) summary = "Разница меньше 10 мс — менять DNS не обязательно.";
            else summary = "Быстрее всего: " + J.S(best, "name") + ". Можно выбрать его кнопкой ниже.";
            box.Children.Add(new TextBlock { Text = summary, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });

            var doh = new CheckBox { Style = St("Chk"), IsChecked = true, Margin = new Thickness(0, 0, 0, 8), Visibility = win11 ? Visibility.Visible : Visibility.Collapsed };
            doh.Content = new TextBlock { Text = "Шифровать запросы (DNS-over-HTTPS) — провайдер не видит, какие сайты вы открываете", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 0, 0, 0) };
            foreach (var x in rows.OrderBy(x => J.N(x, "ms") < 0 ? 99999 : J.N(x, "ms")))
            {
                var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var t = new StackPanel();
                var tl = new WrapPanel();
                tl.Children.Add(new TextBlock { Text = J.S(x, "name"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 8, 0) });
                if (x == best) tl.Children.Add(Pill("самый быстрый", "OkSoft", "Ok", null));
                t.Children.Add(tl);
                t.Children.Add(new TextBlock { Text = J.S(x, "servers") + (J.S(x, "note").Length > 0 ? " · " + J.S(x, "note") : ""), FontSize = 12.5, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap });
                double ms = J.N(x, "ms");
                var msT = new TextBlock { Text = ms < 0 ? "нет ответа" : ms + " мс", VerticalAlignment = VerticalAlignment.Center, Foreground = ms < 0 ? Res("Bad") : Res("Txt"), FontWeight = FontWeights.SemiBold };
                Grid.SetColumn(msT, 1);
                g.Children.Add(t); g.Children.Add(msT);
                if (!J.B(x, "current") && ms >= 0)
                {
                    var pick = Btn("Выбрать"); pick.VerticalAlignment = VerticalAlignment.Center;
                    string key = J.S(x, "key"), name = J.S(x, "name");
                    bool canDoh = J.B(x, "doh");
                    pick.Click += async (s, e) =>
                    {
                        var ids = new List<string> { key };
                        if (canDoh && win11 && doh.IsChecked == true) ids.Add("doh");
                        var ov = ShowOverlay("Меняю DNS на " + name);
                        ov.Step.Text = "Меняю настройки сетевых адаптеров"; ov.Counter.Text = "";
                        var lines = new List<Tuple<bool, string, string>>();
                        string head;
                        try
                        {
                            var res = await RunTool("", "dns-set", ids, lines, ov);
                            undoCount = (int)J.N(res, "undoCount");
                            head = J.N(res, "failed") > 0 ? "Сделано не всё" : "DNS изменён на " + name;
                        }
                        catch (Exception ex) { head = "Ошибка: " + ex.Message; }
                        ov.Done(head, lines, "Вернуть прежний DNS можно во вкладке «Откат».");
                        await RunDnsBench(box);
                    };
                    Grid.SetColumn(pick, 2);
                    g.Children.Add(pick);
                }
                box.Children.Add(g);
            }
            box.Children.Add(doh);
            var again = new Button { Content = "Замерить ещё раз", Style = St("Link"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
            again.Click += async (s, e) => await RunDnsBench(box);
            box.Children.Add(again);
        }

        // =================================================================== Встроенные приложения

        async void ShowApps()
        {
            var wait = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            wait.Children.Add(Spinner(36));
            wait.Children.Add(new TextBlock { Text = "Ищу встроенные приложения…", Foreground = Res("Mut"), Margin = new Thickness(0, 14, 0, 0) });
            SetPage(PageFrame("Приложения", null, wait));
            List<Dictionary<string, object>> list;
            try { list = J.A(await Bridge.Run("apps-list", null, null), "items"); }
            catch (Exception ex)
            {
                if (navApps.IsChecked == true) SetPage(PageFrame("Приложения", "Ошибка: " + ex.Message, new Grid()));
                return;
            }
            if (navApps.IsChecked != true) return;
            const string sub = "Предустановленные приложения Windows, которыми почти никто не пользуется. Системные, Магазин, драйверы и Xbox (нужны для Game Pass) здесь не показываются.";
            if (list.Count == 0)
            {
                var empty = new TextBlock { Text = "Лишних встроенных приложений не найдено — всё уже чисто.", Foreground = Res("Mut"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                SetPage(PageFrame("Приложения", sub, empty));
                return;
            }
            var checks = new Dictionary<string, CheckBox>();
            var cl = new StackPanel();
            bool first = true;
            foreach (var x in list.OrderBy(x => J.S(x, "level") == "safe" ? 0 : 1).ThenBy(x => J.S(x, "name")))
            {
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                var c = new CheckBox { Style = St("Chk"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
                checks[J.S(x, "id")] = c;
                var sp = new StackPanel();
                var tl = new WrapPanel();
                tl.Children.Add(new TextBlock { Text = J.S(x, "name"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 8, 0) });
                if (J.S(x, "level") == "safe") tl.Children.Add(Pill("можно удалить", "AccSoft", "Acc", null));
                else tl.Children.Add(Pill("если пользуетесь — оставьте", "WarnSoft", "Warn", null));
                sp.Children.Add(tl);
                if (J.S(x, "level") != "safe" && J.S(x, "note").Length > 0 && J.S(x, "id") == "ONEDRIVE")
                    sp.Children.Add(new TextBlock { Text = J.S(x, "note"), FontSize = 12.5, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap });
                Grid.SetColumn(sp, 1);
                g.Children.Add(c); g.Children.Add(sp);
                cl.Children.Add(new Border { Padding = new Thickness(16, 11, 16, 11), BorderBrush = Res("Line"), BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0), Child = g });
                first = false;
            }
            var body = new Border { Background = Res("Card"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = cl, VerticalAlignment = VerticalAlignment.Top };
            var sv = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };

            var bottom = new Border { Background = Res("Card"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 10, 10, 10), Margin = new Thickness(0, 12, 8, 0) };
            var bg = new Grid();
            bg.ColumnDefinitions.Add(new ColumnDefinition());
            bg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var info = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = Res("Mut") };
            var safeB = new Button { Content = "Отметить «можно удалить»", Style = St("Link"), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
            var delB = Btn("Удалить", "Danger");
            Action upd = () =>
            {
                int n = checks.Values.Count(c => c.IsChecked == true);
                info.Text = n == 0 ? "Отметьте приложения" : "Выбрано: " + n;
                delB.IsEnabled = n > 0;
            };
            foreach (var c in checks.Values) c.Click += (s, e) => upd();
            safeB.Click += (s, e) => { foreach (var x in list) if (J.S(x, "level") == "safe") checks[J.S(x, "id")].IsChecked = true; upd(); };
            upd();
            delB.Click += async (s, e) =>
            {
                var ids = checks.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
                if (!Ask("Удалить " + Plural(ids.Count, "приложение", "приложения", "приложений") + "?", "Кнопкой «Откат» их не вернуть, только заново установить из Microsoft Store. Ваши файлы не затрагиваются.", "Удалить", "Отмена", true)) return;
                var ov = ShowOverlay("Удаляю приложения");
                var lines = new List<Tuple<bool, string, string>>();
                string head;
                try { var r = await RunTool("", "apps-remove", ids, lines, ov); head = "Удалено: " + J.N(r, "ok") + (J.N(r, "failed") > 0 ? ", не получилось: " + J.N(r, "failed") : ""); }
                catch (Exception ex) { head = "Ошибка: " + ex.Message; }
                ov.Done(head, lines, "Вернуть приложение можно из Microsoft Store.");
                ShowApps();
            };
            var bs = new StackPanel { Orientation = Orientation.Horizontal };
            bs.Children.Add(safeB); bs.Children.Add(delB);
            Grid.SetColumn(bs, 1);
            bg.Children.Add(info); bg.Children.Add(bs);
            bottom.Child = bg;
            SetPage(PageFrame("Приложения", sub, sv, bottom));
        }

        // =================================================================== Откат

        bool historyWriteFailed;
        void ShowUndo()
        {
            var sp = new StackPanel { MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
            var c1 = new StackPanel();
            c1.Children.Add(new TextBlock { Text = "Отдельные настройки", FontSize = 17, FontWeight = FontWeights.SemiBold });
            c1.Children.Add(new TextBlock { Text = "Во вкладке «Настройки» отметьте включённые пункты и нажмите «Откатить». Так можно вернуть только то, что мешает.", Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12) });
            var goSet = Btn("Открыть настройки"); goSet.HorizontalAlignment = HorizontalAlignment.Left;
            goSet.Click += (s, e) =>
            {
                curSection = UndoFilter;
                navSet.IsChecked = true;
                search.Text = "";
                ApplyFilter();
            };
            c1.Children.Add(goSet);
            var card1 = Card(c1); card1.Margin = new Thickness(0, 0, 0, 12);
            sp.Children.Add(card1);

            var c2 = new StackPanel();
            c2.Children.Add(new TextBlock { Text = "Вернуть всё как было", FontSize = 17, FontWeight = FontWeights.SemiBold });
            c2.Children.Add(new TextBlock { Text = undoCount > 0 ? "Nolagi вернёт все свои изменения (" + undoCount + ") к состоянию до первого запуска. Файлы, удалённые чисткой, не вернуть." : "Nolagi пока ничего не менял — откатывать нечего.", Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12) });
            var all = Btn("Вернуть всё", "Danger"); all.HorizontalAlignment = HorizontalAlignment.Left; all.IsEnabled = undoCount > 0;
            all.Click += async (s, e) =>
            {
                if (tracker != null && tracker.Recording) { Tell("Идёт замер FPS", "Остановите запись (Ctrl+F11) и повторите."); return; }
                if (!Ask("Вернуть всё как было?", "Nolagi отменит все свои изменения (" + undoCount + ") и вернёт значения, которые были до первого запуска. Потом понадобится перезагрузка.", "Вернуть всё", "Отмена", true)) return;
                await WithSteamClosed(items.Any(i => i.Undoable && J.B(i.Data, "needsSteamClosed")), async () =>
                {
                var ov = ShowOverlay("Возвращаю всё как было");
                var lines = new List<Tuple<bool, string, string>>();
                string head;
                try
                {
                    var r = await Bridge.Run("undoall", null, m => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (J.S(m, "t") == "progress") ov.Progress(0, 1, J.S(m, "text"));
                        else if (J.S(m, "t") == "item" && !J.B(m, "ok")) lines.Add(Tuple.Create(false, J.S(m, "id"), J.S(m, "msg")));
                    })));
                    undoCount = (int)J.N(r, "undoCount");
                    head = "Возвращено: " + J.N(r, "ok") + (J.N(r, "failed") > 0 ? ", не получилось: " + J.N(r, "failed") : "");
                    var outcome = new[] { new KeyValuePair<string, bool>("ALL", J.N(r, "failed") == 0 && undoCount == 0) };
                    cfg.RecordChanges("undoall", outcome);
                    cfg.Watched.Clear(); drifted.Clear();
                    historyWriteFailed = !cfg.Save();
                    Telemetry.Send("rollback", outcome);
                    // что именно не вернулось — раньше в панель приходило только «откат: ошибка»
                    if (lines.Count > 0) Telemetry.Error("undoall", string.Join("; ", lines.Select(x => x.Item2 + ": " + x.Item3)));
                }
                catch (Exception ex) { head = "Ошибка: " + ex.Message; Telemetry.Error("undoall", ex.Message); }
                // state changed everywhere - re-read it
                try { var st = await Bridge.Run("state", null, null); BuildItems(J.A(st, "actions")); } catch { }
                ov.Done(head, lines, "Перезагрузите компьютер, чтобы всё вернулось полностью.");
                ShowUndo();
                }, null);
            };
            c2.Children.Add(all);
            sp.Children.Add(Card(c2));
            var changes = new StackPanel();
            changes.Children.Add(T("История настроек", 17, "Txt", FontWeights.SemiBold));
            changes.Children.Add(T("Последние 30 операций на этом ПК. История показывает результат на момент проверки, доступность отката определяет журнал.", 13, "Mut"));
            if (historyWriteFailed) changes.Children.Add(T("Последнюю операцию пока не удалось сохранить в истории.", 13, "Warn"));
            if (cfg.Changes.Count == 0) changes.Children.Add(T("Новые применения и откаты появятся здесь.", 13, "Mut"));
            foreach (var change in cfg.Changes)
            {
                var rows = J.A(change, "rows");
                string action = J.S(change, "command") == "apply" ? "Применение" : "Откат";
                var details = new StackPanel();
                foreach (var row in rows)
                {
                    string id = J.S(row, "id");
                    bool ok = J.B(row, "ok");
                    details.Children.Add(T((ok ? "✓  " : "Не подтверждено · ") + (id == "ALL" ? "Общий откат" : SettingName(id)), 13, ok ? "Txt" : "Warn"));
                }
                changes.Children.Add(new Expander { Header = J.S(change, "at") + "    " + action + "    " + rows.Count(r => J.B(r, "ok")) + " из " + rows.Count,
                    Content = details, Foreground = Res("Txt"), Margin = new Thickness(0, 10, 0, 0) });
            }
            var card = Card(changes);
            card.Margin = new Thickness(0, 12, 0, 0);
            sp.Children.Add(card);
            SetPage(PageFrame("Откат", "Верните отдельные настройки или все значения, сохранённые в журнале.", Scroll(sp)));
        }
    }
}
