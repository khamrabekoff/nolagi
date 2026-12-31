// Nolagi.exe - окно 3.0: пять разделов и два служебных пункта слева, вкладки внутри разделов. C# 5.
// Каждая страница — RadioButton в группе «page»: navClean.IsChecked = true открывает её откуда угодно и сам подсвечивает раздел.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Pckit
{
    public partial class MainWindow
    {
        class NavSection
        {
            public RadioButton Button, Last;
            public List<RadioButton> Pages = new List<RadioButton>();
            public WrapPanel Strip = new WrapPanel();
            public bool Tabs;      // страницы видны вкладками; иначе это одна страница с подчинёнными
        }

        List<NavSection> sections = new List<NavSection>();
        RadioButton navHelp, navRepair;
        StackPanel pageHead;
        TextBlock pageTitle;

        // у страниц во вкладках заголовок раздела уже стоит над вкладками
        static readonly HashSet<string> TabPages = new HashSet<string> { "Разбор матча", "Замер FPS", "Игровой режим", "Мониторинг", "Проверка", "Очистка", "Автозагрузка", "Приложения", "Ремонт" };

        NavSection AddSection(string glyph, string title, bool tabs)
        {
            var s = new NavSection { Tabs = tabs };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Glyph(glyph, 16));
            row.Children.Add(new TextBlock { Text = title, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            s.Button = Named(new RadioButton { Content = row, Style = St("Nav"), GroupName = "section" }, title);
            s.Button.Click += (o, e) =>
            {
                var open = s.Pages.FirstOrDefault(p => p.IsChecked == true);
                var next = s.Tabs ? s.Last ?? s.Pages[0] : s.Pages[0];
                if (open != next) next.IsChecked = true;
            };
            sections.Add(s);
            return s;
        }

        RadioButton AddPage(NavSection s, string title, Action show)
        {
            var rb = Named(new RadioButton { Content = title, Style = St("Tab"), GroupName = "page" }, title);
            rb.Checked += (o, e) => { s.Last = rb; OpenSection(s); show(); };
            s.Pages.Add(rb);
            s.Strip.Children.Add(rb);
            return rb;
        }

        void OpenSection(NavSection s)
        {
            s.Button.IsChecked = true;
            pageTitle.Text = System.Windows.Automation.AutomationProperties.GetName(s.Button);
            pageHead.Visibility = s.Tabs ? Visibility.Visible : Visibility.Collapsed;
            foreach (var x in sections) x.Strip.Visibility = x == s && s.Tabs ? Visibility.Visible : Visibility.Collapsed;
        }

        void BuildShell()
        {
            shell = new Grid();
            shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(208) });
            shell.ColumnDefinitions.Add(new ColumnDefinition());
            sections.Clear();

            var home = AddSection("\uE80F", "Главная", false);
            var games = AddSection("\uE7FC", "Игры", true);
            var opt = AddSection("\uE9E9", "Оптимизация", false);
            var pc = AddSection("\uE977", "Компьютер", true);
            var hist = AddSection("\uE81C", "История", false);
            var help = AddSection("\uE897", "Помощь", false);
            var prefs = AddSection("\uE713", "Параметры", false);

            navPc = AddPage(home, "Главная", ShowMyPc);
            navMatch = AddPage(games, "Разбор матча", ShowMatch);
            navFps = AddPage(games, "Замер FPS", ShowFps);
            navGame = AddPage(games, "Игровой режим", ShowGameMode);
            navMon = AddPage(games, "Мониторинг", ShowMonitor);
            navSet = AddPage(opt, "Оптимизация", ShowSettings);
            navCheck = AddPage(pc, "Проверка", ShowCheck);
            navClean = AddPage(pc, "Очистка", ShowClean);
            navStart = AddPage(pc, "Автозагрузка", ShowStartup);
            navApps = AddPage(pc, "Приложения", ShowApps);
            navRepair = AddPage(pc, "Ремонт", ShowRepair);
            navUndo = AddPage(hist, "История", ShowUndo);
            navHelp = AddPage(help, "Помощь", ShowHelp);
            navAdvisor = AddPage(help, "Помощник", ShowAdvisor);
            navFeedback = AddPage(help, "Написать автору", ShowFeedback);
            navPrefs = AddPage(prefs, "Параметры", ShowPrefs);
            navMon.Unchecked += (s, e) => StopMonitor();
            navGame.Unchecked += (s, e) => gmStatus = null;
            navMatch.Unchecked += (s, e) => matchStatus = null;

            var nav = new DockPanel { Margin = new Thickness(12, 16, 8, 14), LastChildFill = false };
            var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 18) };
            brand.Children.Add(LogoMark(26));
            brand.Children.Add(new TextBlock { Text = "Nolagi", Margin = new Thickness(10, 0, 0, 0), FontSize = 18, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            DockPanel.SetDock(brand, Dock.Top);
            nav.Children.Add(brand);
            foreach (var s in new[] { home, games, opt, pc, hist }) { DockPanel.SetDock(s.Button, Dock.Top); nav.Children.Add(s.Button); }
            foreach (var s in new[] { prefs, help }) { DockPanel.SetDock(s.Button, Dock.Bottom); nav.Children.Add(s.Button); }
            shell.Children.Add(nav);

            var right = new Grid { Margin = new Thickness(16, 18, 16, 14) };
            right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            right.RowDefinitions.Add(new RowDefinition());
            bannerHost = new StackPanel();
            right.Children.Add(bannerHost);
            pageHead = new StackPanel { Margin = new Thickness(4, 0, 0, 14) };
            pageTitle = new TextBlock { FontSize = 26, FontWeight = FontWeights.SemiBold };
            pageHead.Children.Add(pageTitle);
            // все вкладки живут в одном дереве, иначе группа RadioButton не снимает прошлую отметку
            foreach (var s in sections) { s.Strip.Visibility = Visibility.Collapsed; s.Strip.Margin = new Thickness(0, 6, 0, 0); pageHead.Children.Add(s.Strip); }
            Grid.SetRow(pageHead, 1);
            right.Children.Add(pageHead);
            page = new ContentControl { IsTabStop = false };
            Grid.SetRow(page, 2);
            right.Children.Add(page);
            Grid.SetColumn(right, 1);
            shell.Children.Add(right);
            root.Children.Add(shell);
            FadeIn(shell, 300);
            navPc.IsChecked = true;
        }

        void SetPage(UIElement content)
        {
            page.Content = content;
            FadeIn(content, 180);
        }

        Grid PageFrame(string title, string subtitle, UIElement body, UIElement bottom = null)
        {
            var g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition());
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            bool tab = TabPages.Contains(title);
            var head = new StackPanel { Margin = new Thickness(4, 0, 0, !tab || !string.IsNullOrEmpty(subtitle) ? 14 : 0) };
            if (title == "Помощник" || title == "Написать автору")
            {
                var back = Go("‹ Помощь", () => navHelp.IsChecked = true, "Link"); back.HorizontalAlignment = HorizontalAlignment.Left; back.Margin = new Thickness(0, 0, 0, 4);
                head.Children.Add(back);
            }
            if (!tab) head.Children.Add(new TextBlock { Text = title, FontSize = 26, FontWeight = FontWeights.SemiBold });
            if (!string.IsNullOrEmpty(subtitle)) { var t = T(subtitle, 14, "Mut"); t.MaxWidth = 720; t.HorizontalAlignment = HorizontalAlignment.Left; head.Children.Add(t); }
            g.Children.Add(head);
            Grid.SetRow(body, 1); g.Children.Add(body);
            if (bottom != null) { Grid.SetRow(bottom, 2); g.Children.Add(bottom); }
            return g;
        }

        // ---------------------------------------------------------------- состояния экрана: загрузка, пусто, ошибка

        static FrameworkElement Waiting(string text)
        {
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(Spinner(32));
            var t = T(text, 14, "Mut"); t.Margin = new Thickness(0, 14, 0, 0); t.TextAlignment = TextAlignment.Center;
            sp.Children.Add(t);
            return sp;
        }

        /// Ошибка отвечает на три вопроса: что случилось, изменилось ли что-то, что делать. Код — под «Подробнее».
        FrameworkElement Failed(string what, string details, Action retry)
        {
            var sp = new StackPanel();
            sp.Children.Add(T(what, 16, "Txt", FontWeights.SemiBold));
            var t = T("На компьютере ничего не изменилось. Повторите. Если не поможет, напишите автору через «Помощь».", 14, "Mut"); t.Margin = new Thickness(0, 4, 0, 12);
            sp.Children.Add(t);
            var b = Btn("Повторить", "Primary"); b.HorizontalAlignment = HorizontalAlignment.Left; b.Click += (s, e) => retry();
            sp.Children.Add(b);
            sp.Children.Add(new Expander { Header = "Подробнее", Content = T(details, 13, "Mut"), Margin = new Thickness(0, 12, 0, 0) });
            var c = Card(sp); c.VerticalAlignment = VerticalAlignment.Top;
            var host = new Grid(); host.Children.Add(c); FitWidth(host, c);
            return host;
        }

        const double PageWidth = 860;

        /// Строка списка: слева что это, справа действие.
        static Grid Row(string title, string detail, UIElement right, UIElement pill = null)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var tx = new StackPanel { Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
            var line = new WrapPanel();
            if (pill != null) line.Children.Add(pill);
            line.Children.Add(T(title, 14, "Txt", FontWeights.SemiBold));
            tx.Children.Add(line);
            if (!string.IsNullOrEmpty(detail)) { var d = T(detail, 13, "Mut"); d.Margin = new Thickness(0, 2, 0, 0); tx.Children.Add(d); }
            g.Children.Add(tx);
            if (right != null)
            {
                var fe = right as FrameworkElement; if (fe != null) fe.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(right, 1); g.Children.Add(right);
            }
            return g;
        }

        /// Карточка со строками, разделёнными тонкой линией.
        static Border ListCard(string title, IEnumerable<UIElement> rows)
        {
            var sp = new StackPanel();
            if (title != null) sp.Children.Add(T(title, 16, "Txt", FontWeights.SemiBold));
            bool first = title == null;
            foreach (var r in rows)
            {
                sp.Children.Add(new Border { BorderBrush = Res("Line"), BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0), Margin = new Thickness(0, first ? 0 : 12, 0, 0), Padding = new Thickness(0, first ? 0 : 12, 0, 0), Child = r });
                first = false;
            }
            var c = Card(sp, new Thickness(20, 16, 20, 16)); c.Margin = new Thickness(0, 0, 0, 14);
            return c;
        }

        Button Go(string text, Action run, string style = "Btn")
        {
            var b = Btn(text, style); b.Click += (s, e) => run(); return b;
        }
    }
}
